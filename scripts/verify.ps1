param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Push-Location $root
try {
    Write-Host "[1/4] 安装并构建 WebUI"
    npm ci --prefix src/ClassCall.OfficeWeb
    npm run build --prefix src/ClassCall.OfficeWeb

    Write-Host "[2/4] 还原 .NET 依赖"
    dotnet restore ClassCall.sln

    Write-Host "[3/4] 运行协议与办公室端测试"
    dotnet test tests/ClassCall.Protocol.Tests/ClassCall.Protocol.Tests.csproj -c $Configuration --no-restore
    dotnet test tests/ClassCall.OfficeServer.Tests/ClassCall.OfficeServer.Tests.csproj -c $Configuration --no-restore

    Write-Host "[4/4] 编译教室插件和办公室服务器"
    dotnet build src/ClassCall.ClassroomPlugin/ClassCall.ClassroomPlugin.csproj -c $Configuration --no-restore -p:GenerateHashSummary=false
    dotnet build src/ClassCall.OfficeServer/ClassCall.OfficeServer.csproj -c $Configuration --no-restore

    Write-Host "验证完成。"
}
finally {
    Pop-Location
}
