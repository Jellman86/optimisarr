[CmdletBinding()]
param(
    [string] $Version = '',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts'),
    [string] $Python = 'python',
    [switch] $BuildUpgradeTest
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version Latest
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must be X.Y.Z' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$work = Join-Path ([IO.Path]::GetTempPath()) ('optimisarr-msi-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $work 'payload'
New-Item -ItemType Directory -Force -Path $payload, $output | Out-Null
$runtimeUrl = 'https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x64.zip'
$runtimeHash = '49d59abed15d08c1369a9b8b4441dc472ef95a915d38c0c1090d0b2d6b5fa9e430cf4e6a410629afeab54dac4b3b0d102ebcdc07ae3930f5954dcf8fe0c30858'
$wixVersion = '4.0.6'
function Assert-Exit([string] $Operation) {
    if ($LASTEXITCODE -ne 0) { throw "$Operation failed with exit code $LASTEXITCODE" }
}
try {
    dotnet publish (Join-Path $repo 'sidecars\windows\src\Optimisarr.Sidecar.Service\Optimisarr.Sidecar.Service.csproj') -c Release -warnaserror -r win-x64 --self-contained false -p:UseAppHost=false "-p:Version=$Version" -o $payload
    Assert-Exit 'Service publish'
    dotnet publish (Join-Path $repo 'sidecars\windows\src\Optimisarr.Sidecar.Tray\Optimisarr.Sidecar.Tray.csproj') -c Release -warnaserror -r win-x64 --self-contained false -p:AppHostRelativeDotNet=runtime "-p:Version=$Version" -o $payload
    Assert-Exit 'Tray publish' 
    # Fetch afresh into the owned staging directory: a pre-existing developer vendor directory
    # is not evidence that a redistributable binary matches the pinned archive.
    & (Join-Path $PSScriptRoot '..\scripts\fetch-ffmpeg.ps1') -Destination $payload -Force
    Assert-Exit 'Media tool staging'
    & (Join-Path $PSScriptRoot '..\scripts\fetch-upscalers.ps1') -Destination $payload
    $audioBuild = Join-Path $work 'audio-quality-build'
    $audioInstall = Join-Path $work 'audio-quality-install'
    cmake -S (Join-Path $repo 'tools\audio-quality-native') -B $audioBuild -A x64
    Assert-Exit 'Native audio configuration'
    cmake --build $audioBuild --config Release --parallel 2
    Assert-Exit 'Native audio build'
    ctest --test-dir $audioBuild -C Release --output-on-failure
    Assert-Exit 'Native audio qualification'
    cmake --install $audioBuild --config Release --prefix $audioInstall
    Assert-Exit 'Native audio install'
    Copy-Item (Join-Path $audioInstall 'bin\optimisarr-audio-quality.exe') $payload
    $audioLicences = Join-Path $payload 'licenses\audio-quality'
    New-Item -ItemType Directory -Force $audioLicences | Out-Null
    Copy-Item (Join-Path $audioInstall 'share\optimisarr-audio-quality\*') $audioLicences
    $imageBuild = Join-Path $work 'image-quality-build'
    $imageInstall = Join-Path $work 'image-quality-install'
    cmake -S (Join-Path $repo 'tools\image-quality-native') -B $imageBuild -A x64
    Assert-Exit 'Native image configuration'
    cmake --build $imageBuild --config Release --target optimisarr-image-quality --parallel 2
    Assert-Exit 'Native image build'
    ctest --test-dir $imageBuild -C Release -R '^native_image_quality$' --output-on-failure
    Assert-Exit 'Native image qualification'
    cmake --install $imageBuild --config Release --component ImageQuality --prefix $imageInstall
    Assert-Exit 'Native image install'
    Copy-Item (Join-Path $imageInstall 'bin\optimisarr-image-quality.exe') $payload
    $imageLicences = Join-Path $payload 'licenses\image-quality'
    New-Item -ItemType Directory -Force $imageLicences | Out-Null
    Copy-Item (Join-Path $imageInstall 'share\optimisarr-image-quality\*') $imageLicences -Recurse
    # Image jobs must preserve EXIF/ICC metadata, and Windows has no system Perl. The official
    # self-contained build matches the ExifTool revision pinned for the Mac and server packages.
    $exifZip = Join-Path $work 'exiftool.zip'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest 'https://downloads.sourceforge.net/project/exiftool/exiftool-13.69_64.zip' -OutFile $exifZip -TimeoutSec 600 -UserAgent 'Wget'
    if ((Get-FileHash $exifZip -Algorithm SHA256).Hash -ne '76A88A7BC13B0235B2D01F633CFB7964536EA9FE0DBAFC2382A382B7D52D1C04') { throw 'ExifTool checksum mismatch' }
    Expand-Archive $exifZip (Join-Path $work 'exiftool')
    $exifRoot = Join-Path $work 'exiftool\exiftool-13.69_64'
    # Renaming drops the "(-k)" suffix, which would otherwise wait for a keypress on exit.
    Copy-Item -LiteralPath (Join-Path $exifRoot 'exiftool(-k).exe') (Join-Path $payload 'exiftool.exe')
    Copy-Item (Join-Path $exifRoot 'exiftool_files') $payload -Recurse
    & (Join-Path $payload 'exiftool.exe') -ver
    Assert-Exit 'ExifTool validation'
    $zip = Join-Path $work 'runtime.zip'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest $runtimeUrl -OutFile $zip -TimeoutSec 600
    if ((Get-FileHash $zip -Algorithm SHA512).Hash -ne $runtimeHash) { throw 'Runtime checksum mismatch' }
    Expand-Archive $zip (Join-Path $payload 'runtime')
    $desktopZip = Join-Path $work 'desktop-runtime.zip'
    Invoke-WebRequest 'https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.zip' -OutFile $desktopZip -TimeoutSec 600
    if ((Get-FileHash $desktopZip -Algorithm SHA512).Hash -ne '081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76') { throw 'Desktop runtime checksum mismatch' }
    Expand-Archive $desktopZip (Join-Path $payload 'runtime') -Force
    & (Join-Path $payload 'runtime\dotnet.exe') --list-runtimes
    Assert-Exit 'Private runtime validation'
    Copy-Item (Join-Path $PSScriptRoot 'Getting started.html') $payload
    Copy-Item (Join-Path $PSScriptRoot 'Update-Sidecar.ps1'),(Join-Path $PSScriptRoot 'InstallationHealth.psm1') $payload
    Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $payload 'LICENSE.txt')
    @"
Optimisarr Sidecar ${Version}: GPL-3.0. Source: https://github.com/Jellman86/optimisarr
Zimtohrli and Highway: Apache-2.0. Licences are in licenses/audio-quality.
Pinned source and wrapper build: https://github.com/Jellman86/optimisarr/tree/main/tools/audio-quality-native
libjxl, WebP and their pinned dependencies: licences are in licenses/image-quality.
Pinned source and wrapper build: https://github.com/Jellman86/optimisarr/tree/main/tools/image-quality-native
FFmpeg: GPL build pinned in BUILD-INFO.txt. Copyright the FFmpeg contributors.
ExifTool 13.69: Phil Harvey, Perl Artistic Licence or GPL. The official Windows build
bundles a Perl runtime; its licence is in exiftool_files/LICENSE. https://exiftool.org
Real-CUGAN (realcugan-ncnn-vulkan 20220728): nihui, MIT. Models: bilibili, MIT.
Real-ESRGAN (realesrgan-ncnn-vulkan 20220424): nihui and Xintao Wang, MIT. Models: BSD-3-Clause.
Both use ncnn (BSD-3-Clause) and libwebp (BSD-3-Clause). Licences are in licenses/realcugan
and licenses/realesrgan. https://github.com/nihui/realcugan-ncnn-vulkan
https://github.com/xinntao/Real-ESRGAN
vcomp140.dll beside each engine: Microsoft Visual C++ OpenMP runtime, unchanged, as
supplied in each engine's own release.
FFmpeg build scripts and corresponding upstream build-source release:
https://github.com/BtbN/FFmpeg-Builds/releases/tag/autobuild-2026-09-30-13-08
https://github.com/BtbN/FFmpeg-Builds
https://ffmpeg.org/legal.html
.NET runtime 10.0.16: Microsoft and contributors. MIT and third-party licences
are included inside runtime/LICENSE.txt and runtime/ThirdPartyNotices.txt.
Runtime source: https://github.com/dotnet/runtime/tree/v10.0.16
This Windows preview MSI is unsigned. Upstream licences are in media-notices.
The matching release supplies checksums and exact corresponding media sources:
https://github.com/Jellman86/optimisarr/releases/tag/v${Version}
"@ | Set-Content (Join-Path $payload 'THIRD-PARTY-NOTICES.txt')
    $license = Get-Content (Join-Path $repo 'LICENSE') -Raw
    $rtf = '{\rtf1\ansi\deff0 {\fonttbl {\f0 Segoe UI;}}\f0\fs18 ' + $license.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}').Replace("`n", '\par ') + '}'
    $licensePath = Join-Path $work 'license.rtf'
    $rtf | Set-Content $licensePath -Encoding ascii
    $generated = Join-Path $work 'Payload.wxs'
    & $Python (Join-Path $PSScriptRoot 'generate_payload.py') $payload $generated
    Assert-Exit 'Payload generation'
    $tool = Join-Path $work 'tools'
    dotnet tool install wix --version $wixVersion --tool-path $tool --allow-roll-forward
    Assert-Exit 'WiX setup'
    $wix = Join-Path $tool 'wix.exe'
    & $wix extension add "WixToolset.UI.wixext/$wixVersion"
    Assert-Exit 'WiX UI setup'
    $msi = Join-Path $output "OptimisarrSidecar-$Version-win-x64.msi"
    & $wix build (Join-Path $PSScriptRoot 'Package.wxs') $generated -arch x64 -ext WixToolset.UI.wixext -d "Version=$Version" -d "Payload=$payload" -d "LicenseRtf=$licensePath" -o $msi
    Assert-Exit 'MSI build and validation'
    (Get-FileHash $msi -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($msi) | Set-Content "$msi.sha256"
    Write-Host "Built $msi"
    $updateZip=Join-Path $output "OptimisarrSidecar-$Version-update.zip"
    Compress-Archive -Path (Join-Path $PSScriptRoot 'Update-Sidecar.ps1'),(Join-Path $PSScriptRoot 'InstallationHealth.psm1') -DestinationPath $updateZip -Force
    (Get-FileHash $updateZip -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($updateZip) | Set-Content "$updateZip.sha256"
    if ($BuildUpgradeTest) {
        # A separate ProductCode exercises major upgrade rather than repair. Keep this
        # fixture outside the distributable artifact glob and never publish it.
        $upgradeDirectory = Join-Path $output 'upgrade-test'
        New-Item -ItemType Directory -Force $upgradeDirectory | Out-Null
        $upgradeMsi = Join-Path $upgradeDirectory 'OptimisarrSidecar-upgrade-test.msi'
        & $wix build (Join-Path $PSScriptRoot 'Package.wxs') $generated -arch x64 -ext WixToolset.UI.wixext -d "Version=$Version" -d "Payload=$payload" -d "LicenseRtf=$licensePath" -o $upgradeMsi
        Assert-Exit 'Upgrade fixture build and validation'
    }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
