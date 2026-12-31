<#
.SYNOPSIS
    Fetches the two AI upscaling engines the sidecar ships with, and their licences.

.DESCRIPTION
    Real-CUGAN and Real-ESRGAN go into a folder each, with the models and the Microsoft OpenMP runtime
    they load. The sidecar looks for them there and then proves each model on this machine's GPU, so
    having the files is not a claim that they work.

    Nothing here runs an engine: they need a GPU driver, and a build machine has none.

.NOTES
    The releases are pinned and hash-checked before they are opened. Neither project publishes
    checksums, so these were taken from the archives on their own GitHub release pages.
#>
[CmdletBinding()]
param(
    # The folder holding the sidecar, or vendor/ for a developer build.
    [string] $Destination = (Join-Path $PSScriptRoot '..\vendor')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Engines = @(
    @{
        Name    = 'realcugan'
        Url     = 'https://github.com/nihui/realcugan-ncnn-vulkan/releases/download/20220728/realcugan-ncnn-vulkan-20220728-windows.zip'
        Sha256  = 'C6E08D46C11704B1E3A1ADA9DDD591CB5005F52F132136C8633BA25DEF400E01'
        Program = 'realcugan-ncnn-vulkan.exe'
        Models  = @('models-se', 'models-pro', 'models-nose')
    },
    @{
        Name    = 'realesrgan'
        Url     = 'https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip'
        Sha256  = 'ABC02804E17982A3BE33675E4D471E91EA374E65B70167ABC09E31ACB412802D'
        Program = 'realesrgan-ncnn-vulkan.exe'
        Models  = @('models')
    }
)

$Destination = [System.IO.Path]::GetFullPath($Destination)
$licenceSource = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\docker\licenses'))
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('optimisarr-upscalers-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null

try {
    foreach ($engine in $Engines) {
        $name = $engine.Name
        $zip = Join-Path $work "$name.zip"
        Write-Host "Fetching $($engine.Url) ..."
        $previous = $ProgressPreference
        $ProgressPreference = 'SilentlyContinue'   # the progress bar makes this many times slower
        try { Invoke-WebRequest -Uri $engine.Url -OutFile $zip -TimeoutSec 600 }
        finally { $ProgressPreference = $previous }

        $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
        if ($actual -ne $engine.Sha256) {
            throw "The $name archive does not match the pinned hash.`n  expected $($engine.Sha256)`n  actual   $actual"
        }
        $unpacked = Join-Path $work $name
        Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
        $program = @(Get-ChildItem -LiteralPath $unpacked -Recurse -File -Filter $engine.Program)
        if ($program.Count -ne 1) { throw "The verified $name archive should hold one $($engine.Program)." }
        $release = $program[0].Directory.FullName

        # Named one by one: the Real-ESRGAN archive also carries demo files and Microsoft's debug
        # OpenMP runtime, which may not be redistributed.
        $target = Join-Path $Destination $name
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        foreach ($part in @($engine.Program, 'vcomp140.dll') + $engine.Models) {
            Copy-Item -LiteralPath (Join-Path $release $part) -Destination $target -Recurse
        }

        $licences = Join-Path $Destination "licenses\$name"
        New-Item -ItemType Directory -Force -Path $licences | Out-Null
        Copy-Item -Path (Join-Path $licenceSource "$name\*") -Destination $licences
        if ($name -eq 'realcugan') {
            Copy-Item -LiteralPath (Join-Path $release 'LICENSE') -Destination (Join-Path $licences 'realcugan-ncnn-vulkan-LICENSE')
            # Both engines are built on ncnn and libwebp, whose texts are kept with the other one.
            foreach ($shared in @('ncnn-LICENSE', 'libwebp-COPYING')) {
                Copy-Item -LiteralPath (Join-Path $licenceSource "realesrgan\$shared") -Destination $licences
            }
        }
        Write-Host "  -> $target"
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
