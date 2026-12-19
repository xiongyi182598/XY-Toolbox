<#
.SYNOPSIS
    一键编译 ReviewTool C# 插件（net48 Release）并部署产物到 ReviewTool 运行时目录。
#>
param(
    [string]$AcadSdkDir = "C:\Program Files\Autodesk\AutoCAD 2024"
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$reviewToolRoot = Split-Path -Parent $scriptDir
$sln = Join-Path $scriptDir "ReviewTool.sln"

Write-Host "[1/3] 正在编译 ReviewTool.sln (Release / ACAD2019_2024 net48)..." -ForegroundColor Cyan
dotnet build $sln -c Release -p:AcadTargetProfile=ACAD2019_2024 -p:AcadSdkDir="$AcadSdkDir"
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build 失败，退出码：$LASTEXITCODE"
}

Write-Host "[2/3] 正在运行 C# 单元测试..." -ForegroundColor Cyan
dotnet test (Join-Path $scriptDir "tests\ReviewTool.Core.Tests\ReviewTool.Core.Tests.csproj") -c Release --no-build
if ($LASTEXITCODE -ne 0) {
    throw "dotnet test 失败，退出码：$LASTEXITCODE"
}

Write-Host "[3/3] 正在部署程序集至 $reviewToolRoot ..." -ForegroundColor Cyan
$uiOut = Join-Path $scriptDir "src\ReviewTool.UI\bin\Release\net48"
$artifacts = @(
    "ReviewTool.Abstractions.dll",
    "ReviewTool.Abstractions.pdb",
    "ReviewTool.Core.dll",
    "ReviewTool.Core.pdb",
    "ReviewTool.Host.AutoCAD.dll",
    "ReviewTool.Host.AutoCAD.pdb",
    "ReviewTool.UI.dll",
    "ReviewTool.UI.pdb"
)

foreach ($file in $artifacts) {
    $src = Join-Path $uiOut $file
    if (Test-Path $src) {
        Copy-Item $src (Join-Path $reviewToolRoot $file) -Force
    }
}

Write-Host "ReviewTool 编译与部署完成！" -ForegroundColor Green
