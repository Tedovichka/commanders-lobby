Commanders Online for Linux: Zero Hour games on a server
========================================================
commanders-online.net

The game runs on a server, and each player gets only what their own units see. Rooms, chat, the
start of a game and its results show in the window of the game.

What you need
  Command & Conquer Generals Zero Hour 1.04 from Steam, which runs it under Proton. Zero Hour from a
  disc or the EA app works too, see "Without Steam".

Install
  Start Zero Hour through Steam once, so that Steam makes its Proton prefix, and close it.
  Unpack this archive into the Zero Hour folder, next to Generals.exe and the .big files, and let
  it replace the files of an older kit:
    unzip -o commanders-online-linux-*.zip -d ~/.local/share/Steam/steamapps/common/"Command & Conquer Generals - Zero Hour"
  Another Steam library has the game in its own steamapps/common. In Steam: right-click the game,
  Manage, Browse local files.
  The game itself does not change: Steam still starts the original game, without the patch.

Start
  Double-click CommandersOnline, the file without .exe, or run it in a terminal:
    ./CommandersOnline
  The first start puts Commanders Online in the menu of applications. Steam finds it there too,
  under "Add a Non-Steam Game".
  The game opens its window with Commanders Online in it, connected to play.commanders-online.net.
  Register on the sign-in screen: Commanders Online has accounts of its own, not those of Steam or
  EA.
  The size of the window, full screen, how high the camera goes and the options of the game are
  in the settings.
  A second player on the same computer starts a profile of their own, with its own sign-in:
    ./CommandersOnline --profile second

Without Steam
  Unpack the archive into your Zero Hour folder and start CommandersOnline. The first start asks
  what runs the game:
    Proton, recommended: runs the game as Steam does. CommandersOnline downloads GE-Proton and the
    Steam runtime once, about 750 MB, into ~/.local/share/CommandersOnline. It needs Python 3.10 or
    newer, or umu-launcher of your system. With Proton of Steam on the computer it downloads less.
    Wine: the Wine of your system, nothing to download.
  ./CommandersOnline --choose-runner asks again.

Community Patch
  Every game of Commanders Online, on your computer and on the servers, loads the Community Patch
  of TheSuperHackers, which the archive brings in CommandersOnlinePatch: its fixes and its balance.
  CommandersOnline picks the language of your Zero Hour. A game without it cannot join the servers.

Its own folder
  The game of Commanders Online keeps its options, replays, screenshots and crash reports in
  CommandersOnlineData, in the Zero Hour folder: apart from the Documents folder in the Proton
  prefix that the original game and other builds use, whose options it neither reads nor changes.

Older kits
  CommandersOnline replaces the client of the older kits: its first start removes the folders
  lobby-client and lobby-client-windows and the launchers that started them, and keeps the
  sign-in and the settings.

If something goes wrong
  If the game crashes: Settings, Report a problem, Send report. The logs and the crash go to the
  server. When the game window crashes, a window with the same button comes up by itself.
  Or send these files to whoever runs the server, with CommandersOnline-version.txt, which names
  this build: in ~/.config/CommandersOnline, commanders-online.log, game-window.log and the .log
  files in tickets. The files named .prev.log are those of the start before, after a crash.
  If the game crashed, also ReleaseCrashInfo.txt and the newest CrashMZ file in CrashDumps from
  CommandersOnlineData.
