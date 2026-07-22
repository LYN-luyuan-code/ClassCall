param(
    [string]$Version = "0.1.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$releaseRoot = Join-Path $root "release"
$officeFolder = Join-Path $releaseRoot "ClassCall-OfficeServer-$Version-win-x64"
$officeZip = Join-Path $releaseRoot "ClassCall-OfficeServer-$Version-win-x64.zip"
$pluginOutput = Join-Path $root "src/ClassCall.ClassroomPlugin/cipx/ClassCall.ClassroomPlugin.cipx"
$pluginRelease = Join-Path $releaseRoot "ClassCall-ClassroomPlugin-$Version.cipx"
$deploymentZh = Join-Path $root "docs/部署与使用说明.md"
$deploymentEn = Join-Path $root "docs/Deployment.en.md"
$checksums = Join-Path $releaseRoot "SHA256SUMS.txt"

Push-Location $root
try {
    foreach ($guide in @($deploymentZh, $deploymentEn)) {
        if (-not (Test-Path -LiteralPath $guide -PathType Leaf)) {
            throw "缺少发布所需的部署说明：$guide"
        }
    }

    & (Join-Path $PSScriptRoot "verify.ps1") -Configuration Release

    New-Item -ItemType Directory -Force -Path $releaseRoot | Out-Null
    if (Test-Path $officeFolder) {
        Remove-Item -Recurse -Force $officeFolder
    }
    if (Test-Path $officeZip) {
        Remove-Item -Force $officeZip
    }

    dotnet publish src/ClassCall.OfficeServer/ClassCall.OfficeServer.csproj `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -o $officeFolder

    Copy-Item -Force $pluginOutput $pluginRelease
    # Keep archive filenames ASCII-only so older Windows unzip tools do not
    # garble the localized deployment guide names.
    Copy-Item -LiteralPath $deploymentZh -Destination (Join-Path $officeFolder "DEPLOYMENT.zh-CN.md") -Force
    Copy-Item -LiteralPath $deploymentEn -Destination (Join-Path $officeFolder "DEPLOYMENT.en.md") -Force
    Compress-Archive -Path (Join-Path $officeFolder "*") -DestinationPath $officeZip -CompressionLevel Optimal

    $hashLines = @(
        "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 $pluginRelease).Hash.ToLowerInvariant(), (Split-Path -Leaf $pluginRelease)
        "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 $officeZip).Hash.ToLowerInvariant(), (Split-Path -Leaf $officeZip)
    )
    Set-Content -Encoding UTF8 -Path $checksums -Value $hashLines

    Write-Host "发布完成：$releaseRoot"
}
finally {
    Pop-Location
}
