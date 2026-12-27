# AudioCpp

C# bindings for [audio.cpp](https://github.com/0xShug0/audio.cpp)'s C API.

This is a copy of the `src/AudioCpp` project of
[AudioCpp-Bindings](https://github.com/christopherthompson81/AudioCpp-Bindings) by christopherthompson81, at commit
`1520ec8853561cdc4f5da1740fd204457b7b245d`. It's licensed under the Apache License 2.0: see `LICENSE`, and `NOTICE`, which
is about the whole of that repository. The rest of it (an app, a server, audio input and output) isn't here.

Changes from the original:

- `Native/NativeLibraryResolver.cs` also looks for the native library in a folder `audiocpp` beside the program

The native library is built from `Dependencies/audio.cpp` with `Dependencies/build-audiocpp.ps1`.
