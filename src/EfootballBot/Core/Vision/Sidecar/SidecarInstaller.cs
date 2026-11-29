using System;
using System.IO;

namespace EfootballBot.Core.Vision.Sidecar;

/// <summary>
/// 侧车自安装：官方发布包把编译好的 vision-svc.exe 以资源形式内嵌在主 exe 里
/// （CI 用 <c>-p:SidecarExe=...</c> 传入），用户勾选开关时释放到
/// <c>data\vision\vision-svc.exe</c> 再启动——本机不需要装 Rust，也不依赖发布 zip 里
/// 额外带 vision\ 目录（自动更新的用户同样能拿到）。
/// 本地开发构建没有传该属性时视为未内嵌，保持原来的「请先 cargo build」提示。
/// </summary>
public static class SidecarInstaller
{
    private const string ResourceName = "EfootballBot.vision.vision-svc.exe";

    /// <summary>当前 exe 是否内嵌了侧车（本地不带 -p:SidecarExe 构建时为 false）。</summary>
    public static bool IsEmbedded =>
        typeof(SidecarInstaller).Assembly.GetManifestResourceInfo(ResourceName) is not null;

    /// <summary>
    /// 确保 <c>data\vision\vision-svc.exe</c> 存在并返回路径；未内嵌或写入失败返回 null。
    /// 已存在且大小一致直接复用（侧车可能正在运行，避免覆盖锁文件）。
    /// </summary>
    public static string? EnsureInstalled()
    {
        try
        {
            var asm = typeof(SidecarInstaller).Assembly;
            using var res = asm.GetManifestResourceStream(ResourceName);
            if (res is null) return null;

            var dir = Path.Combine(EfootballBot.Core.System.AppPaths.DataDir, "vision");
            var dst = Path.Combine(dir, "vision-svc.exe");
            if (File.Exists(dst) && new FileInfo(dst).Length == res.Length) return dst;

            Directory.CreateDirectory(dir);
            var tmp = dst + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var fs = File.Create(tmp)) res.CopyTo(fs);
            try
            {
                File.Move(tmp, dst, overwrite: true);
            }
            catch (IOException)
            {
                // 旧版本侧车进程还锁着目标文件：本次先用旧文件，下次启动再替换
                try { File.Delete(tmp); } catch { }
            }
            return File.Exists(dst) ? dst : null;
        }
        catch
        {
            return null;
        }
    }
}
