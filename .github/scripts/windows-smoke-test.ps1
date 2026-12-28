# Checks the Windows package in $Package: that its native libraries load, and that llama.cpp's server runs. The window isn't
# started: a runner has no OpenGL that's new enough.

param([Parameter(Mandatory)] [string]$Package)

$ErrorActionPreference = "Stop"

Add-Type -Namespace ZorkML -Name Native -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern System.IntPtr LoadLibraryEx(string path, System.IntPtr file, uint flags);
"@

$root = (Resolve-Path $Package).Path

# as .NET does it: what a library needs is looked for beside it
$besideIt = 8

$libraries = "audiocpp\audiocpp.dll", "runtimes\win-x64\ggml-base-whisper.dll", "runtimes\win-x64\ggml-cpu-whisper.dll",
    "runtimes\win-x64\ggml-whisper.dll", "runtimes\win-x64\whisper.dll", "audiodecode-capi.dll", "audiodsp-capi.dll", "nfd.dll"

foreach ($library in $libraries) {
    $handle = [ZorkML.Native]::LoadLibraryEx((Join-Path $root $library), [IntPtr]::Zero, $besideIt)

    if ($handle -eq [IntPtr]::Zero) {
        throw "$library can't be loaded: error $([System.Runtime.InteropServices.Marshal]::GetLastWin32Error())"
    }

    Write-Host "Loads: $library"
}

# It writes to the error output, which Windows PowerShell would take for a failure
$start = New-Object System.Diagnostics.ProcessStartInfo (Join-Path $root "llama\llama-server.exe"), "--version"
$start.UseShellExecute = $false

$server = [System.Diagnostics.Process]::Start($start)
$server.WaitForExit()

if ($server.ExitCode -ne 0) { throw "llama-server doesn't run (exit $($server.ExitCode))" }

Write-Host "llama-server runs"
