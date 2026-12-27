# Copies the libraries in a folder to another one. On Linux and Macs, one with its whole version in its name
# (libggml.so.1.3.0) gets the name that programs look for it with (libggml.so.1): that's a link otherwise, which not every
# system can make, and which a package doesn't always keep.

param(
    [Parameter(Mandatory)] [string]$Source,
    [Parameter(Mandatory)] [string]$Target
)

$ErrorActionPreference = "Stop"

# the real files, not the links
$libraries = Get-ChildItem $Source |
    Where-Object { -not $_.PSIsContainer -and -not $_.LinkType -and $_.Name -match '\.(dll|dylib|metal)$|\.so(\.[\d.]+)?$' }

foreach ($library in $libraries) {
    $name = $library.Name -replace '(\.so\.\d+)[\d.]*$', '$1' -replace '(\.\d+)[\d.]*(\.dylib)$', '$1$2'

    Copy-Item $library.FullName (Join-Path $Target $name)
}
