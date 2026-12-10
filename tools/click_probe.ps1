# 真实鼠标点击验证：标题栏按钮（立即抓取/刷新）在 WindowChrome 拖拽区内是否可点
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class RealMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(150);
        mouse_event(0x02, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x04, 0, 0, 0, UIntPtr.Zero);
    }
}
"@

$root = "D:\AI work\projects\yuewei"
$data = Join-Path $root ".uitest"
$exe  = Join-Path $root "src\Yuewei\bin\Debug\net8.0-windows\Yuewei.exe"
$logFile = Join-Path $data "runs.log"

function Stop-App {
    Get-Process Yuewei -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 40; $i++) {
        if (-not (Get-Process Yuewei -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
}

function Find-Control([string]$name, $ctrlType, $scope) {
    $conds = @(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ctrlType))
    )
    return $scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition($conds)))
}

Stop-App
Remove-Item $logFile -Force -ErrorAction SilentlyContinue
$s = Get-Content (Join-Path $data "settings.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$s.DailyEnabled = $false; $s.ApiKey = ""; $s.LastRunDate = ""; $s.LastRunAt = ""
$s | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $data "settings.json") -Encoding UTF8

$env:YUEWEI_DATA = $data
$p = Start-Process $exe -PassThru -RedirectStandardOutput (Join-Path $data "o.log") -RedirectStandardError (Join-Path $data "e.log")
for ($i = 0; $i -lt 60; $i++) { Start-Sleep -Milliseconds 250; if ($p.MainWindowHandle -ne 0) { break } }
Start-Sleep -Seconds 2
$win = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)

$btn = Find-Control "立即抓取" ([System.Windows.Automation.ControlType]::Button) $win
if (-not $btn) { throw "找不到立即抓取按钮" }
$r = $btn.Current.BoundingRectangle
$cx = [int]($r.X + $r.Width / 2); $cy = [int]($r.Y + $r.Height / 2)
"真实点击 立即抓取 @ ($cx,$cy) ..."
[RealMouse]::Click($cx, $cy)
Start-Sleep -Seconds 2

# 未配置 AI → 应弹出确认框（窗口标题）
$dlgCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, "阅微 · 未配置 AI 接口")
$dlg = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
    [System.Windows.Automation.TreeScope]::Children, $dlgCond)
if ($dlg) {
    "对话框出现 ✓（真实鼠标点击生效）"
    $ok = Find-Control "确定" ([System.Windows.Automation.ControlType]::Button) $dlg
    if ($ok) { $ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep -Seconds 2
} else {
    "对话框未出现 ✗（点击仍被标题栏吞掉？）"
}

$done = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 1
    if (Test-Path $logFile) {
        $lines = Get-Content $logFile -Encoding UTF8
        if ($lines -match "\tOK\t") { $done = $true; break }
    }
}
$s2 = Get-Content (Join-Path $data "settings.json") -Raw -Encoding UTF8 | ConvertFrom-Json
"抓取日志 " + $(if ($done) { "已写入 ✓" } else { "未写入 ✗" })
"LastRunDate=" + $s2.LastRunDate
if (Test-Path $logFile) { "日志：" + ((Get-Content $logFile -Encoding UTF8) -join " | ") }
Stop-App
