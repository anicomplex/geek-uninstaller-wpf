# 拍 README 用的截图。会改动已安装程序的登记和系统显示设置，只能在用完就销毁的 GitHub Actions 机器上运行。
param([Parameter(Mandatory)][string]$Exe, [string]$Output = 'docs/images')
$ErrorActionPreference = 'Stop'
if (!$env:GITHUB_ACTIONS) { throw '只能在 GitHub Actions 上运行' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Shot {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr window);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] packet);
    // 设置里“缩放”用的接口，没有公开文档：类型 -3 读取、-4 设置，单位是相对推荐值的档位（100、125、150…）
    public static string Scale(int steps) {
        uint paths, modes;
        GetDisplayConfigBufferSizes(2, out paths, out modes);
        byte[] path = new byte[paths * 72], mode = new byte[modes * 64];
        int code = QueryDisplayConfig(2, ref paths, path, ref modes, mode, IntPtr.Zero);
        if (code != 0) return "QueryDisplayConfig " + code;
        byte[] get = new byte[32], set = new byte[24];
        BitConverter.GetBytes(-3).CopyTo(get, 0); BitConverter.GetBytes(32).CopyTo(get, 4); Array.Copy(path, 0, get, 8, 12);
        code = DisplayConfigGetDeviceInfo(get);
        if (code != 0) return "读取缩放 " + code;
        int min = BitConverter.ToInt32(get, 20), max = BitConverter.ToInt32(get, 28), target = Math.Min(max, min + steps);
        BitConverter.GetBytes(-4).CopyTo(set, 0); BitConverter.GetBytes(24).CopyTo(set, 4); Array.Copy(path, 0, set, 8, 12); BitConverter.GetBytes(target).CopyTo(set, 20);
        return "缩放范围 " + min + " 到 " + max + "，设为 " + target + "，返回 " + DisplayConfigSetDeviceInfo(set);
    }
}
'@
[void][Shot]::SetProcessDpiAwarenessContext([IntPtr]-4)
New-Item -ItemType Directory -Force $Output | Out-Null
$A = [System.Windows.Automation.AutomationElement]
$cv = 'Software\Microsoft\Windows\CurrentVersion'

# ---- 显示设置：分辨率 1920×1080，缩放 150%，纯色桌面 ----
try { Set-DisplayResolution -Width 1920 -Height 1080 -Force } catch { Write-Host "分辨率：$_" }
Start-Sleep 2
Write-Host ([Shot]::Scale(2))
Start-Sleep 2
Get-Process | Where-Object { $_.MainWindowHandle -ne 0 } | ForEach-Object { Write-Host "窗口：$($_.Name) $($_.MainWindowTitle)" }
(New-Object -ComObject Shell.Application).MinimizeAll()

# ---- 示例软件：只留下几个常见的免费软件 ----
choco install -y --no-progress vlc notepadplusplus everything keepassxc audacity sumatrapdf.install | Select-String 'installed \d|ERROR|was successful' | ForEach-Object { Write-Host $_ }
$keep = '^(7-Zip|VLC|Notepad\+\+|Everything|KeePassXC|Audacity|SumatraPDF|Google Chrome$|Mozilla Firefox|Git$|Node\.js|CMake$|GitHub CLI|Inno Setup)'
$shown = @()
foreach ($root in "HKLM:\$cv\Uninstall", "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "HKCU:\$cv\Uninstall") {
    foreach ($key in Get-ChildItem $root -ErrorAction SilentlyContinue) {
        $app = Get-ItemProperty $key.PSPath
        if (!$app.DisplayName) { continue }
        if ($app.DisplayName -match $keep) { $shown += $app; Write-Host "保留：$($app.DisplayName) | $($app.InstallLocation) | $($app.DisplayIcon)" }
        else { Set-ItemProperty $key.PSPath SystemComponent 1 -ErrorAction SilentlyContinue }
    }
}

# ---- 使用记录：与 Windows 的格式一致 ----
function Rot13($text) { -join ($text.ToCharArray() | ForEach-Object { $c = [int]$_; if ($c -ge 65 -and $c -le 90) { [char](($c - 65 + 13) % 26 + 65) } elseif ($c -ge 97 -and $c -le 122) { [char](($c - 97 + 13) % 26 + 97) } else { $_ } }) }
$assist = "HKCU:\$cv\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"
New-Item -Force $assist | Out-Null
$usage = @{ 'Google Chrome' = 0, 412; 'Mozilla Firefox' = 9, 37; 'Notepad' = 1, 96; 'Everything' = 0, 158; 'VLC' = 12, 23; '7-Zip' = 5, 41; 'KeePassXC' = 2, 64; 'Audacity' = 214, 3; 'SumatraPDF' = 46, 12 }
$paths = @{ 'Google Chrome' = 'Google\Chrome\Application\chrome.exe'; 'Mozilla Firefox' = 'Mozilla Firefox\firefox.exe'; 'Notepad' = 'Notepad++\notepad++.exe'; 'Everything' = 'Everything\Everything.exe'; 'VLC' = 'VideoLAN\VLC\vlc.exe'; '7-Zip' = '7-Zip\7zFM.exe'; 'KeePassXC' = 'KeePassXC\KeePassXC.exe'; 'Audacity' = 'Audacity\Audacity.exe'; 'SumatraPDF' = 'SumatraPDF\SumatraPDF.exe' }
foreach ($name in $usage.Keys) {
    $target = Join-Path $env:ProgramFiles $paths[$name]
    if (!(Test-Path $target)) { Write-Host "没有找到 $target"; continue }
    $days, $count = $usage[$name]
    $data = New-Object byte[] 72
    [BitConverter]::GetBytes([int]$count).CopyTo($data, 4)
    [BitConverter]::GetBytes([int](90000 + $count * 41000)).CopyTo($data, 12)
    [BitConverter]::GetBytes((Get-Date).AddDays(-$days).AddMinutes(-25).ToFileTimeUtc()).CopyTo($data, 60)
    Set-ItemProperty $assist (Rot13 $target) $data
}

# ---- 启动项和垃圾 ----
Set-ItemProperty "HKCU:\$cv\Run" 'Everything' "`"$env:ProgramFiles\Everything\Everything.exe`" -startup"
Set-ItemProperty "HKCU:\$cv\Run" 'KeePassXC' "`"$env:ProgramFiles\KeePassXC\KeePassXC.exe`" --minimized"
function Junk($path, [double]$mb) {
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    fsutil file createnew $path ([long]($mb * 1MB)) | Out-Null
}
Junk "$env:LOCALAPPDATA\Google\Chrome\User Data\Default\Cache\Cache_Data\f_000001" 486
'{}' | Set-Content "$env:LOCALAPPDATA\Google\Chrome\User Data\Local State"; '{}' | Set-Content "$env:LOCALAPPDATA\Google\Chrome\User Data\Default\Preferences"
Junk "$env:APPDATA\Code\CachedData\a\main.code" 213
'{}' | Set-Content "$env:APPDATA\Code\Local State"; '{}' | Set-Content "$env:APPDATA\Code\Preferences"
Junk "$env:LOCALAPPDATA\npm-cache\_cacache\content-v2\a" 174

# ---- 拍摄 ----
function Find($root, $property, $value, [int]$seconds = 25) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($property, $value)
    $until = (Get-Date).AddSeconds($seconds)
    do {
        $found = $root.FindFirst('Descendants', $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $until)
    throw "没有找到界面元素：$value"
}
function Open-App($theme, $light, $dark) {
    $folder = "$env:LOCALAPPDATA\PureUninstaller"
    New-Item -ItemType Directory -Force $folder | Out-Null
    # 不用云母：它会透出桌面颜色，每次拍出来不一样
    [IO.File]::WriteAllText("$folder\settings.json", (@{ Theme = $theme; LightTheme = $light; DarkTheme = $dark; UseMica = $false; UseMotion = $false } | ConvertTo-Json))
    $script:process = Start-Process $Exe -PassThru
    $script:window = Find $A::RootElement $A::ProcessIdProperty $process.Id 40
    $script:handle = [IntPtr]$window.Current.NativeWindowHandle
    $scale = [Shot]::GetDpiForWindow($handle) / 96
    Write-Host "窗口缩放 $scale，$($window.Current.Name)，$($window.Current.ClassName)，$($window.Current.BoundingRectangle)"
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    [void][Shot]::SetWindowPos($handle, [IntPtr]::Zero, 60, 0, [int](1080 * $scale), [Math]::Min($area.Height, [int](660 * $scale)), 0x40)
    [void][Shot]::SetForegroundWindow($handle)
    Start-Sleep 7
}
function Close-App { $script:process.Kill(); [void]$script:process.WaitForExit(5000); Start-Sleep 1 }
function Go($page, $seconds) {
    (Find $window $A::AutomationIdProperty $page).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep $seconds
}
function Take($file) {
    [void][Shot]::SetCursorPos(1910, 500)
    Start-Sleep -Milliseconds 600
    $r = New-Object Shot+RECT
    [void][Shot]::DwmGetWindowAttribute($handle, 9, [ref]$r, 16)
    $bitmap = New-Object System.Drawing.Bitmap(($r.R - $r.L), ($r.B - $r.T))
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($r.L, $r.T, 0, 0, $bitmap.Size)
    $path = Join-Path (Resolve-Path $Output) "$file.png"
    $bitmap.Save($path)
    $graphics.Dispose(); $bitmap.Dispose()
    Write-Host "已拍 $file：$([int]((Get-Item $path).Length / 1KB)) KB"
}
function Check($name) {
    $both = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)))
    $box = $window.FindFirst('Descendants', $both)
    if ($box) { $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() } else { Write-Host "没有找到复选框 $name" }
}

# 出错时把整个屏幕缩小后写进日志，方便远程排查
trap {
    $full = New-Object System.Drawing.Bitmap(1920, 1080)
    [System.Drawing.Graphics]::FromImage($full).CopyFromScreen(0, 0, 0, 0, $full.Size)
    $small = New-Object System.Drawing.Bitmap($full, 960, 540)
    $stream = New-Object IO.MemoryStream
    $small.Save($stream, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    Write-Host "SCREEN:$([Convert]::ToBase64String($stream.ToArray()))"
    break
}
Open-App 'Light' 'pine' 'night-pine'
Take 'apps-light'
Go 'NavJunk' 25
Take 'junk'
Go 'NavStartup' 6
Take 'startup'
Go 'NavDesktop' 2
$shown | Where-Object { $_.DisplayName -match '^(VLC|Audacity|SumatraPDF)' } | ForEach-Object { Check $_.DisplayName }
Start-Sleep 1
(Find $window $A::AutomationIdProperty 'BatchButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep 2
Take 'batch'
Close-App
Open-App 'Dark' 'pine' 'night-pine'
Take 'apps-dark'
Close-App
Open-App 'Dark' 'pine' 'dusk'
Go 'NavSettings' 2
Take 'settings'
Close-App
