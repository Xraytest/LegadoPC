. (Join-Path $PSScriptRoot "_common.ps1")
$dotnet = Get-DotnetExe
Write-Host "使用 dotnet: $dotnet"

# 同步服务端单元测试仅在本地部署目录存在时运行（服务端不随公开仓库分发）
$syncServerTest = Join-Path $RepoRoot "server\legado-sync\tests\test_sync_server.py"
if (Test-Path $syncServerTest) {
    $py = if ($env:PYTHON_EXE) { $env:PYTHON_EXE } else { "python" }
    Write-Host "使用 python: $py"
    & $py $syncServerTest
    if ($LASTEXITCODE -ne 0) { throw "同步服务端测试失败" }
} else {
    Write-Host "未找到本地同步服务端测试，跳过（服务端不随公开仓库分发）。"
}

& $dotnet test (Join-Path $RepoRoot "tests\LegadoPC.Core.Tests\LegadoPC.Core.Tests.csproj") --logger "console;verbosity=normal"
if ($LASTEXITCODE -ne 0) { throw "测试失败" }
Write-Host "全部测试通过。"
