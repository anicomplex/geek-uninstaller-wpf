# 启动程序，逐页打开并截图，再实际点一次启动项开关。出现未处理的异常时失败。
param([Parameter(Mandatory)][string]$Exe, [string]$Output = 'ui-check')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type -Namespace Native -Name User32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
'@
[void][Native.User32]::SetProcessDPIAware()
New-Item -ItemType Directory -Force $Output | Out-Null

$cv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
$name = 'PureUninstallerUiCheck'
$folder = "$env:LOCALAPPDATA\Programs\$name"
$logs = "$env:LOCALAPPDATA\PureUninstaller\Logs"

$A = [System.Windows.Automation.AutomationElement]
function Find($root, $property, $value, [int]$seconds = 20) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($property, $value)
    $until = (Get-Date).AddSeconds($seconds)
    do {
        $found = $root.FindFirst('Descendants', $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $until)
    throw "没有找到界面元素：$value"
}
# 把当前页的文字写进日志，不看截图也能核对内容
function Texts {
    $request = New-Object System.Windows.Automation.CacheRequest
    $request.TreeFilter = [System.Windows.Automation.Automation]::RawViewCondition
    $request.Push()
    try {
        $type = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $texts = $script:window.FindAll('Descendants', $type) | Where-Object { !$_.Current.IsOffscreen } | ForEach-Object { $_.Current.Name } | Where-Object { $_ }
        Write-Host "    $(($texts | Select-Object -Skip 9 -First 40) -join ' | ')"
    }
    finally { $request.Pop() }
}
function Shot($file) {
    $r = $script:window.Current.BoundingRectangle
    $bitmap = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bitmap.Size)
    $bitmap.Save((Join-Path (Resolve-Path $Output) "$file.png"))
    $graphics.Dispose(); $bitmap.Dispose()
}

# 一个假的已安装程序，自带启动项
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$env:SystemRoot\System32\charmap.exe" "$folder\demo.exe"
New-Item -Force "$cv\Uninstall\$name" | Out-Null
Set-ItemProperty "$cv\Uninstall\$name" DisplayName 'UI Check Demo'
Set-ItemProperty "$cv\Uninstall\$name" InstallLocation $folder
Set-ItemProperty "$cv\Uninstall\$name" UninstallString "`"$folder\demo.exe`""
Set-ItemProperty "$cv\Run" $name "`"$folder\demo.exe`" /tray"

$process = $null
try {
    $process = Start-Process $Exe -PassThru
    $script:window = Find $A::RootElement $A::ProcessIdProperty $process.Id 40
    [void][Native.User32]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle)
    Write-Host "窗口：$($window.Current.Name)，$($window.Current.BoundingRectangle)"
    # 列表只为看得见的行生成元素，所以先搜索
    Start-Sleep 5
    $search = (Find $window $A::NameProperty '搜索程序').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('UI Check Demo')
    [void](Find $window $A::NameProperty 'UI Check Demo')
    Shot 'Search'
    (Find $window $A::NameProperty '清除搜索').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep 1
    if ($search.Current.Value) { throw '点了清除按钮，搜索框里还有文字' }
    Start-Sleep 1

    foreach ($page in 'NavDesktop', 'NavStore', 'NavRogue', 'NavJunk', 'NavStartup', 'NavForce', 'NavMonitor', 'NavRecovery', 'NavReport', 'NavSettings') {
        (Find $window $A::AutomationIdProperty $page).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep 4
        if ($process.HasExited) { throw "打开 $page 时程序退出了" }
        Shot $page
        Write-Host "已打开 $page"
        Texts
    }

    # 停用启动项：注册表里应当出现任务管理器使用的停用标记
    (Find $window $A::AutomationIdProperty 'NavStartup').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep 4
    $both = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)))
    $switch = $window.FindFirst('Descendants', $both)
    if (!$switch) { throw '启动项页没有列出测试程序' }
    $switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep 3
    Texts
    Shot 'StartupDisabled'
    $flag = (Get-ItemProperty "$cv\Explorer\StartupApproved\Run" -ErrorAction SilentlyContinue).$name
    if (!$flag -or $flag[0] -ne 3) { throw '停用启动项没有生效' }
    if (!(Get-ItemProperty "$cv\Run").$name) { throw '停用时不应删除原有登记' }
    Write-Host '启动项停用正常'
}
finally {
    if ($process -and !$process.HasExited) { Shot 'Last' }
    if ($process -and !$process.HasExited) { $process.Kill(); [void]$process.WaitForExit(5000) }
    if (Test-Path $logs) {
        Copy-Item $logs "$Output\logs" -Recurse -Force
        Write-Host '程序日志：'
        Get-Content "$logs\*.log" -Encoding UTF8 | Select-Object -Last 60 | ForEach-Object { Write-Host "    $_" }
    }
    Remove-Item "$cv\Uninstall\$name" -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty "$cv\Run", "$cv\Explorer\StartupApproved\Run" $name -ErrorAction SilentlyContinue
    Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
}

$errors = Get-ChildItem $logs -File -ErrorAction SilentlyContinue | Select-String -SimpleMatch '未处理的异常', '程序异常退出', '后台任务出错' -Encoding UTF8
if ($errors) { $errors | ForEach-Object { Write-Host $_ }; throw '运行中出现了未处理的异常' }
Write-Host '界面检查通过'
