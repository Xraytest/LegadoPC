. (Join-Path $PSScriptRoot "_common.ps1")
$dotnet = Get-DotnetExe
Write-Host "使用 dotnet: $dotnet"
& $dotnet build (Join-Path $RepoRoot "src\LegadoPC.Core\LegadoPC.Core.csproj") -c Debug -v minimal
if ($LASTEXITCODE -ne 0) { throw "Core 构建失败" }
& $dotnet build (Join-Path $RepoRoot "src\LegadoPC.App\LegadoPC.App.csproj") -c Debug -v minimal
if ($LASTEXITCODE -ne 0) { throw "App 构建失败" }
& $dotnet build (Join-Path $RepoRoot "tests\LegadoPC.Core.Tests\LegadoPC.Core.Tests.csproj") -c Debug -v minimal
if ($LASTEXITCODE -ne 0) { throw "测试项目构建失败" }
Write-Host "构建完成。"
