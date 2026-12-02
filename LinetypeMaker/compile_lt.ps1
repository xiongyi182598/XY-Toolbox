$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$acadDir = 'C:\Program Files\Autodesk\AutoCAD 2024'
$outDll = Join-Path $PSScriptRoot 'XY_LinetypeMaker.dll'
$nextDll = Join-Path $PSScriptRoot 'XY_LinetypeMaker_next.dll'
$srcFiles = @(
    (Join-Path $PSScriptRoot 'LinetypeMakerService.cs'),
    (Join-Path $PSScriptRoot 'CloudWaveService.cs')
)

$refs = @(
    "/reference:$acadDir\accoremgd.dll",
    "/reference:$acadDir\acdbmgd.dll",
    "/reference:$acadDir\acmgd.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Web.Extensions.dll",
    "/reference:System.Xaml.dll",
    "/reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll",
    "/reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll",
    "/reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll"
)

$argsList = @("/nologo", "/codepage:65001", "/target:library", "/platform:x64", "/out:$nextDll") + $refs + $srcFiles
& $csc $argsList
if ($LASTEXITCODE -ne 0) {
    Write-Error "编译失败，退出码: $LASTEXITCODE"
    exit $LASTEXITCODE
}

try {
    Copy-Item -Path $nextDll -Destination $outDll -Force -ErrorAction Stop
    Remove-Item -Path $nextDll -Force -ErrorAction SilentlyContinue
    Write-Host "编译并更新成功: $outDll" -ForegroundColor Green
} catch {
    Write-Host "编译成功: $nextDll（因 AutoCAD 正在运行锁定了旧 DLL，已暂存为 next，下次打开 CAD 将自动替换生效）" -ForegroundColor Yellow
}
