# ZorkML

ZorkML plays Z-machine text adventures (Zork, Enchanter, Planetfall and other Infocom games, as well as many newer ones), with an LLM at your side and a map that draws itself as you explore.

The LLM runs locally, using [Ollama](https://ollama.com). It answers your questions and helps when the game doesn't understand you, but you are the one playing: it never sends anything to the game itself.

<!-- TODO: screenshot -->

# Features

- Plays Z-machine story files (.z1 to .z8, or a Blorb containing one)
- Ask questions in plain English: "what am I carrying?", "what was the name of that wizard guy?"
- When the game doesn't understand a command, the LLM suggests one that it would
- Automatic mapping
- Can also be used as a plain interpreter, with no LLM
- Runs in a window of its own, with light or dark colors, or in a console (without the map)
- Play by voice, at the PC or from the couch with an Android phone (experimental)

# How the LLM is used

Commands go to the game first, and you see the game's own text. If the game doesn't act on what you typed, the LLM may suggest a command:

```
Try "open mailbox"? (y for yes)
```

It is only sent to the game if you say yes.

Questions are answered by the LLM. End them with a question mark, so that they never go to the game as a command.

The LLM is told which room you are in and what you are carrying, straight from the game, without using up a turn. It is also told not to solve puzzles for you.

It is a small local model, so it does get things wrong. It is good with the current room, your inventory, and what the game has told you so far. It is not good with directions - use the map for that.

Start a line with "!" to send it straight to the game, bypassing the LLM.

# Shortcuts

The usual text adventure commands go straight to the game, never to the LLM. The shortcuts work even in early games that don't know them.

- `n`, `s`, `e`, `w`, `ne`, `nw`, `se`, `sw`, `u`, `d`, `in`, `out`: move
- `x` or `ex`: examine something ("x lamp")
- `l`: look around
- `i`: list what you are carrying
- `z`: wait a turn
- `g`: repeat the last command
- `o`: "oops" - replace the word that the game didn't know in the last command ("o lantern")
- `q`: quit

The same goes for commands about the game itself: `save`, `restore`, `restart`, `undo`, `score`, `version`, `verbose`, `brief`, `superbrief`, and so on. Not every game has all of them. Infocom's early games have no `undo`, for example.

# The map

The map shows the rooms you have been in and the ways you have taken between them. Dotted lines are ways that aren't compass directions, such as up, down, or "enter shack".

- Drag the background to look around, and double-click it to go back to the current room
- Drag a room to move it. This pins it, and automatic layout will leave it where you put it
- Double-click a pinned room (or click its pin) to un-pin it

The map tries not to give away more than the game does. Places that look the same, as in a maze, share one box, drawn as a stack.

When you SAVE your game, the map is saved with it, along with the rooms you have pinned. RESTORE brings it back as it was when you saved. The same goes for what the LLM remembers, so you can still ask "what is my mission?" when you pick a game up again. After a RESTORE, the LLM offers to sum up the story so far, in case it has been a while.

In a long game, the LLM only remembers the older parts as a summary, so it may have forgotten some details.

# Getting games

No games are included. You need a story file, such as one from a copy of an Infocom game that you own. There are also many freely available games at the [Interactive Fiction Archive](https://www.ifarchive.org) and the [Interactive Fiction Database](https://ifdb.org).

Put your games in a "ZorkML" folder in your Documents folder. To keep them somewhere else, change the folder in the app's settings.

# Setting up the LLM

Install [Ollama](https://ollama.com/download), and download the default model:

```bash
ollama pull qwen3.5:9b
```

ZorkML starts Ollama if it isn't already running.

The default model uses about 6.6GB of video memory. On my Radeon RX 6700, most answers take a few seconds. You can use a different Ollama model with `--model`, but qwen3.5:9b is the one I play with.

# Running

There are no packaged downloads yet, so you need to [build from source](#building-from-source). Then, from the ZorkML folder:

```bash
dotnet run -c Release --project ZorkML.UILayout
```

Choose a game from the list at the top. The button next to it opens one from another folder.

You can also start a game directly, by adding its name after `--`. The start of the name is enough (`-- enchanter`), and the path of a story file works too.

Options, which also go after `--`:

- `--direct`: play without the LLM (Ollama isn't needed)
- `--model <name>`: the Ollama model to use
- `--games <folder>`: use another games folder this time
- `--cheat`: start with the whole map filled in. This is one big spoiler, and is meant for testing the map. It only works with Infocom's version 3 games

For the console version, use `--project ZorkMLConsole` instead. It has the same options, except for `--cheat`, and needs the name of a game. Without one, it lists the games you have.

The game's own SAVE and RESTORE commands use a single file next to the story file, with a .qzl extension, so each save replaces the last one. The map and what the LLM remembers are saved next to it, with .map.json and .history.json extensions.

When playing with the LLM, a transcript of each session is written to a "logs" folder next to the application.

# Playing by voice

This is experimental. You talk, and it reads the game's text to you. It is made for a quiet room. There is no wake word, so it listens to everything while listening is on.

It needs some models, which you download yourself. For listening:

- [ggml-small.en.bin](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-small.en.bin) for Whisper, which works out what you said. Put it in a "whisper" folder in `%LOCALAPPDATA%` (on Linux, `~/.local/share`), or, for the server, say where it is with `--whisper`
- [vosk-model-small-en-us-0.15](https://alphacephei.com/vosk/models) for Vosk, which listens for "stop". Unzip it in `%LOCALAPPDATA%\vosk` (on Linux, `~/.cache/vosk`). It is optional: without it, there is still a key or a button for that

For reading, one of these, or both to choose between:

- [Pocket TTS](https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/sherpa-onnx-pocket-tts-int8-2026-01-26.tar.bz2), as packed for sherpa-onnx. Unpack it, and put its files in `%LOCALAPPDATA%\pocket-tts` (on Linux, `~/.local/share/pocket-tts`), or, for the server, say where they are with `--voice`
- One or more recordings of voices to read with, 10 seconds long, such as [these audiobook readers](https://huggingface.co/kyutai/tts-voices/tree/main/voice-zero). Put them in a `narrators` folder in that one, named as you want to see them in the app (`Stuart Bell.wav`)
- [Kokoro](https://huggingface.co/audio-cpp/audio.cpp-gguf/tree/main/Kokoro-82M-GGUF): `kokoro-82m-bf16.gguf`, in the format of audio.cpp. Put it in `%LOCALAPPDATA%\kokoro`, or, for the server, say where its folder is with `--kokoro`. It has narrators of its own. It needs audio.cpp, which you [build first](#kokoro)

The voice has some options, which you can change during a game:

- Voice: Pocket TTS or Kokoro
- Voice runs on: the CPU or the graphics card, for Kokoro. Pocket TTS always runs on the CPU
- Narrator: who to sound like. With Pocket TTS, these are your recordings, and some work better than others
- Warm up: with Pocket TTS, the first word of a sentence often comes out garbled. This has the voice say something before it, which you don't hear. It takes a little longer to start
- Join sentences: read several sentences in one go, so there are fewer first words

What you can say, besides what you would type (pause after each command):

- "stop" interrupts the reading
- "repeat" reads the last thing again
- Questions work too, such as "what directions can I go?"

What is heard is written down in the "logs" folder beside the program, including what isn't meant for the game. The sound isn't saved.

## At the PC

The speaker button at the top of the window turns reading on, and the microphone button turns listening on. You can use one without the other, and go on typing. Esc, or entering a command, stops the reading.

It uses your system's default sound output and microphone. To change that, press "Audio Settings..." in the settings. With speakers instead of headphones, saying "stop" may not work well, as the microphone hears the voice too.

## With a phone

The game runs on your PC, and an Android phone or tablet is its microphone, speaker and screen. Pocket TTS and Kokoro are optional here: without them, the phone reads with its own.

Start the server, and allow it through the firewall when asked:

```bash
dotnet run -c Release --project ZorkML.Server -- <game>
```

The game is the name of one in your games folder, or the path of a story file.

The app needs .NET's Android workload to build (`dotnet workload install android`). With the phone connected by USB, and USB debugging turned on:

```bash
dotnet build ZorkML.Android -c Release -t:Install
```

In the app, press "PC..." and enter the address that the server shows. The options for the voice are under "Voice...", where you can also choose between the PC's voice and the phone's own.

Your voice only goes to your own PC, over your local network. The connection has no password or encryption, so only use it on a network you trust.

# Platforms

I develop and play on Windows. The code is cross-platform .NET, and should work on Linux and macOS, but I haven't tested it there.

# Building From Source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

Make sure you clone this github repo recursively:

```bash
git clone --recurse-submodules https://github.com/mikeoliphant/ZorkML
cd ZorkML
```

Then build using Visual Studio, or:

```bash
dotnet build ZorkML.slnx -c Release
```

The solution includes the Android app, which needs .NET's Android workload (`dotnet workload install android`). Without it, build the project you want instead, such as `ZorkML.UILayout`.

## Kokoro

The Kokoro voice needs [audio.cpp](https://github.com/0xShug0/audio.cpp). Without it, everything else works. To build it on Windows, you need Visual Studio with C++, CMake, Ninja and the [Vulkan SDK](https://vulkan.lunarg.com/). Do this before building ZorkML:

```powershell
powershell -ExecutionPolicy Bypass -File Dependencies\build-audiocpp.ps1
```

# Built with

- [ZLR](https://github.com/taradinoc/zlr) - the Z-machine interpreter
- [UILayout](https://github.com/mikeoliphant/UILayout) - the user interface
- [OllamaSharp](https://github.com/awaescher/OllamaSharp) - talking to Ollama
- [Whisper.net](https://github.com/sandrohanea/whisper.net), [Vosk](https://alphacephei.com/vosk/) and [SpeechRecognition](https://github.com/mikeoliphant/SpeechRecognition) - speech recognition
- [Pocket TTS](https://github.com/kyutai-labs/pocket-tts) by Kyutai (its model is licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) and [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) - the voice that reads
- [Kokoro](https://huggingface.co/hexgrad/Kokoro-82M) by hexgrad and [audio.cpp](https://github.com/0xShug0/audio.cpp), with [espeak-ng](https://github.com/espeak-ng/espeak-ng) - the other voice
- [AudioCpp-Bindings](https://github.com/christopherthompson81/AudioCpp-Bindings) by christopherthompson81 - using audio.cpp from C# (its `AudioCpp` project is copied to `Dependencies/AudioCpp`, with its license)
- [AudioDecode](https://github.com/mikeoliphant/AudioDecode) - reading the narrator's recording
- [AudioIOSharp](https://github.com/mikeoliphant/AudioIOSharp) and [AudioDsp](https://github.com/mikeoliphant/AudioDsp) - sound in the window
- [Inter](https://github.com/rsms/inter) and [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) - the fonts

# License

ZorkML is licensed under the GNU General Public License, version 3 only (GPL-3.0-only). See [LICENSE](LICENSE). Dependencies keep their own licenses.
