$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms

Add-Type -Namespace W -Name M -MemberDefinition @"
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, System.IntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
[DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(int x, int y);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
"@

$exe = 'A:\Menyoo-DX12-v3.3.7-Windows-x64\Menyoo-DX12-v3.3.7-Windows-x64\LeonidaNet\publish\LeonidaNet.Launcher.exe'
$p = Start-Process $exe -PassThru
Start-Sleep -Seconds 7

$root = [System.Windows.Automation.AutomationElement]::RootElement
$win = $null
foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
    if ($w.Current.ProcessId -eq $p.Id) { $win = $w; break }
}
if ($null -eq $win) { Write-Host 'WINDOW NOT FOUND'; Stop-Process -Id $p.Id -Force; exit 1 }
Write-Host ('WINDOW: ' + $win.Current.Name + ' rect=' + $win.Current.BoundingRectangle)
[W.M]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 600

# нейтральный клик поtitle-бару: активировать окно (первый клик по неактивному окну может «съедаться»)
$wr = $win.Current.BoundingRectangle
[W.M]::SetCursorPos([int]($wr.X + 300), [int]($wr.Y + 10)) | Out-Null
Start-Sleep -Milliseconds 300
[W.M]::mouse_event(0x02, 0, 0, 0, [System.IntPtr]::Zero)
Start-Sleep -Milliseconds 100
[W.M]::mouse_event(0x04, 0, 0, 0, [System.IntPtr]::Zero)
Start-Sleep -Milliseconds 600
Write-Host ('pre-activate click, foreground=' + [W.M]::GetForegroundWindow())

foreach ($id in @('VodkaVersionBox', 'SkinBox')) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $el = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $el) { Write-Host ($id + ': NOT FOUND'); continue }

    Write-Host ($id + ': enabled=' + $el.Current.IsEnabled + ' rect=' + $el.Current.BoundingRectangle)

    $r = $el.Current.BoundingRectangle
    $x = [int]($r.X + $r.Width / 2); $y = [int]($r.Y + $r.Height / 2)

    # один реальный клик мышью по комбобоксу
    [W.M]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 300
    [W.M]::mouse_event(0x02, 0, 0, 0, [System.IntPtr]::Zero)   # LEFTDOWN
    Start-Sleep -Milliseconds 100
    [W.M]::mouse_event(0x04, 0, 0, 0, [System.IntPtr]::Zero)   # LEFTUP

    $state = 'Unknown'
    for ($i = 0; $i -lt 8; $i++) {
        Start-Sleep -Milliseconds 200
        try {
            $ecp = $el.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $state = [string]$ecp.Current.ExpandCollapseState
            if ($state -eq 'Opened') { break }
        } catch { $state = 'NO_PATTERN' }
    }
    Write-Host ($id + ' mouse click at (' + $x + ',' + $y + '): state=' + $state + ' foreground=' + [W.M]::GetForegroundWindow())
    try {
        $ecp = $el.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $ecp.Collapse()
    } catch { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
    Start-Sleep -Milliseconds 300
}

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Write-Host 'DONE'