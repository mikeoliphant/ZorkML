# Builds audio.cpp's C library for the system this runs on, with only the models listed below, into
# audiocpp-build/native/<system>-<processor>. ZorkML's projects copy it beside the program.
#
# On Windows: needs Visual Studio with C++, CMake, Ninja, and the Vulkan SDK.
# On Linux: a C++ compiler, CMake, and for the graphics card glslc and Vulkan's headers (on Ubuntu, build-essential cmake
# glslc libvulkan-dev spirv-headers).
# On a Mac: Xcode's command line tools and CMake.
#
# Downloads the source of espeak-ng (GPL 3 or later), which is built in: Kokoro uses it to turn text into phonemes.
#
# The result runs on the CPU, with the code picked that suits the processor, or on a graphics card through Vulkan (Metal on a
# Mac with Apple's processor). It can't be built for another system than this one.

param(
    [string]$Models = "kokoro_tts,pocket_tts",
    [int]$Jobs = [Math]::Max(1, [Environment]::ProcessorCount - 2),

    # leaves out the graphics card, and what's needed to build for it
    [switch]$CpuOnly
)

$ErrorActionPreference = "Stop"

# Windows PowerShell, which only runs on Windows, doesn't have these
$system = if ($IsLinux) { "linux" } elseif ($IsMacOS) { "osx" } else { "win" }
$processor = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLower()

$source = Join-Path $PSScriptRoot "audio.cpp"
$build = Join-Path $PSScriptRoot "audiocpp-build"
$work = Join-Path $build "work"
$native = Join-Path (Join-Path $build "native") "$system-$processor"

if (-not (Test-Path (Join-Path $source "CMakeLists.txt"))) {
    throw "audio.cpp isn't there. Run: git submodule update --init Dependencies/audio.cpp"
}

$arguments = @(
    "-S", $source, "-B", $work,
    "-DCMAKE_BUILD_TYPE=Release",
    "-DAUDIOCPP_BUILD_C_API=ON",
    "-DAUDIOCPP_DEPLOYMENT_BUILD=ON",
    "-DAUDIOCPP_STATIC_ESPEAK=ON",
    "-DAUDIOCPP_MODEL_SET=custom", "-DAUDIOCPP_MODELS=$Models",
    "-DAUDIOCPP_VERSION=0.9.9",
    "-DENGINE_ENABLE_LLAMAFILE=OFF"
)

if ($system -eq "osx") {
    # as in audio.cpp's own releases. All of a Mac's processors have what the CPU code needs, so there's only one version of it.
    $metal = if ($processor -eq "arm64" -and -not $CpuOnly) { "ON" } else { "OFF" }

    $arguments += "-DENGINE_ENABLE_VULKAN=OFF", "-DGGML_METAL=$metal", "-DENGINE_ENABLE_NATIVE_CPU=OFF"
    $arguments += "-DENGINE_ENABLE_OPENMP=OFF", "-DGGML_OPENMP=OFF", "-DCMAKE_OSX_DEPLOYMENT_TARGET=13.3"
    $arguments += "-DCMAKE_INSTALL_RPATH=@loader_path", "-DCMAKE_BUILD_WITH_INSTALL_RPATH=ON"
}
else {
    $vulkan = if ($CpuOnly) { "OFF" } else { "ON" }

    $arguments += "-DENGINE_ENABLE_VULKAN=$vulkan", "-DENGINE_ENABLE_CPU_ALL_VARIANTS=ON"
}

if ($system -eq "win") {
    if (-not $CpuOnly -and -not $env:VULKAN_SDK) {
        throw "The Vulkan SDK isn't installed (VULKAN_SDK isn't set)."
    }

    # The compiler's environment, as a Visual Studio command prompt has it
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    $studio = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath

    if (-not $studio) {
        throw "Visual Studio with C++ isn't installed."
    }

    cmd /c "`"$studio\VC\Auxiliary\Build\vcvars64.bat`" >nul && set" | ForEach-Object {
        if ($_ -match '^([^=]+)=(.*)$') {
            Set-Item -Path "env:$($Matches[1])" -Value $Matches[2]
        }
    }

    # espeak-ng 1.52's headers use __has_include_next, which Visual Studio's compiler doesn't have: "no" is the right answer. It's
    # built as a project of its own, which takes the C flags from here; audio.cpp gets its own below.
    $shim = Join-Path $PSScriptRoot "audiocpp-build\espeak-msvc.h"

    New-Item -ItemType Directory -Force (Split-Path $shim) | Out-Null
    Set-Content $shim "#ifndef __has_include_next`n#define __has_include_next(file) 0`n#endif" -Encoding ascii

    $env:CFLAGS = "/FI`"$shim`""

    $arguments += "-G", "Ninja", "-DCMAKE_C_COMPILER=cl", "-DCMAKE_CXX_COMPILER=cl"
    $arguments += "-DCMAKE_C_FLAGS=/utf-8", "-DCMAKE_CXX_FLAGS=/utf-8 /EHsc"
    $arguments += "-DOpenMP_C_FLAGS=/openmp:experimental", "-DOpenMP_CXX_FLAGS=/openmp:experimental"
}

cmake @arguments

if ($LASTEXITCODE -ne 0) { throw "Configuring failed." }

# The backends are loaded at run time, so the library doesn't bring them along. Their names come from the build itself. (On a
# Mac, they're part of what the library needs, and there are none here.)
$backends = @(cmake --build $work --target help |
    ForEach-Object { if ($_ -match '(?<![\w-])(ggml-(cpu-[a-z0-9]+|vulkan))(: phony)?$') { $Matches[1] } } |
    Sort-Object -Unique)

cmake --build $work --parallel $Jobs --target audiocpp @backends

if ($LASTEXITCODE -ne 0) { throw "Building failed." }

if (Test-Path $native) { Remove-Item $native -Recurse -Force }

New-Item -ItemType Directory -Force $native | Out-Null

& (Join-Path $PSScriptRoot "copy-libraries.ps1") (Join-Path $work "bin") $native
Copy-Item (Join-Path $work "bin/espeak-ng-data.bin") $native

# The C# library looks for this name on a Mac, without the version
if ($system -eq "osx") {
    Move-Item (Join-Path $native "libaudiocpp.0.dylib") (Join-Path $native "libaudiocpp.dylib")
}

Write-Host "Built: $native"
