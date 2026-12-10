<#
  阅微 · 发布签名脚本（Elapslight）
  =================================
  对发布目录里的 Yuewei.exe 做 Authenticode 签名，并验证签名状态。

  用法（在仓库根目录）：
    powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Path dist\v1.0.7
    powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Path dist\v1.0.7 -Thumbprint <证书指纹>

  证书选择：
    - 传入 -Thumbprint 时使用指定证书（购买正式证书后用它）；
    - 否则使用本机 CurrentUser\My 中 Subject 含 Elapslight 的代码签名证书
      （可用 tools\create-signing-cert.ps1 生成自签名证书）。

  说明：
    自签名证书只说明「签名者是谁」，不会让 SmartScreen 自动放行；
    正式分发建议购买受信任的 OV/EV 代码签名证书，或为开源项目申请 SignPath Foundation。
#>
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Thumbprint = '',
    [string]$TimestampServer = 'http://timestamp.digicert.com',
    [switch]$IncludeDll
)
$ErrorActionPreference = 'Stop'

# ---------- 收集待签名文件 ----------
$targets = @()
if (Test-Path -LiteralPath $Path -PathType Container) {
    $targets += Get-ChildItem -LiteralPath $Path -Recurse -Filter 'Yuewei.exe' -File
    if ($IncludeDll) {
        $targets += Get-ChildItem -LiteralPath $Path -Recurse -Filter 'Yuewei.dll' -File
    }
}
elseif (Test-Path -LiteralPath $Path -PathType Leaf) {
    $targets += Get-Item -LiteralPath $Path
}
if ($targets.Count -eq 0) {
    Write-Error "没有找到可签名的文件：$Path"
    exit 2
}

# ---------- 选择证书 ----------
if ($Thumbprint) {
    $cert = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -eq $Thumbprint } | Select-Object -First 1
}
else {
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
        Where-Object { $_.Subject -like '*Elapslight*' } | Select-Object -First 1
}
if (-not $cert) {
    Write-Error '没有可用的代码签名证书。先运行 tools\create-signing-cert.ps1 生成自签名证书，或用 -Thumbprint 指定正式证书。'
    exit 2
}

Write-Host ("证书：{0}" -f $cert.Subject)
Write-Host ("指纹：{0}  有效期至：{1:yyyy-MM-dd}" -f $cert.Thumbprint, $cert.NotAfter)

# ---------- 签名 ----------
$failed = 0
foreach ($file in $targets) {
    $name = $file.Name
    try {
        $sig = Set-AuthenticodeSignature -FilePath $file.FullName -Certificate $cert `
            -HashAlgorithm SHA256 -TimestampServer $TimestampServer
        if ($sig.Status -ne 'Valid') {
            # 时间戳服务器不可达时退化为不带时间戳的签名（本机可用，发布建议带时间戳）
            $sig = Set-AuthenticodeSignature -FilePath $file.FullName -Certificate $cert -HashAlgorithm SHA256
        }
        $check = Get-AuthenticodeSignature -FilePath $file.FullName
        $ok = $check.Status -eq 'Valid'
        if (-not $ok) { $failed++ }
        Write-Host ("{0} {1}  状态={2}  签名者={3}" -f ($(if ($ok) { '[OK]  ' } else { '[FAIL]' })), $name,
            $check.Status, $check.SignerCertificate.Subject)
    }
    catch {
        $failed++
        Write-Host ("[FAIL] {0}: {1}" -f $name, $_.Exception.Message)
    }
}

if ($failed -gt 0) {
    Write-Host "签名失败：$failed 个文件" -ForegroundColor Red
    exit 2
}
Write-Host "签名完成，全部验证通过。" -ForegroundColor Green
exit 0
