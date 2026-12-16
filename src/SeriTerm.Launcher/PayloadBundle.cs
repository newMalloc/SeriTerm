using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace SeriTerm.Launcher;

internal sealed record PayloadResult(string? ExePath, string? Error)
{
    public static PayloadResult Fail(string error) => new(null, error);
}

internal static class PayloadBundle
{
    internal const string ResourceName = "SeriTerm.payload.zip";
    private const string PayloadFileName = "SeriTerm.exe";

    public static bool IncludesDotNetRuntime =>
#if SERITERM_SELF_CONTAINED_PAYLOAD
        true;
#else
        false;
#endif

    public static PayloadResult EnsureExtracted()
    {
        var assembly = typeof(PayloadBundle).Assembly;
        using var archiveStream = assembly.GetManifestResourceStream(ResourceName);
        if (archiveStream is null)
            return PayloadResult.Fail("这个 exe 没有内置程序体。请使用发布产物，或运行 tools/publish.ps1 重新打包。");

        var version = assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        var archiveHash = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "SeriTermPayloadFingerprint")?.Value;
        if (archiveHash is null)
        {
            archiveHash = Convert.ToHexString(SHA256.HashData(archiveStream));
            archiveStream.Position = 0;
        }
        var fingerprint = archiveHash[..16].ToUpperInvariant();
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SeriTerm", "app", $"{version}-{fingerprint}");
        var target = Path.Combine(directory, PayloadFileName);
        if (IsComplete(directory))
            return new PayloadResult(target, null);

        using var gate = new Mutex(false, @"Local\SeriTerm.Launcher.Payload");
        var acquired = false;
        try
        {
            try { acquired = gate.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
                return PayloadResult.Fail("等待程序解包超时，请稍后重试。");

            if (IsComplete(directory))
                return new PayloadResult(target, null);

            var staging = directory + ".staging";
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);

                using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: true);
                archive.ExtractToDirectory(staging);
                if (!IsComplete(staging))
                    return PayloadResult.Fail("内置程序体不完整，请重新下载 SeriTerm。");

                // 只发布已完整解压的目录，进程中断时下次启动从暂存目录重试。
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
                Directory.Move(staging, directory);
                return new PayloadResult(target, null);
            }
            finally
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception ex)
        {
            return PayloadResult.Fail($"把程序体写到 {directory} 失败：{ex.Message}");
        }
        finally
        {
            if (acquired)
                gate.ReleaseMutex();
        }
    }

    private static bool IsComplete(string directory)
        => File.Exists(Path.Combine(directory, PayloadFileName))
           && File.Exists(Path.Combine(directory, "SeriTerm.runtimeconfig.json"))
           && File.Exists(Path.Combine(directory, "Microsoft.UI.Xaml.dll"))
           && File.Exists(Path.Combine(directory, "SeriTerm.pri"))
           && (!IncludesDotNetRuntime || File.Exists(Path.Combine(directory, "coreclr.dll")));
}
