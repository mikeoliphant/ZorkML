# Builds audio.cpp's C library for Windows x64, with only the models listed below, into audiocpp-build\native.
#
# Needs Visual Studio with C++, CMake, Ninja, and the Vulkan SDK. Downloads the source of espeak-ng (GPL 3 or later), which
# is built in: Kokoro uses it to turn text into phonemes.
#
# The result runs on the CPU, with the code picked that suits the processor, or on a graphics card through Vulkan.

param(
    [string]$Models = "kokoro_tts,pocket_tts",
    [int]$Jobs = [Math]::Max(1, [Environment]::ProcessorCount - 2)
)

$ErrorActionPreference = "Stop"

$source = Join-Path $PSScriptRoot "audio.cpp"
$work = Join-Path $PSScriptRoot "audiocpp-build\work"
$native = Join-Path $PSScriptRoot "audiocpp-build\native"

if (-not (Test-Path (Join-Path $source "CMakeLists.txt"))) {
    throw "audio.cpp isn't there. Run: git submodule update --init Dependencies/audio.cpp"
}

if (-not $env:VULKAN_SDK) {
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

cmake -S $source -B $work -G Ninja `
    -DCMAKE_BUILD_TYPE=Release `
    -DCMAKE_C_COMPILER=cl -DCMAKE_CXX_COMPILER=cl `
    "-DCMAKE_C_FLAGS=/utf-8" "-DCMAKE_CXX_FLAGS=/utf-8 /EHsc" `
    "-DOpenMP_C_FLAGS=/openmp:experimental" "-DOpenMP_CXX_FLAGS=/openmp:experimental" `
    -DAUDIOCPP_BUILD_C_API=ON `
    -DAUDIOCPP_DEPLOYMENT_BUILD=ON `
    -DAUDIOCPP_STATIC_ESPEAK=ON `
    -DAUDIOCPP_MODEL_SET=custom "-DAUDIOCPP_MODELS=$Models" `
    "-DAUDIOCPP_VERSION=0.9.9" `
    -DENGINE_ENABLE_VULKAN=ON `
    -DENGINE_ENABLE_CPU_ALL_VARIANTS=ON `
    -DENGINE_ENABLE_LLAMAFILE=OFF

if ($LASTEXITCODE -ne 0) { throw "Configuring failed." }

# The backends are loaded at run time, so the library doesn't bring them along. Their names come from the build itself.
$backends = & ninja -C $work -t targets all |
    ForEach-Object { if ($_ -match '^(ggml-(cpu-\w+|vulkan)): phony') { $Matches[1] } } |
    Sort-Object -Unique

cmake --build $work --parallel $Jobs --target audiocpp $backends

if ($LASTEXITCODE -ne 0) { throw "Building failed." }

New-Item -ItemType Directory -Force $native | Out-Null
Copy-Item (Join-Path $work "bin\*.dll") $native -Force
Copy-Item (Join-Path $work "bin\espeak-ng-data.bin") $native -Force

Write-Host "Built: $native"
