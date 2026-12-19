. (Join-Path $PSScriptRoot "_common.ps1")
$dotnet = Get-DotnetExe
Write-Host "使用 dotnet: $dotnet"
& $dotnet test (Join-Path $RepoRoot "tests\LegadoPC.Core.Tests\LegadoPC.Core.Tests.csproj") --logger "console;verbosity=normal"
if ($LASTEXITCODE -ne 0) { throw "测试失败" }
Write-Host "全部测试通过。"
