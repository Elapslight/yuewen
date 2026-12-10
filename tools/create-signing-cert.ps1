<#
  阅微 · 生成自签名代码签名证书（Elapslight）
  ==========================================
  在「当前用户」证书存储中创建一张代码签名证书，并把它加入本机的
  「受信任的根证书颁发机构 + 受信任的发布者」，这样本机生成的签名会显示为有效。

  注意：
    · 私钥只保存在本机证书存储（CurrentUser\My），本仓库不会、也不应包含私钥；
    · 自签名证书不会被别人的电脑默认信任，也不会建立 SmartScreen 信誉；
      分发给他人时请购买受信任的代码签名证书，或用 sign-release.ps1 的 -Thumbprint 指定它。

  用法（在仓库根目录）：
    powershell -ExecutionPolicy Bypass -File tools\create-signing-cert.ps1
#>
param(
    [string]$Subject = 'CN=Elapslight, O=Elapslight, C=CN',
    [int]$Years = 3,
    [string]$ExportCer = ''
)
$ErrorActionPreference = 'Stop'

$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -like '*Elapslight*' } | Select-Object -First 1

if ($cert) {
    Write-Host ("已有证书：{0}  指纹：{1}  有效期至：{2:yyyy-MM-dd}" -f $cert.Subject, $cert.Thumbprint, $cert.NotAfter)
}
else {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
        -FriendlyName 'Yuewei Code Signing (Elapslight)' -KeyAlgorithm RSA -KeyLength 3072 `
        -HashAlgorithm SHA256 -KeyUsage DigitalSignature `
        -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddYears($Years)
    Write-Host ("已创建证书：{0}  指纹：{1}" -f $cert.Subject, $cert.Thumbprint)
}

foreach ($storeName in @('Root', 'TrustedPublisher')) {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, 'CurrentUser')
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $store.Add($cert)
    $store.Close()
    Write-Host ("已加入本机信任：CurrentUser\{0}" -f $storeName)
}

if (-not $ExportCer) {
    $ExportCer = Join-Path $PSScriptRoot 'signing\Elapslight-code-signing.cer'
}
$dir = Split-Path $ExportCer -Parent
if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
Export-Certificate -Cert $cert -FilePath $ExportCer -Type CERT | Out-Null
Write-Host ("公钥证书已导出：{0}" -f $ExportCer)
Write-Host ''
Write-Host '完成。现在可以对发布目录签名：powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Path dist\v1.0.7'
