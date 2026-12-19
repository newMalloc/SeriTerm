using System.Reflection;
using Microsoft.Win32;

namespace SeriTerm.Launcher;

/// <summary>探测结果。<see cref="Detail"/> 只用于诊断输出，不弹给用户看。</summary>
internal sealed record RuntimeProbeResult(bool Satisfied, string? Version, string Detail)
{
    public static RuntimeProbeResult Missing(string detail) => new(false, null, detail);
}

/// <summary>
/// 查目标机器上有没有能跑得动主程序的 .NET 运行时（Microsoft.NETCore.App）。
///
/// 根据轻量版的最低版本和 <c>rollForward: Major</c> 选择候选，再检查跨主版本的安全补丁。
///
/// 探测顺序（先便宜后贵，任一命中即返回）：
///   1. 环境变量 SERITERM_DOTNET_ROOT —— 用户/便携场景明确指定了运行时目录，此时只认它；
///   2. DOTNET_ROOT_X64 / DOTNET_ROOT —— 官方宿主自己的覆盖变量，尊重它；
///   3. 注册表 HKLM\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\… —— 官方记录安装版本的地方；
///   4. %ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\<版本> —— 最笨但最不会漏。
/// </summary>
internal static class RuntimeProbe
{
    internal const string FrameworkName = "Microsoft.NETCore.App";

    // 与运行时配置共享构建版本。另两个下限来自 GHSA-p3jp-9v83-76w9 的跨版本修复表。
    internal static readonly Version MinimumVersion = Version.Parse(typeof(RuntimeProbe).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "SeriTermRuntimeVersion").Value!);
    private static readonly Version PatchedNet9 = new(9, 0, 22);
    private static readonly Version PatchedNet10 = new(10, 0, 14);

    private static readonly string[] RegistryKeys =
    {
        // .NET 安装器把版本登记在这里；实测 x64 版本也会落在 WOW6432Node 视图里，两处都查
        @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\" + FrameworkName,
        @"SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\" + FrameworkName,
    };

    /// <summary>按宿主查找顺序检查运行时，排除补丁过旧的候选。</summary>
    public static RuntimeProbeResult Find()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("SERITERM_DOTNET_ROOT");

        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            var scanned = ScanDotnetRoot(overrideRoot!);

            return scanned is null
                ? RuntimeProbeResult.Missing($"SERITERM_DOTNET_ROOT={overrideRoot} 下未找到兼容的 {FrameworkName}（需要 {MinimumVersion} 或已修补的更高主版本）")
                : new RuntimeProbeResult(true, scanned, $"SERITERM_DOTNET_ROOT={overrideRoot}");
        }

        foreach (var name in new[] { "DOTNET_ROOT_X64", "DOTNET_ROOT" })
        {
            var root = Environment.GetEnvironmentVariable(name);

            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var scanned = ScanDotnetRoot(root!);

            if (scanned is not null)
                return new RuntimeProbeResult(true, scanned, $"{name}={root}");

            // 宿主一旦选中指定的 .NET 根目录，就不会改用系统中另一份运行时。
            if (Directory.Exists(Path.Combine(root, "host", "fxr")))
                return RuntimeProbeResult.Missing($"{name}={root} 下没有兼容的 {FrameworkName}，请更新该目录或取消覆盖。");
        }

        var fromRegistry = ReadRegistryVersions();

        if (fromRegistry.Count > 0)
        {
            var best = PickBest(fromRegistry);

            if (best is not null)
            {
                return new RuntimeProbeResult(true, best, "HKLM sharedfx 注册表");
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var fromDisk = ScanSharedFolder(Path.Combine(programFiles, "dotnet"));

        if (fromDisk.Count > 0)
        {
            var best = PickBest(fromDisk);

            if (best is not null)
            {
                return new RuntimeProbeResult(true, best, $@"{programFiles}\dotnet\shared");
            }
        }

        return RuntimeProbeResult.Missing(
            $"注册表与 {programFiles}\\dotnet\\shared 下未找到兼容的 {FrameworkName}（需要 {MinimumVersion} 或已修补的更高主版本）");
    }

    /// <summary>扫 <c>&lt;root&gt;\shared\Microsoft.NETCore.App\&lt;版本&gt;</c>；目录不存在返回 null。</summary>
    private static string? ScanDotnetRoot(string root)
    {
        var versions = ScanSharedFolder(root);

        return versions.Count == 0 ? null : PickBest(versions);
    }

    private static List<Version> ScanSharedFolder(string dotnetRoot)
    {
        var result = new List<Version>();

        try
        {
            var shared = Path.Combine(dotnetRoot, "shared", FrameworkName);

            if (!Directory.Exists(shared))
            {
                return result;
            }

            foreach (var dir in Directory.EnumerateDirectories(shared))
            {
                if (Version.TryParse(Path.GetFileName(dir), out var version))
                {
                    result.Add(version);
                }
            }
        }
        catch (Exception)
        {
            // 探测失败按"没找到"处理：宁可多问用户一次，也不要在这里抛异常把启动流程打断
        }

        return result;
    }

    private static List<Version> ReadRegistryVersions()
    {
        var result = new List<Version>();

        foreach (var path in RegistryKeys)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);

                if (key is null)
                {
                    continue;
                }

                foreach (var name in key.GetValueNames())
                {
                    // 值名就是版本号（值本身是安装目录），个别环境会带尾随反斜杠
                    if (Version.TryParse(name.Trim().TrimEnd('\\'), out var version))
                    {
                        result.Add(version);
                    }
                }
            }
            catch (Exception)
            {
                // 同上：读注册表失败不是致命错误
            }
        }

        return result;
    }

    /// <summary>Major 先选最近的主次版本，再选最高补丁。不能跳过宿主实际会选中的旧版本。</summary>
    private static string? PickBest(List<Version> versions)
    {
        var chosen = versions.Where(v => v >= MinimumVersion)
            .OrderBy(v => v.Major).ThenBy(v => v.Minor).ThenByDescending(v => v.Build)
            .FirstOrDefault();
        if (chosen is null ||
            (chosen.Major == PatchedNet9.Major && chosen < PatchedNet9) ||
            (chosen.Major == PatchedNet10.Major && chosen < PatchedNet10))
            return null;

        return chosen.ToString();
    }
}
