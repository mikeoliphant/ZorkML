<h1 align="center">
  <img src="Banner.png" alt="ZorkML" height="180">
</h1>

ZorkML is a cross-platform (Windows, Linux, Mac, Android) application for playing Z-machine and Glulx text adventures (Zork, Enchanter, Planetfall and other Infocom games, as well as many newer ones).

At its core, it a fast, modern, thoughtfully designed adventure game player that runs on desktop, mobile, and even TV displays.

It also includes some (entirely optional) advanced experimental features - an LLM "assistant" at your side, a map that draws itself as you explore, voice command input and audio narration with generated speech.

<img width="1002" height="813" alt="zorkml" src="https://github.com/user-attachments/assets/33b7b9ba-0986-4f8b-8542-b2956866bd4f" />

# Platforms

ZorkML has cross-platform support for Windows, Linux, macOS, and Android.

# Features

- Plays Z-machine story files (.z1 to .z8, or a Blorb containing one)
- Plays Glulx story files (.ulx, or a Blorb containing one), as larger newer games often are
- Ask questions in plain English: "what am I carrying?", "what was the name of that wizard guy?"
- When the game doesn't understand a command, the LLM suggests one that it would
- Automatic mapping
- Can also be used as a plain interpreter, with no LLM
- Runs in a window of its own, with dark or light colors, or in a console (without the map)
- Play by voice, at the PC or from the couch with an Android phone (experimental), and the map on your Android TV

# How the LLM is used

The LLM runs on your own computer, and nothing you type to a game leaves it. It answers your questions and helps when the game doesn't understand you, but you are the one playing: it never sends anything to the game itself.

Commands go to the game first, and you see the game's own text. If the game doesn't act on what you typed, the LLM may suggest a command:

```
Try "open mailbox"? (y for yes)
```

It is only sent to the game if you say yes. You don't have to wait for it: if you start typing first, there is no suggestion.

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
- `goto` and a place on the map: walk back there ("goto kitchen", see [The map](#the-map))
- `exits`: list the exits of the room. In games that have no such command, you get the obvious ones: those that the game mentions and those you have taken
- `undo`: take back what you did last (see [Undo](#undo))
- `q`: quit

The same goes for commands about the game itself: `save`, `restore`, `restart`, `score`, `version`, `verbose`, `brief`, `superbrief`, and so on. Not every game has all of them.

# Undo

`undo` takes back the last line that did something, up to 20 of them, in every game, and also after you died. The map and what the LLM remembers go back too. Everything that came from one line is undone at once, so after a `goto` you're back where you started. Lines that took no time in the game don't count.

A game's own `undo`, if it has one, is `!undo`.

# Saving

When you leave a game, or close the app, your place in it is kept. The next time, it goes on from there, with the text, the map and what the LLM remembers. The app opens the game that you played last. To start over, type `restart`. (The console version and the server for the phone don't do this yet: they start from the beginning.)

You can also keep as many saves as you like:

- `save`: choose a name for the save. A name is suggested, with where you are and your score
- `restore`: go back to your latest save, or choose another one
- `quicksave`: save without being asked anything. The newest 5 quicksaves are kept. Saves that you gave a name are never deleted
- `quickrestore` or `quickload`: go back to your latest save, of either kind, without being asked

On a phone, by voice and in the console version, `save` and `restore` do the same as `quicksave` and `quickrestore`.

Saves are in a folder named after the story file, in `Saves` next to it. They are in the usual Quetzal format (.qzl), so other interpreters should be able to read them. The map and what the LLM remembers are in the same file.

# The map

The map shows the rooms you have been in and the ways you have taken between them. When you find a new way, ZorkML also looks for the way back, as paths can bend: if you went northeast, it may be west. Dotted lines are ways that aren't compass directions, such as up, down, or "enter shack".

A short line that ends in nothing is an exit you haven't taken yet, and a small arrow above or below a room is one that goes up or down. The map only shows exits that the game mentions, in its description or when asked for the `exits`, and only if you can go there now, so secret ways stay secret. It doesn't say where they lead. Some games describe their exits badly: there can be more than the map shows.

- Drag the background to look around, and double-click it to go back to the current room
- Drag a room to move it. This pins it, and automatic layout will leave it where you put it
- Double-click a room to walk there, as `goto` does
- Turn the mouse wheel to zoom, or pinch with two fingers on a phone. Zoomed far out, only the room you're in has its name; point at another to see it
- Right-click the background for "Show Whole Map". On a phone, hold a finger on it and let go
- Click the pin of a pinned room to un-pin it
- Right-click a room for a menu with both
- On a phone, hold a room for a moment before you drag it, or let go for the menu

The map is beside the text, or above it if the window or the screen is higher than it is wide. The button at the top hides it.

The map tries not to give away more than the game does. Places that look the same, as in a maze, share one box, drawn as a stack.

Type `goto` or `go to` and the name of a place to walk back to it: "goto kitchen". A part of the name is enough, if it's in whole words. ZorkML takes the shortest way on the map, with the commands that you would type yourself, so it takes as many turns. It doesn't look out for danger, or for the dark. It only stops if you end up somewhere else, or if the game asks something. `undo` takes back the whole walk. It doesn't work for places that look the same as others, or by way of them.

When you SAVE your game, the map is saved with it, along with the rooms you have pinned. RESTORE brings it back as it was when you saved. The same goes for what the LLM remembers, so you can still ask "what is my mission?" when you pick a game up again. After a RESTORE, or when you come back to a game after a few hours, the LLM offers to sum up the story so far. You can also ask for that at any time, with "summary".

In a long game, the LLM only remembers the older parts as a summary, so it may have forgotten some details. When you pick a long game up again, it takes about a minute to read what happened so far. You can ask it things in the meantime, but it only knows the latest part then.

# Getting games

No games are included. You need a story file, such as one from a copy of an Infocom game that you own. There are also many freely available games at the [Interactive Fiction Archive](https://www.ifarchive.org) and the [Interactive Fiction Database](https://ifdb.org).

The easiest way to get one of those is Find Games, the magnifying glass at the top of the window. It searches the Interactive Fiction Database for games that ZorkML can play, shows what they are about and how they are rated, and downloads them to your games folder, also from `.zip` files. Leave the search box empty to see the best rated ones. The search works as on the website, so `genre:mystery` or `author:plotkin` work too. What you search for is sent to ifdb.org, and the games come from wherever it says they are, mostly the Interactive Fiction Archive.

Your games are in `ZorkML\Games` in your Documents folder. Each downloaded game has a folder of its own, with its saves and whatever else came with it, such as a manual. The folder button at the top opens it. "Open a File..." in Find Games opens a story file from elsewhere, or adds the games in a `.zip`. You can also put games there yourself, with or without a folder. To keep them somewhere else, change the folder in the app's settings.

Version 6 games (Zork Zero, Shogun, Journey and Arthur) need graphics, which ZorkML doesn't support.

# Setting up the LLM

The LLM is a file that you download once: press the download button next to "LLM path" in the settings. It is [Qwen3.5-9B](https://huggingface.co/unsloth/Qwen3.5-9B-GGUF) (`Qwen3.5-9B-Q4_K_M.gguf`, 5.7 GB), and goes to `ZorkML\LanguageModels` in your Documents folder. Until it is there, everything you type goes straight to the game, questions too.

It uses about 7 GB of video memory while ZorkML is open (not with `--direct`). If your graphics card has less, part of the model runs on the CPU, which is slower. On my Radeon RX 6700, most answers take about two seconds.

You can choose another model in the settings, if it is in the GGUF format and works with [llama.cpp](https://github.com/ggml-org/llama.cpp), but this is the one I play with. For the console version, download the model with the window first, or use `--model`.

If you build ZorkML yourself, you also need [the server that runs the LLM](#the-llm).

# Running

Download ZorkML from the [releases page](https://github.com/mikeoliphant/ZorkML/releases):

- Windows: the installer (`setup.exe`), or the `.zip`
- Mac, with Apple Silicon and macOS 15 or newer: the `.dmg`. ZorkML isn't notarized, so macOS blocks it the first time. Allow it in System Settings, under Privacy & Security
- Linux, x64 with glibc 2.39 or newer (such as Ubuntu 24.04): the `.tgz`. It needs GTK 3, OpenMP (`libgomp1`) and OpenSSL 3, and `libvulkan1` for the graphics card

The downloads have the window, with everything it needs except games and models. For the console version or the server for the phone, [build from source](#building-from-source).

If you built it yourself, start it from the ZorkML folder:

```bash
dotnet run -c Release --project ZorkML.Desktop
```

Choose a game from the list at the top. To play one from another folder, press "Open a File..." in Find Games. It asks if you want to add it to your games, unless it is there already. If you do, it is copied to your games folder, with any saves it has.

You can also start a game directly, by adding its name after `--` (or after the name of the downloaded program). The start of the name is enough (`-- enchanter`), and the path of a story file works too.

Options, which also go after `--`:

- `--phone`: the app [as it is on a phone](#on-a-phone), in a window of that size. You type at the prompt, and it doesn't listen or speak
- `--direct`: play without the LLM
- `--model <file>`: use another LLM this time
- `--games <folder>`: use another games folder this time
- `--cheat`: start with the whole map filled in. This is one big spoiler, and is meant for testing the map. It only works with Infocom's version 3 games

For the console version, use `--project ZorkML.ConsoleApp` instead. It has the same options, except for `--cheat`, and needs the name of a game. Without one, it lists the games you have.

When playing with the LLM, a transcript of each session is written to `ZorkML\Logs` in your Documents folder.

# Playing by voice

This is experimental. You talk, and it reads the game's text to you. It is made for a quiet room. There is no wake word, so it listens to everything while listening is on.

It needs some models. The settings show where each one is, with a download button for those that aren't there. Downloads go to `ZorkML\SpeechModels` in your Documents folder. To use a model from somewhere else, choose where it is; an empty path is the downloaded one.

For listening, [Whisper](https://huggingface.co/ggerganov/whisper.cpp) (`ggml-small.en.bin`, 488 MB) works out what you said. Other sizes work too, if you download them yourself.

For reading on a PC, there are two models to choose between, Pocket TTS and Kokoro. They are in the format of audio.cpp. The downloads have it; if you build ZorkML yourself, [build it first](#the-voices):

- [Pocket TTS](https://huggingface.co/audio-cpp/audio.cpp-gguf/tree/main/PocketTTS-GGUF/english) (223 MB) speaks with the voices of recordings. Four of [these audiobook readers](https://huggingface.co/kyutai/tts-voices/tree/main/voice-zero) are downloaded with it. To add more, put recordings of up to 10 seconds in the `narrators` folder beside the model, named as you want to see them in the app (`Stuart Bell.wav`)
- [Kokoro](https://huggingface.co/audio-cpp/audio.cpp-gguf/tree/main/Kokoro-82M-GGUF) (212 MB) has narrators of its own

The server for the phone uses the same models. To use others, say where they are with `--whisper`, `--voice` (Pocket TTS) and `--kokoro`.

The voice has some options, which you can change during a game:

- Voice: Pocket TTS or Kokoro, or Android's own on a phone
- Voice runs on: the CPU or the graphics card (not for Android's)
- Narrator: who to sound like. With Pocket TTS, these are your recordings, and some work better than others
- Join sentences: read several sentences in one go

What you can say, besides what you would type (pause after each command):

- "stop" ends the reading. So does anything else you say to the game, about a second after you've said it
- "repeat" reads the last thing again
- "summary" tells the story so far
- Questions work too, such as "what directions can I go?"

What is heard is written down in `ZorkML\Logs` in your Documents folder, including what isn't meant for the game. The sound isn't saved.

## At the PC

The speaker button at the top of the window turns reading on, and the microphone button turns listening on. You can use one without the other, and go on typing. Esc, or entering a command, stops the reading.

It uses your system's default sound output and microphone. To change that, press "Audio Settings..." in the settings. Headphones work best: with speakers, the microphone hears the voice too, which can interrupt itself, and you may need Esc to stop it.

## On a phone

The Android app plays games on the phone itself, by typing and without a language model. The bar at the top is like the window's: the list of your games, Find Games, the map, and the settings. "Open a File..." in Find Games adds a story file, or a zip with one, from the phone. Tap the text to close the keyboard, and the text box to open it again. The game continues where you left it, also after Android has closed the app. `undo` can't go back further than that.

The speaker button reads the game's text aloud, with Android's own text-to-speech. It is always there, with nothing to download. The settings have its narrators: the English voices that are installed on the phone. Sending a command stops the reading.

The microphone button has the phone listen for what you say, with Android's own speech recognition. It runs on the phone, and nothing you say leaves it. The button is only there if the phone has it, which takes Android 13 or later. It knows ordinary words, but not the names that a game made up: type those. As on the PC, you can talk while it's reading, and "stop" ends that.

While it listens, the text box shows whether it hears you, and when it didn't catch what you said. If it keeps getting something wrong, turn on "Dev mode" in the settings: the text then says what was heard, what was corrected, and what was sent to the game.

The app needs .NET's Android workload to build (`dotnet workload install android`). With the phone connected by USB, and USB debugging turned on:

```bash
dotnet build ZorkML.Android -c Release -t:Install
```

Uninstalling the app deletes its games and saves.

### Playing from your PC

With "Play from PC...", at the top of the list of games, the game runs on your PC, with the language model, and the phone or tablet is its microphone, speaker and screen. Pocket TTS and Kokoro are optional here: without them, the phone reads with its own.

Start the server, and allow it through the firewall when asked:

```bash
dotnet run -c Release --project ZorkML.Server -- <game>
```

The game is the name of one in your games folder, or the path of a story file.

The window on a PC has "Play from PC..." too, for a game on another PC, but there you can only type.

The app finds the server by itself, if both are on the same network. If it doesn't, press "PC..." and enter the address that the server shows. The options for the voice are under "Voice...", where you can choose one of the PC's models, or Android's on the phone.

Drag the grip between the map and the text to give either more room.

To type instead of talking, press "Type". The microphone is off then, and nothing is read aloud. The map makes room for the keyboard, and is back when you close it. "Talk" goes back to talking.

While a phone is connected, the server keeps a Windows PC from going to sleep by itself.

## With a TV

While you play with a phone, an Android TV or a tablet can show the game's text and the map. Any number of them can connect. It is the same app: to install it on a TV, turn on USB or network debugging there, connect to it (`adb connect <the TV's address>`), and use the command above. With several devices connected, add `-p:AdbTarget="-s <device>"`, with a name from `adb devices`.

It finds the server by itself too. If it doesn't, press OK on the TV's remote control to enter the PC's address. Up and down scroll the text. On another device, press "PC..." and choose "Only show the map and the text".

Update the app on all your devices when you update the server.

## Your network

Your voice only goes to your own PC, over your local network. While the server runs, it tells any device there that asks your PC's name and which game you're playing. The connection has no password or encryption, so only use it on a network you trust.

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

The solution includes the Android app, which needs .NET's Android workload (`dotnet workload install android`). Without it, build the project you want instead, such as `ZorkML.Desktop`.

## The LLM

The LLM is run by [llama.cpp](https://github.com/ggml-org/llama.cpp)'s server. This downloads its official build, which works with most graphics cards. Do it before building ZorkML:

```powershell
powershell -ExecutionPolicy Bypass -File Dependencies\get-llama-server.ps1
```

On Linux or a Mac, run the script with [PowerShell](https://github.com/PowerShell/PowerShell) (`pwsh`). There is no official build for Macs with an Intel processor.

## The voices

The voices need [audio.cpp](https://github.com/0xShug0/audio.cpp). Without it, everything else works. To build it, you need:

- On Windows: Visual Studio with C++, CMake, Ninja and the [Vulkan SDK](https://vulkan.lunarg.com/)
- On Linux: a C++ compiler, CMake, glslc and the headers of Vulkan and SPIR-V (on Ubuntu, `build-essential cmake glslc libvulkan-dev spirv-headers`)
- On a Mac: Xcode's command line tools and CMake

Do this before building ZorkML (with `pwsh` on Linux or a Mac):

```powershell
powershell -ExecutionPolicy Bypass -File Dependencies\build-audiocpp.ps1
```

# Built with

- [ZLR](https://github.com/taradinoc/zlr) - the Z-machine interpreter ([with small changes](https://github.com/mikeoliphant/zlr) for old Inform games)
- [GLR](https://github.com/mikeoliphant/glr) - the Glulx interpreter
- [UILayout](https://github.com/mikeoliphant/UILayout) - the user interface
- [llama.cpp](https://github.com/ggml-org/llama.cpp) - running the LLM
- [Qwen3.5](https://huggingface.co/Qwen/Qwen3.5-9B) by the Qwen team (licensed under Apache 2.0), as prepared by [Unsloth](https://huggingface.co/unsloth/Qwen3.5-9B-GGUF) - the LLM
- [Whisper.net](https://github.com/sandrohanea/whisper.net) - speech recognition
- [Pocket TTS](https://github.com/kyutai-labs/pocket-tts) by Kyutai (its model is licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) - one of the voices. Its narrators are from [Voice-Zero](https://github.com/OwenTyme/voice-zero), a selection of readers from LibriVox
- [Kokoro](https://huggingface.co/hexgrad/Kokoro-82M) by hexgrad, with [espeak-ng](https://github.com/espeak-ng/espeak-ng) - the other voice
- [audio.cpp](https://github.com/0xShug0/audio.cpp) - running the voices
- [AudioCpp-Bindings](https://github.com/christopherthompson81/AudioCpp-Bindings) by christopherthompson81 - using audio.cpp from C# (its `AudioCpp` project is copied to `Dependencies/AudioCpp`, with its license)
- [AudioDecode](https://github.com/mikeoliphant/AudioDecode) - reading the narrators' recordings
- [AudioIOSharp](https://github.com/mikeoliphant/AudioIOSharp) and [AudioDsp](https://github.com/mikeoliphant/AudioDsp) - sound in the window
- [Inter](https://github.com/rsms/inter) and [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) - the fonts

# Trademarks

ZorkML is an independent project. It is not affiliated with, endorsed by or sponsored by the owners of Zork, Infocom's other games or the Infocom name. "Zork", "Infocom" and the names of other games and products are trademarks of their respective owners.

ZorkML does not include any games.

# License

ZorkML is licensed under the GNU General Public License, version 3 only (GPL-3.0-only). See [LICENSE](LICENSE). Dependencies keep their own licenses.
