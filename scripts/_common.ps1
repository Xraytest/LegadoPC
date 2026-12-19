$ErrorActionPreference = "Stop"
$script:RepoRoot = Split-Path -Parent $PSScriptRoot

function Get-DotnetExe {
    if ($env:DOTNET_EXE -and (Test-Path $env:DOTNET_EXE)) { return $env:DOTNET_EXE }
    $candidates = @(
        "C:\Users\cheng\.dotnet9\dotnet.exe",
        (Join-Path $env:USERPROFILE ".dotnet9\dotnet.exe"),
        "C:\Program Files\dotnet\dotnet.exe"
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "未找到 dotnet，请安装 .NET 9 SDK 或设置环境变量 DOTNET_EXE"
}
