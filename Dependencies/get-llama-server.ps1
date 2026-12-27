# Downloads llama.cpp's server, which runs the LLM, into llama-server/<system>-<processor>: the official build, which runs on
# the CPU, or on a graphics card through Vulkan (Metal on a Mac). ZorkML's projects copy it beside the program.
#
# It's the one for the system this runs on, unless another one is asked for, such as "-Platform linux-x64", to make a package
# for that. The projects take that one with -p:NativePlatform=linux-x64.
#
# llama.cpp is by Georgi Gerganov and its contributors, under the MIT license: https://github.com/ggml-org/llama.cpp

param([string]$Platform)

$ErrorActionPreference = "Stop"

# a fixed version, which the checksums are of
$version = "b13735"

$builds = @{
    "win-x64"     = @("win-vulkan-x64.zip", "846bee5b71f06f9b371939bba1d1abcda13944891eb5d7abe24ca66ba386514e")
    "win-arm64"   = @("win-vulkan-arm64.zip", "d1bcd57587aee779f5307e2bf416f0ddea81d765d3773f4d33ec421268ae63d7")
    "linux-x64"   = @("ubuntu-vulkan-x64.tar.gz", "348fb8c0149be6f08a0e48d27cea763629a4440f384faddc5a9a401aba7e3a7b")
    "linux-arm64" = @("ubuntu-vulkan-arm64.tar.gz", "bafedd1c9b601eeb13e6a980c9c416034451dcdc9beb8ee3a5ea02cd929c529f")
    "osx-arm64"   = @("macos-arm64.tar.gz", "2a8e235b089ba4153fda75624be15b431543e180b1824c9f8c4ea7cc7567d578")
}

# Windows PowerShell, which only runs on Windows, doesn't have these
$system = if ($IsLinux) { "linux" } elseif ($IsMacOS) { "osx" } else { "win" }
$processor = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLower()

if (-not $Platform) { $Platform = "$system-$processor" }

$build = $builds[$Platform]

if (-not $build) {
    throw "llama.cpp has no build for $Platform. There are: $(($builds.Keys | Sort-Object) -join ', ')"
}

$name = "llama-$version-bin-$($build[0])"
$target = Join-Path (Join-Path $PSScriptRoot "llama-server") $Platform
$work = Join-Path $PSScriptRoot "llama-server-download"
$archive = Join-Path $work $name

if (Test-Path $work) { Remove-Item $work -Recurse -Force }

New-Item -ItemType Directory -Force $work, (Join-Path $work "files") | Out-Null

try {
    # showing the progress makes it many times slower in Windows PowerShell
    $ProgressPreference = "SilentlyContinue"

    Invoke-WebRequest "https://github.com/ggml-org/llama.cpp/releases/download/$version/$name" -OutFile $archive -UseBasicParsing

    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $build[1]) {
        throw "$name didn't arrive as it should."
    }

    if ($name.EndsWith(".zip")) {
        Expand-Archive $archive (Join-Path $work "files")
    }
    else {
        # Windows' own, as Git's, which may be found first, takes "C:" for the name of a computer
        $tar = if ($system -eq "win") { Join-Path $env:SystemRoot "System32/tar.exe" } else { "tar" }

        & $tar -xzf $archive -C (Join-Path $work "files")

        if ($LASTEXITCODE -ne 0) { throw "Unpacking $name failed." }
    }

    $server = Get-ChildItem (Join-Path $work "files") -Recurse | Where-Object { $_.Name -match '^llama-server(\.exe)?$' }

    if (-not $server) { throw "There's no server in $name." }

    # what only the other programs need
    Get-ChildItem $server.DirectoryName |
        Where-Object { $_.Name -match '-impl\.' -and $_.Name -notmatch 'llama-server-impl' } |
        Remove-Item

    # only now that everything is there, so that an earlier download stays if something goes wrong
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }

    New-Item -ItemType Directory -Force $target | Out-Null

    Copy-Item $server.FullName $target
    Copy-Item (Join-Path $PSScriptRoot "LICENSE-llama.cpp") $target
    Get-ChildItem $server.DirectoryName | Where-Object { $_.Name -like "LICENSE-*" } | Copy-Item -Destination $target

    & (Join-Path $PSScriptRoot "copy-libraries.ps1") $server.DirectoryName $target
}
finally {
    Remove-Item $work -Recurse -Force
}

Write-Host "llama.cpp's server $version is in $target"
