. (Join-Path $PSScriptRoot "_common.ps1")
$dotnet = Get-DotnetExe
$version = "1.3.0"
$dist = Join-Path $RepoRoot "dist"
$outDir = Join-Path $dist "win-x64"
$zipPath = Join-Path $dist "LegadoPC-$version-win-x64.zip"
Write-Host "使用 dotnet: $dotnet"
if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Force -Path $dist | Out-Null
& $dotnet publish (Join-Path $RepoRoot "src\LegadoPC.App\LegadoPC.App.csproj") -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:GenerateDocumentationFile=false `
    -o $outDir
if ($LASTEXITCODE -ne 0) { throw "发布失败" }
# 清理不需要随包发布的调试符号
Get-ChildItem $outDir -Filter "*.pdb" -ErrorAction SilentlyContinue | Remove-Item -Force
Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
$hash = (Get-FileHash (Join-Path $outDir "LegadoPC.exe") -Algorithm SHA256).Hash.ToLowerInvariant()
$zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $zipPath).Length
Write-Host "发布完成："
Write-Host "  目录：$outDir"
Write-Host "  压缩包：$zipPath ($([math]::Round($size / 1MB, 1)) MB)"
Write-Host "  LegadoPC.exe SHA256：$hash"
Write-Host "  zip SHA256：$zipHash"
