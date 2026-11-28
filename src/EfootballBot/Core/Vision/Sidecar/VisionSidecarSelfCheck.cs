using EfootballBot.Core.Config;

namespace EfootballBot.Core.Vision.Sidecar;

/// <summary>vision-svc 自检结论。<see cref="Usable"/> 为 false 时上层直接回退进程内实现。</summary>
public sealed record SidecarHealth(bool Usable, string Reason, string? ExePath = null, string? ModelsDir = null);

/// <summary>
/// 启动自检（每进程只测一次，可由 <see cref="Reset"/> 清缓存重测）：
/// exe 是否存在 → 模型是否齐全 → 握手 init + ping 是否通。
/// 任一环节失败只返回结论，不抛异常；调用方据此静默回退并留一条日志。
/// </summary>
public static class VisionSidecarSelfCheck
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static SidecarHealth? _health;

    /// <summary>最近一次自检结论（null = 还没测过）。</summary>
    public static SidecarHealth? Health => Volatile.Read(ref _health);

    /// <summary>清掉缓存结论（改配置/重新开始时调用）。</summary>
    public static void Reset() => Volatile.Write(ref _health, null);

    /// <summary>跑一次自检并写日志（已测过则直接复用结论，不重复启动进程）。</summary>
    public static async Task<SidecarHealth> EnsureAsync(
        VisionSidecarConfig cfg, Action<string, LogLevel>? log, CancellationToken ct = default)
    {
        if (Health is { } cached) return cached;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Health is { } again) return again;
            var health = await ProbeAsync(cfg, ct).ConfigureAwait(false);
            Volatile.Write(ref _health, health);
            if (log is not null)
            {
                if (health.Usable)
                    log($"vision-svc 自检通过：{health.Reason}", LogLevel.Success);
                else
                    log($"vision-svc 自检未通过（{health.Reason}），本次挂机回退进程内捕获/OCR", LogLevel.Warn);
            }
            return health;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<SidecarHealth> ProbeAsync(VisionSidecarConfig cfg, CancellationToken ct)
    {
        var exe = VisionSidecarLocator.Locate(cfg.ExePath);
        if (exe is null)
            return new SidecarHealth(false, "未找到 vision-svc.exe（先执行 rust\\build.bat，或用发布包）");

        var models = SidecarModelLocator.Locate(cfg.ModelsDir);
        if (models is null)
            return new SidecarHealth(false, "未找到 models 目录（需含 v6 与 yolo 子目录）", exe);

        // Rust 侧 ModelPaths::from_dir 的三个硬依赖：缺一个 OCR 必失败
        foreach (var rel in new[] { "v6/PP-OCRv6_det_small.onnx", "v6/PP-OCRv6_rec_small.onnx", "v6/ppocrv6_small_dict.txt" })
        {
            var path = global::System.IO.Path.Combine(models, rel.Replace('/', global::System.IO.Path.DirectorySeparatorChar));
            if (!global::System.IO.File.Exists(path))
                return new SidecarHealth(false, $"模型缺失：{rel}", exe, models);
        }

        var sw = global::System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await using var client = await VisionSidecarClient
                .StartAsync(cfg, hwnd: 0, width: 640, height: 360, ct)
                .ConfigureAwait(false);
            var pong = await client.SendAsync(VisionMsg.CmdOf("ping"), 5000, ct).ConfigureAwait(false);
            if (pong.Ev == "error")
                return new SidecarHealth(false, $"握手后 ping 失败：{pong.Text}", exe, models);
            try { await client.SendAsync(VisionMsg.CmdOf("stop"), 1000, ct).ConfigureAwait(false); } catch { }
            return new SidecarHealth(true,
                $"PID {client.Pid} v{client.Version}，握手 {sw.ElapsedMilliseconds}ms，帧环 {client.Ring.Name}", exe, models);
        }
        catch (Exception ex)
        {
            return new SidecarHealth(false, $"启动/握手失败：{ex.Message}", exe, models);
        }
    }
}
