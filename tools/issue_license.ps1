param(
    [string]$MachineCode = "*",
    [int]$Days = 365,
    [switch]$Permanent,
    [string]$Tier = "PRO"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$keyPath = Join-Path $scriptDir "license_private_key.secret.xml"

if (-not (Test-Path $keyPath)) {
    Write-Error "未找到私钥文件: $keyPath"
    exit 1
}

function ConvertTo-Base64Url([byte[]]$bytes) {
    $b64 = [Convert]::ToBase64String($bytes)
    return $b64.TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$targetMachine = $MachineCode.Trim().ToUpperInvariant()
if ([string]::IsNullOrWhiteSpace($targetMachine)) {
    $targetMachine = "*"
}

if ($Permanent) {
    $expiry = "PERM"
} else {
    $expiry = (Get-Date).AddDays($Days).ToString("yyyyMMdd")
}

$payload = "$targetMachine|$expiry|$($Tier.Trim().ToUpperInvariant())"
$payloadBytes = [System.Text.Encoding]::UTF8.GetBytes($payload)

$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
try {
    $rsa.FromXmlString((Get-Content -Path $keyPath -Raw -Encoding UTF8))
    $sigBytes = $rsa.SignData($payloadBytes, [System.Security.Cryptography.CryptoConfig]::MapNameToOID("SHA256"))
} finally {
    $rsa.Dispose()
}

$licenseKey = "XY1.$(ConvertTo-Base64Url $payloadBytes).$(ConvertTo-Base64Url $sigBytes)"

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "XY工具箱 - 离线卡密签发成功" -ForegroundColor Green
Write-Host "绑定机器码 : $targetMachine"
Write-Host "有效期至   : $expiry"
Write-Host "授权等级   : $($Tier.Trim().ToUpperInvariant())"
Write-Host "卡密内容   :" -ForegroundColor Yellow
Write-Output $licenseKey
Write-Host "========================================" -ForegroundColor Cyan
