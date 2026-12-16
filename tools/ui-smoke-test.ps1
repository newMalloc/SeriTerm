# WinUI 3 桌面冒烟。默认检查工作台、设置、主题、关于窗口和搜索启动。
# 传入 -Port 可另外验证串口回环、显示日志和点击发送。
# 使用带 BOM 的 UTF-8，运行环境为 64 位 Windows PowerShell 5.1。

param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [ValidatePattern('^COM[0-9]+$')][string]$Port,
    [ValidateRange(1, 100)][int]$SendClicks = 3,
    [ValidateNotNullOrEmpty()][string]$SearchText = 'loopback',
    [ValidateSet('UIA', 'Keys')][string]$SearchInputMode = 'UIA',
    [switch]$SkipAutoScrollCheck,
    [switch]$SkipScreenshots,
    [switch]$CheckPicker,
    [switch]$Glass,
    [switch]$AboutDark
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

if (-not ('SeriTermUiSmokeNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SeriTermUiSmokeNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT rect, int size);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);
    public static bool GetVisibleWindowRect(IntPtr hwnd, out RECT rect) {
        const int extendedFrameBounds = 9;
        return DwmGetWindowAttribute(hwnd, extendedFrameBounds, out rect, Marshal.SizeOf(typeof(RECT))) == 0
            || GetWindowRect(hwnd, out rect);
    }
}
'@
}

[void][SeriTermUiSmokeNative]::SetProcessDPIAware()
$automation = [System.Windows.Automation.AutomationElement]
$treeScope = [System.Windows.Automation.TreeScope]
$controlType = [System.Windows.Automation.ControlType]

function Wait-Ui {
    param([string]$Description, [scriptblock]$Probe, [int]$Seconds = 15)
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        if ($appProcess.HasExited) {
            throw "SeriTerm 已退出（$($appProcess.ExitCode)），未完成 $Description。"
        }
        try {
            $value = & $Probe
            if ($value) { return $value }
        }
        catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 125
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "等待 $Description 超时。"
}

function Find-Ui {
    param($Property, [string]$Value, $RequestedType)
    $propertyCondition = New-Object System.Windows.Automation.PropertyCondition($Property, $Value)
    $processCondition = New-Object System.Windows.Automation.PropertyCondition($automation::ProcessIdProperty, $appProcess.Id)
    $condition = New-Object System.Windows.Automation.AndCondition($processCondition, $propertyCondition)
    foreach ($element in $automation::RootElement.FindAll($treeScope::Descendants, $condition)) {
        if (-not $element.Current.IsOffscreen -and (-not $RequestedType -or $element.Current.ControlType -eq $RequestedType)) {
            return $element
        }
    }
}

function Get-Control {
    param([string]$Id)
    Wait-Ui $Id { Find-Ui $automation::AutomationIdProperty $Id }
}

function Invoke-Control {
    param([string]$Id)
    (Get-Control $Id).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Set-Text {
    param($Element, [string]$Text)
    $Element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
}

function Select-ComboOption {
    param($ComboBox, [string]$Option)
    $ComboBox.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $item = Wait-Ui $Option { Find-Ui $automation::NameProperty $Option }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

function Open-Settings {
    if ($settingsToggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) {
        $settingsToggle.Toggle()
    }
}

function Open-AppearanceSettings {
    Open-Settings
    $scroll = (Get-Control 'SettingsPageScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($scroll.Current.VerticallyScrollable) {
        $scroll.SetScrollPercent(-1, 100)
    }
    $null = Get-Control 'ThemeBox'
}

function Set-Foreground {
    param([IntPtr]$Window)
    [void][SeriTermUiSmokeNative]::SetForegroundWindow($Window)
    Start-Sleep -Milliseconds 250
    if ([SeriTermUiSmokeNative]::GetForegroundWindow() -ne $Window) {
        throw 'SeriTerm 未进入前台，无法发送键盘输入或截取窗口。'
    }
}

function Save-WindowShot {
    param([IntPtr]$Window, [string]$Name)
    if ($SkipScreenshots) { return }
    $raisedForCapture = $false
    $flags = 0x13 # SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
    try {
        if ([SeriTermUiSmokeNative]::GetForegroundWindow() -ne $Window) {
            $raisedForCapture = [SeriTermUiSmokeNative]::SetWindowPos($Window, [IntPtr](-1), 0, 0, 0, 0, $flags)
            if (-not $raisedForCapture) { throw "无法将测试窗口置于前面：$Name" }
        }
        Start-Sleep -Milliseconds 250
        $rect = New-Object SeriTermUiSmokeNative+RECT
        if (-not [SeriTermUiSmokeNative]::GetVisibleWindowRect($Window, [ref]$rect)) {
            throw "无法获取窗口范围：$Name"
        }
        $bitmap = New-Object System.Drawing.Bitmap(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
            $bitmap.Save((Join-Path $OutDir $Name), [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
    finally {
        if ($raisedForCapture) {
            [void][SeriTermUiSmokeNative]::SetWindowPos($Window, [IntPtr](-2), 0, 0, 0, 0, $flags)
        }
    }
}

$executable = Get-Item -LiteralPath $ExePath
if ($executable.PSIsContainer -or $executable.Extension -ne '.exe') {
    throw '请传入 SeriTerm 的 WinUI 3 应用或发布 EXE。'
}
if ($Port -and ([System.IO.Ports.SerialPort]::GetPortNames() -notcontains $Port)) {
    throw "找不到指定的回环端口 $Port。"
}

[void][System.IO.Directory]::CreateDirectory($OutDir)
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$sandbox = Join-Path $tempRoot ('SeriTerm-winui-smoke-' + [Guid]::NewGuid().ToString('N'))
$appProcess = $null
$launcherProcess = $null

try {
    [void][System.IO.Directory]::CreateDirectory($sandbox)
    $runtimeConfig = [System.IO.Path]::ChangeExtension($executable.FullName, 'runtimeconfig.json')
    if (Test-Path -LiteralPath $runtimeConfig) {
        Get-ChildItem -LiteralPath $executable.DirectoryName -Force |
            Where-Object { $_.Name -notin @('data', 'SeriTerm.portable') } |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $sandbox -Recurse }
    }
    else {
        Copy-Item -LiteralPath $executable.FullName -Destination $sandbox
    }

    New-Item -ItemType File -Path (Join-Path $sandbox 'SeriTerm.portable') | Out-Null
    $profileDirectory = Join-Path $sandbox 'data'
    [void][System.IO.Directory]::CreateDirectory($profileDirectory)
    $settingsFile = Join-Path $profileDirectory 'settings.json'
    $settings = @{
        Theme = 'Dark'
        WindowWidth = 1080
        WindowHeight = 720
        AutoScroll = $true
        McpEnabled = $false
        SendLineEnding = 'CrLf'
        SendDraft = 'SeriTerm UI smoke'
    }
    if ($Glass) {
        $settings.BackgroundMode = 'Desktop'
        $settings.GlassTransparency = 100
    }
    if ($Port) {
        $settings.LastSerial = @{ PortName = $Port; BaudRate = 115200; DataBits = 8; Parity = 'None'; StopBits = 'One'; Handshake = 'None' }
    }
    [System.IO.File]::WriteAllText($settingsFile, ($settings | ConvertTo-Json -Depth 4))
    $sandboxExe = Join-Path $sandbox $executable.Name
    $launcherProcess = Start-Process -FilePath $sandboxExe -WorkingDirectory $sandbox -PassThru
    $appProcess = $launcherProcess

    # 发布 EXE 解包后会退出，子进程参数里保留这次测试的唯一启动路径。
    if (-not (Test-Path -LiteralPath $runtimeConfig) -and $launcherProcess.WaitForExit(15000)) {
        if ($launcherProcess.ExitCode -ne 0) {
            throw "启动器退出码为 $($launcherProcess.ExitCode)。"
        }
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $child = Get-CimInstance Win32_Process -Filter "Name = 'SeriTerm.exe'" | Where-Object {
                $_.CommandLine -and $_.CommandLine.Contains('--seriterm-launcher-path') -and
                $_.CommandLine.IndexOf($sandboxExe, [StringComparison]::OrdinalIgnoreCase) -ge 0
            } | Select-Object -First 1
            if ($child) {
                $appProcess = [System.Diagnostics.Process]::GetProcessById($child.ProcessId)
                [void]$appProcess.Handle
                break
            }
            Start-Sleep -Milliseconds 125
        } while ([DateTime]::UtcNow -lt $deadline)
    }

    $null = Get-Control 'SendTextBox'
    $appProcess.Refresh()
    if ($appProcess.Modules.ModuleName -notcontains 'Microsoft.UI.Xaml.dll') {
        throw '待测进程未加载 WinUI 3。请传入本次构建或发布的应用 EXE。'
    }
    $mainHandle = $appProcess.MainWindowHandle
    if ($mainHandle -eq [IntPtr]::Zero) { throw '找不到 SeriTerm 主窗口。' }

    $sendBox = Get-Control 'SendTextBox'
    $sendValue = $sendBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($sendValue.Current.Value -ne $settings.SendDraft) {
        throw '发送框未载入测试实例的独立配置。'
    }
    $null = Get-Control 'ConnectionButton'
    $null = Get-Control 'LogList'
    Save-WindowShot $mainHandle 'ui-workspace-dark.png'
    Write-Output 'PASS 工作台、串口控件和日志视图启动'

    $settingsButton = Get-Control 'SettingsButton'
    $settingsToggle = $settingsButton.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    Open-Settings
    $null = Get-Control 'SettingsCloseButton'
    Save-WindowShot $mainHandle 'ui-settings-dark.png'
    Open-AppearanceSettings
    $selectedTheme = if ($AboutDark) { '深色' } else { '浅色' }
    Select-ComboOption (Get-Control 'ThemeBox') $selectedTheme
    Open-AppearanceSettings
    Save-WindowShot $mainHandle 'ui-appearance-light.png'
    if ($CheckPicker) {
        $backgroundBox = Get-Control 'BackgroundBox'
        Select-ComboOption $backgroundBox '自定义图片'
        $imageButton = Wait-Ui '选择图片按钮' { Find-Ui $automation::NameProperty '选择图片…' $controlType::Button }
        $imageButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $picker = Wait-Ui '背景图片选择器' { Find-Ui $automation::NameProperty '选择 SeriTerm 背景图片' $controlType::Window }
        $picker.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        $null = Wait-Ui '关闭背景图片选择器' { -not (Find-Ui $automation::NameProperty '选择 SeriTerm 背景图片') }
        Open-AppearanceSettings
        Select-ComboOption (Get-Control 'BackgroundBox') '纯色'
        Write-Output 'PASS 打开并取消背景图片选择器'
    }
    Open-AppearanceSettings
    Open-Settings
    $null = Get-Control 'AboutButton'
    Save-WindowShot $mainHandle 'ui-settings-light.png'
    Invoke-Control 'AboutButton'
    $about = Wait-Ui '关于窗口' { Find-Ui $automation::NameProperty '关于 SeriTerm 串口调试助手' }
    $null = Get-Control 'RepositoryButton'
    $aboutShot = if ($AboutDark) { 'ui-about-dark.png' } else { 'ui-about-light.png' }
    Save-WindowShot $mainHandle $aboutShot
    Invoke-Control 'AboutCaptionCloseButton'
    $null = Wait-Ui '关闭关于窗口' { -not (Find-Ui $automation::AutomationIdProperty 'AboutCaptionCloseButton') }
    if (Find-Ui $automation::AutomationIdProperty 'SettingsCloseButton') {
        Invoke-Control 'SettingsCloseButton'
    }
    Write-Output 'PASS 设置、主题和模态关于窗口'

    if ($Port) {
        Invoke-Control 'ConnectionButton'
        $null = Wait-Ui "打开 $Port" {
            $connection = Find-Ui $automation::AutomationIdProperty 'ConnectionButton'
            $connection -and $connection.Current.Name -match '关闭|断开'
        }
        Set-Text $sendBox $SearchText
        for ($i = 0; $i -lt $SendClicks; $i++) {
            Invoke-Control 'SendButton'
            Start-Sleep -Milliseconds 125
        }
        $logList = Get-Control 'LogList'
        $logText = $logList.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern)
        $null = Wait-Ui '串口回环日志' {
            $text = $logText.DocumentRange.GetText(-1)
            $occurrences = [regex]::Matches($text, [regex]::Escape($SearchText)).Count
            $occurrences -ge ($SendClicks * 2)
        }
        Write-Output "PASS $Port 发送和回环接收"
        if (-not $SkipAutoScrollCheck) {
            $follow = Get-Control 'AutoScrollToggle'
            $followState = $follow.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            $scroll = $logList.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            for ($i = 0; $i -lt 50 -and -not $scroll.Current.VerticallyScrollable; $i++) {
                Invoke-Control 'SendButton'
                Start-Sleep -Milliseconds 100
            }
            if (-not $scroll.Current.VerticallyScrollable) { throw '回环日志没有超出视口。' }
            $scroll.SetScrollPercent(-1, 0)
            $null = Wait-Ui '向上滚动后暂停跟随' {
                $followState.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off
            }
            $scroll.SetScrollPercent(-1, 100)
            $null = Wait-Ui '滚到底后恢复跟随' {
                $followState.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
            }
            Write-Output 'PASS 暂停及恢复跟随'
        }
    }

    Invoke-Control 'LogSearchButton'
    $searchBox = Get-Control 'SearchBox'
    if ($SearchInputMode -eq 'Keys') {
        Set-Foreground $mainHandle
        $searchBox.SetFocus()
        [System.Windows.Forms.SendKeys]::SendWait($SearchText)
    }
    else {
        Set-Text $searchBox $SearchText
    }
    $searchValue = $searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($searchValue.Current.Value -ne $SearchText) { throw '搜索框未保留输入。' }
    $null = Get-Control 'SearchStatus'
    if ($Port) {
        $null = Wait-Ui '搜索结果' {
            $next = Find-Ui $automation::AutomationIdProperty 'SearchNext'
            $next -and $next.Current.IsEnabled
        }
        Invoke-Control 'SearchNext'
        if (-not $SkipAutoScrollCheck) {
            $null = Wait-Ui '跳到搜索结果后暂停跟随' {
                $followState.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off
            }
        }
    }
    Save-WindowShot $mainHandle 'ui-search-light.png'
    Write-Output 'PASS 查找日志'

    if (-not $appProcess.CloseMainWindow() -or -not $appProcess.WaitForExit(8000)) {
        throw '测试实例未正常关闭。'
    }
    if ($appProcess.ExitCode -ne 0) { throw "测试实例退出码为 $($appProcess.ExitCode)。" }
    $saved = Get-Content -LiteralPath $settingsFile -Encoding utf8 -Raw | ConvertFrom-Json
    $expectedTheme = if ($AboutDark) { 'Dark' } else { 'Light' }
    if ($saved.Theme -ne $expectedTheme) { throw '主题未持久化。' }
    Write-Output 'PASS 正常关闭并持久化主题'
}
finally {
    if ($appProcess -and -not $appProcess.HasExited) {
        $appProcess.Kill()
        [void]$appProcess.WaitForExit(3000)
    }
    if ($appProcess) { $appProcess.Dispose() }
    if ($launcherProcess -and -not [object]::ReferenceEquals($launcherProcess, $appProcess)) {
        $launcherProcess.Dispose()
    }
    if (Test-Path -LiteralPath $sandbox) {
        $resolvedSandbox = (Resolve-Path -LiteralPath $sandbox).Path
        if ((Split-Path -Parent $resolvedSandbox) -eq $tempRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) -and
            (Split-Path -Leaf $resolvedSandbox) -match '^SeriTerm-winui-smoke-[0-9a-f]{32}$') {
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                try {
                    Remove-Item -LiteralPath $resolvedSandbox -Recurse -Force -ErrorAction Stop
                    break
                }
                catch {
                    if ($attempt -eq 3) { Write-Warning "无法清理临时测试目录：$resolvedSandbox" }
                    else { Start-Sleep -Milliseconds 300 }
                }
            }
        }
    }
}
