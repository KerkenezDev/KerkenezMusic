param(
    [string]$Tag = "v1.0.0",
    [string]$Token
)

$ErrorActionPreference = "Stop"

$version = $Tag.TrimStart('v')
$manifestDir = "manifests/k/KerkenezDev/Music/$version"
New-Item -ItemType Directory -Path $manifestDir -Force | Out-Null

$downloadUrl = "https://github.com/KerkenezDev/KerkenezMusic/releases/download/$Tag/KerkenezMusic.zip"
Write-Host "Resolving release asset from: $downloadUrl"
$zipFile = "$env:TEMP\KerkenezMusic-$version.zip"

if (Test-Path "publish/KerkenezMusic.zip") {
    Copy-Item "publish/KerkenezMusic.zip" $zipFile -Force
} elseif (Test-Path "$env:GITHUB_WORKSPACE/publish/KerkenezMusic.zip") {
    Copy-Item "$env:GITHUB_WORKSPACE/publish/KerkenezMusic.zip" $zipFile -Force
} else {
    Write-Host "Downloading release asset from $downloadUrl..."
    Invoke-WebRequest -Uri $downloadUrl -OutFile $zipFile
}

$sha256 = (Get-FileHash -Path $zipFile -Algorithm SHA256).Hash
Write-Host "Calculated SHA256: $sha256"

$versionYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json
PackageIdentifier: KerkenezDev.Music
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.6.0
"@

$installerYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json
PackageIdentifier: KerkenezDev.Music
PackageVersion: $version
InstallerType: zip
NestedInstallerType: portable
NestedInstallerFiles:
  - RelativeFilePath: KerkenezMusic.exe
    PortableCommandAlias: KerkenezMusic
Commands:
  - KerkenezMusic
ReleaseDate: $(Get-Date -Format "yyyy-MM-dd")
Dependencies:
  PackageDependencies:
    - PackageIdentifier: Microsoft.DotNet.DesktopRuntime.10
Installers:
  - Architecture: x64
    InstallerUrl: $downloadUrl
    InstallerSha256: $sha256
ManifestType: installer
ManifestVersion: 1.6.0
"@

$localeYaml = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json
PackageIdentifier: KerkenezDev.Music
PackageVersion: $version
PackageLocale: en-US
Publisher: KerkenezDev
PublisherUrl: https://github.com/KerkenezDev
PublisherSupportUrl: https://github.com/KerkenezDev/KerkenezMusic/issues
PackageName: Kerkenez Music
PackageUrl: https://github.com/KerkenezDev/KerkenezMusic
License: MIT
LicenseUrl: https://github.com/KerkenezDev/KerkenezMusic/blob/main/LICENSE
Copyright: Copyright (c) 2026 KerkenezDev
ShortDescription: Lightweight local-only Windows desktop music player with libmpv WASAPI playback, CSV playlists, and zero-UI tray daemon.
Description: |-
  Kerkenez Music is a native local-only Windows desktop audio player in the Kerkenez Suite featuring libmpv over WASAPI, human-readable CSV playlists, dynamic frosted dark cover-art theming, and a zero-UI headless tray daemon with SMTC.
Moniker: kerkenezmusic
Tags:
  - music
  - audio-player
  - libmpv
  - wasapi
  - tray
  - kerkenez
  - csv-playlists
ReleaseNotesUrl: https://github.com/KerkenezDev/KerkenezMusic/releases/tag/$Tag
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@

Set-Content -Path "$manifestDir/KerkenezDev.Music.yaml" -Value $versionYaml -Encoding utf8
Set-Content -Path "$manifestDir/KerkenezDev.Music.installer.yaml" -Value $installerYaml -Encoding utf8
Set-Content -Path "$manifestDir/KerkenezDev.Music.locale.en-US.yaml" -Value $localeYaml -Encoding utf8

Write-Host "Validating manifests with winget..."
winget validate --manifest $manifestDir

if ($Token) {
    Write-Host "Submitting manifests to microsoft/winget-pkgs under KerkenezDev.Music..."
    wingetcreate submit $manifestDir --token $Token
} else {
    Write-Host "No GitHub Token provided; manifests validated and ready for submission."
}
