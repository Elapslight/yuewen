# 阅微 UI 自动化冒烟测试（开发辅助）
# 用法: pwsh -File tools/ui_probe.ps1
# 验证：
#   1) 未配置 AI 时点"全部分析"不会闪退，而是弹出"需要先配置 AI 接口"对话框
#   2) 手工抓取会写入 runs.log 并记录 LastRunDate
#   3) 再次启动不会重复抓取（runs.log 不新增 START 行）

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms

$root = "D:\AI work\projects\yuewei"
$data = Join-Path $root ".uitest"
$exe  = Join-Path $root "src\Yuewei\bin\Debug\net8.0-windows\Yuewei.exe"

function Stop-App {
    Get-Process Yuewei -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 40; $i++) {
        if (-not (Get-Process Yuewei -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "无法结束残留的 Yuewei 进程"
}

function Start-App {
    $env:YUEWEI_DATA = $data
    # redirect stdio: a GUI child inheriting the console pipe would keep the caller waiting
    $p = Start-Process -FilePath $exe -PassThru `
        -RedirectStandardOutput (Join-Path $data "stdout.log") `
        -RedirectStandardError  (Join-Path $data "stderr.log")
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 250
        if ($p.MainWindowHandle -ne 0) { return $p }
        if ($p.HasExited) { throw "应用启动后立即退出，exit=$($p.ExitCode)" }
    }
    throw "等待窗口超时"
}

function Find-ByName([string]$name, $scope = [System.Windows.Automation.AutomationElement]::RootElement) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

# 精确到控件类型，避免命中同名 TextBlock
function Find-Control([string]$name, $ctrlType, $scope = [System.Windows.Automation.AutomationElement]::RootElement) {
    $conds = @(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ctrlType))
    )
    $and = New-Object System.Windows.Automation.AndCondition($conds)
    return $scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $and)
}

function Click-Control($el) {
    if (-not $el) { return $false }
    try {
        $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        return $true
    } catch {
        try {
            $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            return $true
        } catch { return $false }
    }
}

function Dialog-Text($win) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $out = @()
    foreach ($e in $all) { if ($e.Current.Name) { $out += $e.Current.Name } }
    return ($out -join " / ")
}

function Wait-Dialog([string]$title, [int]$seconds = 6) {
    for ($i = 0; $i -lt ($seconds * 2); $i++) {
        $d = Find-ByName $title
        if ($d) { return $d }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

# ---------- 0) 准备干净数据：默认设置 + 演示数据 + 关闭每日执行/信息源 ----------
Stop-App
Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $data | Out-Null
$env:YUEWEI_DATA = $data

Push-Location (Split-Path $exe)
& $exe --capture *> $null
Start-Sleep -Seconds 8
Stop-App
Pop-Location

$settingsFile = Join-Path $data "settings.json"
$s = Get-Content $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
$s.DailyEnabled = $false
$s.ApiKey = ""
$s.LastRunDate = ""
$s.LastRunAt = ""
$s | ConvertTo-Json -Depth 8 | Set-Content $settingsFile -Encoding UTF8

# 让抓取阶段瞬间结束，以便验证日志逻辑
$sourcesFile = Join-Path $data "sources.json"
$src = Get-Content $sourcesFile -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($x in $src) { $x.Enabled = $false }
$src | ConvertTo-Json -Depth 8 | Set-Content $sourcesFile -Encoding UTF8
"准备完成：$data"

# ---------- 1) 未配置 AI 点分析：应弹窗且不闪退 ----------
$p = Start-App
Start-Sleep -Seconds 2
$win = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)

$nav = Find-Control "AI 分析" ([System.Windows.Automation.ControlType]::RadioButton) $win
if ($nav) { Click-Control $nav | Out-Null; Start-Sleep -Milliseconds 900 }

$btn = Find-Control "全部分析" ([System.Windows.Automation.ControlType]::Button) $win
if (-not $btn) { throw "找不到「全部分析」按钮" }
Click-Control $btn | Out-Null
$dlg = Wait-Dialog "阅微 · 需要先配置 AI 接口"
if ($p.HasExited) { "结果1 失败：点击分析后进程退出（闪退）" }
else { "结果1 进程存活 ✓" }
if ($dlg) {
    "结果1 弹窗出现 ✓：" + (Dialog-Text $dlg)
    Click-Control (Find-Control "否" ([System.Windows.Automation.ControlType]::Button) $dlg) | Out-Null
    Start-Sleep -Milliseconds 700
    if ($p.HasExited) { "结果1 失败：关闭弹窗后退出" } else { "结果1 关闭弹窗后仍存活 ✓" }
} else { "结果1 失败：未检测到配置提醒弹窗" }
Stop-App

# ---------- 2) 手工抓取：应写日志 + 记录 LastRunDate ----------
$logFile = Join-Path $data "runs.log"
Remove-Item $logFile -Force -ErrorAction SilentlyContinue
$p = Start-App
Start-Sleep -Seconds 2
$win = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$runBtn = Find-Control "立即抓取" ([System.Windows.Automation.ControlType]::Button) $win
if (-not $runBtn) { throw "找不到「立即抓取」按钮" }
Click-Control $runBtn | Out-Null

$confirm = Wait-Dialog "阅微 · 未配置 AI 接口" 4
if ($confirm) {
    Click-Control (Find-Control "确定" ([System.Windows.Automation.ControlType]::Button) $confirm) | Out-Null
    "结果2 未配置 AI 时先询问再抓取 ✓"
}

$done = $false
for ($i = 0; $i -lt 90; $i++) {
    Start-Sleep -Seconds 1
    if ($p.HasExited) { break }
    if (Test-Path $logFile) {
        $lines = Get-Content $logFile -Encoding UTF8
        if ($lines -match "\tOK\t") { $done = $true; break }
    }
}
if ($p.HasExited) { "结果2 失败：抓取过程中退出" }
$s2 = Get-Content $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
"结果2 runs.log " + $(if ($done) { "已写入 ✓" } else { "未完成（超时）" })
"结果2 LastRunDate=" + $s2.LastRunDate + "  LastRunAt=" + $s2.LastRunAt
if (Test-Path $logFile) { "结果2 日志：" + ((Get-Content $logFile -Encoding UTF8) -join " | ") }
Stop-App

# ---------- 3) 重新启动：不应再次自动抓取 ----------
$before = if (Test-Path $logFile) { (Get-Content $logFile -Encoding UTF8 | Measure-Object).Count } else { 0 }
$p = Start-App
Start-Sleep -Seconds 12
$after = if (Test-Path $logFile) { (Get-Content $logFile -Encoding UTF8 | Measure-Object).Count } else { 0 }
if ($p.HasExited) { "结果3 失败：第二次启动后退出" }
"结果3 日志行数 before=$before after=$after " + $(if ($after -eq $before) { "→ 未重复抓取 ✓" } else { "→ 仍在重复抓取 ✗" })
Stop-App
"完成"
