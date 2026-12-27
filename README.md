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
- Runs in a window of its own, or in a console (without the map)
- Play by voice from the couch, with an Android phone (experimental)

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
dotnet run -c Release --project ZorkML.UILayout -- <story file>
```

Options:

- `--direct`: play without the LLM (Ollama isn't needed)
- `--model <name>`: the Ollama model to use
- `--cheat`: start with the whole map filled in. This is one big spoiler, and is meant for testing the map. It only works with Infocom's version 3 games

For the console version, use `--project ZorkMLConsole` instead. It has the same options, except for `--cheat`.

The game's own SAVE and RESTORE commands use a single file next to the story file, with a .qzl extension, so each save replaces the last one. The map and what the LLM remembers are saved next to it, with .map.json and .history.json extensions.

When playing with the LLM, a transcript of each session is written to a "logs" folder next to the application.

# Playing by voice

This is experimental. The game runs on your PC, and an Android phone or tablet is its microphone and speaker: you talk, and it reads the game's text to you. It is made for a quiet room. There is no wake word, so it listens to everything while the app is on the screen.

On the PC, you need two speech recognition models:

- [ggml-small.en.bin](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-small.en.bin) for Whisper, which works out what you said. Put it in a "whisper" folder in `%LOCALAPPDATA%` (on Linux, `~/.local/share`), or say where it is with `--whisper`
- [vosk-model-small-en-us-0.15](https://alphacephei.com/vosk/models) for Vosk, which listens for "stop". Unzip it in `%LOCALAPPDATA%\vosk` (on Linux, `~/.cache/vosk`). It is optional: without it, there is still the Stop button

Then start the server, and allow it through the firewall when asked:

```bash
dotnet run -c Release --project ZorkML.Server -- <story file>
```

The app needs .NET's Android workload to build (`dotnet workload install android`). With the phone connected by USB, and USB debugging turned on:

```bash
dotnet build ZorkML.Android -c Release -t:Install
```

In the app, press "PC..." and enter the address that the server shows. Then talk as you would type, pausing after each command.

- "stop" interrupts the reading
- "repeat" reads the last thing again
- Questions work too, such as "what directions can I go?"

Your voice only goes to your own PC, over your local network. The sound isn't saved, but everything the server hears is written down in its log, in the "logs" folder beside the program, including what isn't meant for the game. The connection has no password or encryption, so only use it on a network you trust.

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

# Built with

- [ZLR](https://github.com/taradinoc/zlr) - the Z-machine interpreter
- [UILayout](https://github.com/mikeoliphant/UILayout) - the user interface
- [OllamaSharp](https://github.com/awaescher/OllamaSharp) - talking to Ollama
- [Whisper.net](https://github.com/sandrohanea/whisper.net), [Vosk](https://alphacephei.com/vosk/) and [SpeechRecognition](https://github.com/mikeoliphant/SpeechRecognition) - speech recognition
- [Inter](https://github.com/rsms/inter) and [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) - the fonts

# License

ZorkML is licensed under the GNU General Public License, version 3 only (GPL-3.0-only). See [LICENSE](LICENSE). Dependencies keep their own licenses.
