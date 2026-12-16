# 构建 WinUI 3 启动器并将它复制到项目根目录。
param([string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $root 'SeriTerm.exe'
$output = Join-Path $root 'artifacts/local'
$artifacts = @(& (Join-Path $PSScriptRoot 'publish.ps1') -OutputDir $output -Version $Version -Bootstrapper |
    Where-Object { $_ -is [System.IO.FileInfo] })
if ($artifacts.Count -ne 1) { throw '未找到本次构建的启动器。' }

Copy-Item -LiteralPath $artifacts[0].FullName -Destination $destination -Force
Get-Item -LiteralPath $destination
