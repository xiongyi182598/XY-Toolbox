# Copyright (c) 2026 XY Studio. All Rights Reserved.
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$acadDir = 'C:\Program Files\Autodesk\AutoCAD 2024'
if (-not (Test-Path "$acadDir\accoremgd.dll")) {
    foreach ($cand in @('D:\AUTO-CAD2024\AutoCAD 2024', 'D:\Program Files\Autodesk\AutoCAD 2024')) {
        if (Test-Path "$cand\accoremgd.dll") { $acadDir = $cand; break }
    }
}
$outDll = Join-Path $PSScriptRoot 'XY_ProjectSync.dll'
$nextDll = Join-Path $PSScriptRoot 'XY_ProjectSync_next.dll'
$srcFile = Join-Path $PSScriptRoot 'ProjectSyncService.cs'
$obfInDir = Join-Path $PSScriptRoot '_obf_in'
$obfOutDir = Join-Path $PSScriptRoot '_obf_out'
$obfCfg = Join-Path $PSScriptRoot '_obfuscar.xml'

$refs = @(
    "/reference:$acadDir\accoremgd.dll",
    "/reference:$acadDir\acdbmgd.dll",
    "/reference:$acadDir\acmgd.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Web.Extensions.dll",
    "/reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll",
    "/reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll"
)

New-Item -ItemType Directory -Path $obfInDir -Force | Out-Null
New-Item -ItemType Directory -Path $obfOutDir -Force | Out-Null
$rawDll = Join-Path $obfInDir 'XY_ProjectSync.dll'

$argsList = @("/nologo", "/optimize+", "/debug-", "/codepage:65001", "/target:library", "/platform:x64", "/out:$rawDll") + $refs + @($srcFile)
& $csc $argsList
if ($LASTEXITCODE -ne 0) {
    Remove-Item -Path $obfInDir, $obfOutDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Error "编译失败，退出码: $LASTEXITCODE"
    exit $LASTEXITCODE
}

$obfExe = $null
$cmdObf = Get-Command obfuscar.console -ErrorAction SilentlyContinue
if ($cmdObf) { $obfExe = $cmdObf.Source }
elseif (Test-Path "$env:USERPROFILE\.dotnet\tools\obfuscar.console.exe") {
    $obfExe = "$env:USERPROFILE\.dotnet\tools\obfuscar.console.exe"
}

$finalBuilt = $rawDll
if ($obfExe) {
    $xml = @"
<?xml version='1.0'?>
<Obfuscator>
  <Var name="InPath" value="$obfInDir" />
  <Var name="OutPath" value="$obfOutDir" />
  <Var name="KeepPublicApi" value="true" />
  <Var name="HidePrivateApi" value="true" />
  <Var name="RenameProperties" value="true" />
  <Var name="RenameEvents" value="true" />
  <Var name="RenameFields" value="true" />
  <Var name="HideStrings" value="true" />
  <Var name="OptimizeMethods" value="true" />
  <Var name="SuppressIldasm" value="true" />
  <AssemblySearchPath path="$acadDir" />
  <AssemblySearchPath path="C:\Windows\Microsoft.NET\Framework64\v4.0.30319" />
  <AssemblySearchPath path="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF" />
  <Module file="`$(InPath)\XY_ProjectSync.dll" />
</Obfuscator>
"@
    [System.IO.File]::WriteAllText($obfCfg, $xml, [System.Text.Encoding]::UTF8)
    & $obfExe $obfCfg
    $obfProduced = Join-Path $obfOutDir 'XY_ProjectSync.dll'
    if ($LASTEXITCODE -eq 0 -and (Test-Path $obfProduced)) {
        $finalBuilt = $obfProduced
        Write-Host "Obfuscar IL 混淆与防反编译保护已完成" -ForegroundColor Cyan
    } else {
        Write-Warning "Obfuscar 执行未生成输出，使用 /optimize+ /debug- + SuppressIldasm 编译产物"
    }
}

Copy-Item -Path $finalBuilt -Destination $nextDll -Force
Remove-Item -Path $obfInDir, $obfOutDir, $obfCfg -Recurse -Force -ErrorAction SilentlyContinue

try {
    Copy-Item -Path $nextDll -Destination $outDll -Force -ErrorAction Stop
    Remove-Item -Path $nextDll -Force -ErrorAction SilentlyContinue
    Write-Host "编译、防反编译混淆并更新成功: $outDll" -ForegroundColor Green
} catch {
    Write-Host "编译并混淆成功: $nextDll（因 AutoCAD 正在运行锁定了旧 DLL，已暂存为 next，下次打开 CAD 将自动替换生效）" -ForegroundColor Yellow
}
