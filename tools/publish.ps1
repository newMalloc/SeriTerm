# 默认生成安装版。-All 复用自包含目录生成安装包和离线便携版，并另行生成轻量启动器。
param(
    [string]$OutputDir = 'artifacts/publish',
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',
    [string]$Version,
    [switch]$Bootstrapper,
    [switch]$Installer,
    [switch]$SelfContained,
    [switch]$FrameworkDependent,
    [switch]$All
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $projectRoot 'src/SeriTerm.App/SeriTerm.App.csproj'
$launcherProject = Join-Path $projectRoot 'src/SeriTerm.Launcher/SeriTerm.Launcher.csproj'
$output = New-Item -ItemType Directory -Path $OutputDir -Force
$modes = @($Bootstrapper, $Installer, $SelfContained, $FrameworkDependent, $All) | Where-Object { $_ }
if ($modes.Count -gt 1) { throw '请选择一个发布模式。' }

$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$staging = Join-Path $tempRoot ('seriterm-publish-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null

function Invoke-Publish {
    param([string]$Project, [string]$Destination, [string[]]$Options)

    $arguments = @('publish', $Project, '-c', 'Release', '-r', $Runtime, '-o', $Destination,
        '-p:DebugType=none', '--nologo') + $Options
    if ($Version) { $arguments += "-p:Version=$Version" }
    & dotnet @arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "发布失败，退出码 $LASTEXITCODE" }

    $exe = Join-Path $Destination 'SeriTerm.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "发布结果缺少 $exe" }
}

function Get-ArtifactVersion {
    param([string]$ExePath)

    $versionInfo = (Get-Item -LiteralPath $ExePath).VersionInfo
    $version = ($versionInfo.ProductVersion -split '\+')[0].Trim()
    if (-not $version) { $version = $versionInfo.FileVersion }
    if (-not $version) { throw "无法从 $ExePath 读取版本号。" }
    return $version
}

function Copy-ReleaseExe {
    param([string]$Published, [string]$Suffix)

    $exe = Join-Path $Published 'SeriTerm.exe'
    $version = Get-ArtifactVersion $exe
    $destination = Join-Path $output.FullName "SeriTerm-$version-$Runtime$Suffix.exe"
    Copy-Item -LiteralPath $exe -Destination $destination -Force
    Get-Item -LiteralPath $destination
}

function Get-InstallerDependency([string]$FileName, [string]$Uri, [string]$Sha256) {
    $cache = New-Item -ItemType Directory -Path (Join-Path $projectRoot 'artifacts/installer-tools') -Force
    $file = Join-Path $cache.FullName $FileName
    if (-not (Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $Sha256) {
        Invoke-WebRequest -Uri $Uri -OutFile $file -MaximumRetryCount 2
        if ((Get-FileHash -LiteralPath $file).Hash -ne $Sha256) { throw "$FileName 校验失败" }
    }
    return $file
}

function Publish-Installer([string]$Payload) {
    $compiler = Get-InstallerDependency 'inno673.zip' 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
    $messages = Get-InstallerDependency 'ChineseSimplified.isl' 'https://raw.githubusercontent.com/kira-96/Inno-Setup-Chinese-Simplified-Translation/1ace6a485174288c7416d0979cc2db1f0990f95a/ChineseSimplified.isl' 'BC76580176CBA3303FB4B0EDFD4C65557CC57DAD09D1EFC3F8D16557C0F2D694'
    $inno = Join-Path $staging 'inno'
    [IO.Compression.ZipFile]::ExtractToDirectory($compiler, $inno)
    $appVersion = Get-ArtifactVersion (Join-Path $Payload 'SeriTerm.exe')
    & (Join-Path $inno 'tools/ISCC.exe') '/Q' "/O$($output.FullName)" "/DReleaseVersion=$appVersion" "/DPayload=$Payload" "/DChineseMessages=$messages" (Join-Path $PSScriptRoot 'SeriTerm.iss')
    if ($LASTEXITCODE -ne 0) { throw "安装包编译失败，退出码 $LASTEXITCODE" }
    Get-Item -LiteralPath (Join-Path $output.FullName "SeriTerm-$appVersion-$Runtime-setup.exe")
}

function Publish-Bundle {
    param([string]$Suffix, [switch]$IncludeDotNetRuntime, [switch]$BuildInstaller, [switch]$SkipLauncher)

    $flavor = if ($IncludeDotNetRuntime) { 'full' } else { 'runtime-dependent' }
    $payload = Join-Path $staging "$flavor/payload"
    $selfContained = "--self-contained=$($IncludeDotNetRuntime.ToString().ToLowerInvariant())"
    Invoke-Publish -Project $appProject -Destination $payload -Options @($selfContained)

    $required = @('SeriTerm.runtimeconfig.json', 'Microsoft.UI.Xaml.dll', 'SeriTerm.pri')
    if ($IncludeDotNetRuntime) { $required += 'coreclr.dll' }
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $file) -PathType Leaf)) {
            throw "WinUI 程序体缺少 $file"
        }
    }

    if ($BuildInstaller) { Publish-Installer $payload }
    if ($SkipLauncher) { return }

    # 保留内部 SeriTerm.exe 与 SeriTerm.pri 的名称。外部下载文件可以重命名。
    $archive = Join-Path $staging "$flavor/SeriTerm.payload.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory($payload, $archive,
        [System.IO.Compression.CompressionLevel]::SmallestSize, $false)
    $launcher = Join-Path $staging "$flavor/launcher"
    $launcherOptions = @("-p:SeriTermPayload=$archive")
    if ($IncludeDotNetRuntime) { $launcherOptions += '-p:SeriTermSelfContainedPayload=true' }
    Invoke-Publish -Project $launcherProject -Destination $launcher -Options $launcherOptions
    Copy-ReleaseExe -Published $launcher -Suffix $Suffix
}

try {
    if ($Bootstrapper -or $All) {
        Publish-Bundle -Suffix ''
    }

    if ($Installer -or $SelfContained -or $All -or $modes.Count -eq 0) {
        Publish-Bundle -Suffix '-full' -IncludeDotNetRuntime -BuildInstaller:(!$SelfContained) -SkipLauncher:(!$All -and !$SelfContained)
    }

    if ($FrameworkDependent) {
        $app = Join-Path $staging 'framework-dependent'
        Invoke-Publish -Project $appProject -Destination $app -Options @('--self-contained=false')
        $version = Get-ArtifactVersion (Join-Path $app 'SeriTerm.exe')
        $target = Join-Path $output.FullName "SeriTerm-$version-$Runtime-fd"
        if (Test-Path -LiteralPath $target) { throw "输出目录已存在：$target" }
        Copy-Item -LiteralPath $app -Destination $target -Recurse
        Get-Item -LiteralPath $target
    }
}
finally {
    if ((Split-Path -Parent ([System.IO.Path]::GetFullPath($staging))) -eq $tempRoot.TrimEnd('\')) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}
