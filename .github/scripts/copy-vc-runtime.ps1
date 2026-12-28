# Copies the parts of the Visual C++ runtime that ZorkML's native libraries need, from Visual Studio's folder of what may be
# passed on, to each folder in $Package with such libraries: Windows looks beside a library for what it needs.

param([Parameter(Mandatory)] [string]$Package)

$ErrorActionPreference = "Stop"

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$studio = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath

if (-not $studio) { throw "Visual Studio with C++ isn't installed." }

# the newest, as a library may not run with an older one than it was built with
$redist = Get-ChildItem (Join-Path $studio "VC\Redist\MSVC") -Directory |
    Where-Object { $_.Name -match '^\d+(\.\d+)+$' -and (Test-Path (Join-Path $_.FullName "x64")) } |
    Sort-Object { [version]$_.Name } | Select-Object -Last 1

if (-not $redist) { throw "Visual Studio has no runtime to pass on." }

foreach ($name in "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll") {
    $file = Get-ChildItem (Join-Path $redist.FullName "x64\Microsoft.VC*") -Recurse -Filter $name | Select-Object -First 1

    if (-not $file) { throw "$name isn't in $($redist.FullName)." }

    foreach ($folder in ".", "llama", "audiocpp", "runtimes\win-x64") {
        Copy-Item $file.FullName (Join-Path $Package $folder)
    }

    Write-Host "$name $($file.VersionInfo.FileVersion)"
}
