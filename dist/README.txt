ZorkML
======

ZorkML plays Z-machine text adventures (Zork, Enchanter, Planetfall and other Infocom games, as well as many newer ones),
with an LLM at your side and a map that draws itself as you explore.

Source, documentation and releases: https://github.com/mikeoliphant/ZorkML


Starting
--------

Run ZorkML (on Windows, ZorkML.exe). It needs the folders and files beside it, so keep them together. .NET is included.

No games are included. Put your story files in ZorkML/Games in your Documents folder, or open one from anywhere.

The LLM is a download of 5.7 GB: press the download button next to "LLM path" in the settings. Without it, everything you
type goes straight to the game. The models for playing by voice are downloads there too.

Transcripts of your games go to ZorkML/Logs in your Documents folder.


Requirements
------------

  - Windows: x64. A graphics card with a current driver is best for the LLM.
  - Linux: x64, with glibc 2.39 or newer (such as Ubuntu 24.04), zenity or kdialog (for choosing files), OpenMP
    (libgomp1) and OpenSSL 3. For the graphics card, its Vulkan driver and libvulkan1.
  - Mac: Apple Silicon, with macOS 15 or newer. ZorkML isn't notarized, so macOS blocks it the first time: allow it in
    System Settings, under Privacy & Security. This works too, in a terminal:
    xattr -dr com.apple.quarantine /Applications/ZorkML.app


License
-------

ZorkML is licensed under the GNU General Public License, version 3 only (see LICENSE). Its source is at the address above.
The licenses of what comes with it are in THIRD-PARTY-NOTICES.txt and the licenses folder.
