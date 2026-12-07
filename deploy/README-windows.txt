Commanders Online for Windows: Zero Hour games on a server
==========================================================
commanders-online.net

The game runs on a server, and each player gets only what their own units see. Rooms, chat, the
start of a game and its results show in the window of the game.

What you need
  Command & Conquer Generals Zero Hour 1.04: from Steam, the EA app, or a disc with patch 1.04.
  64-bit Windows 10 or 11.

Install
  Unpack this archive into the Zero Hour folder, next to Generals.exe and the .big files, and let
  it replace the files of an older kit. Steam keeps the game in
    C:\Program Files (x86)\Steam\steamapps\common\Command & Conquer Generals - Zero Hour
  In Steam: right-click the game, Manage, Browse local files.
  The game itself does not change: Generals.exe still starts the original game, without the patch.

Start
  Double-click CommandersOnline.exe.
  Windows may warn about an unknown publisher: click "More info", then "Run anyway".
  If the firewall asks about the game, let it use the network.
  The game opens its window with Commanders Online in it, connected to play.commanders-online.net.
  Register on the sign-in screen: Commanders Online has accounts of its own, not those of Steam or
  EA.
  The size of the window, full screen, how high the camera goes and the options of the game are
  in the settings.
  A second player on the same computer starts a profile of their own, with its own sign-in:
    CommandersOnline.exe --profile second

Community Patch
  Every game of Commanders Online, on your computer and on the servers, loads the Community Patch
  of TheSuperHackers, which the archive brings in CommandersOnlinePatch: its fixes and its balance.
  CommandersOnline picks the language of your Zero Hour. A game without it cannot join the servers.

Its own folder
  The game of Commanders Online keeps its options, replays, screenshots and crash reports in
  CommandersOnlineData, in the Zero Hour folder: apart from the Documents folder of the original
  game and other builds, whose options it neither reads nor changes. When the Zero Hour folder is
  read only, as under Program Files, the folder is %LOCALAPPDATA%\CommandersOnline\GameData.

Older kits
  CommandersOnline replaces the client of the older kits: its first start removes the folders
  lobby-client and lobby-client-windows and the launchers that started them, and keeps the
  sign-in and the settings.

If something goes wrong
  If the game crashes: Settings, Report a problem, Send report. The logs and the crash go to the
  server. When the game window crashes, a window with the same button comes up by itself.
  Or send these files to whoever runs the server, with CommandersOnline-version.txt, which names
  this build: in %APPDATA%\CommandersOnline, commanders-online.log, game-window.log and the .log
  files in tickets. The files named .prev.log are those of the start before, after a crash.
  If the game crashed, also ReleaseCrashInfo.txt and the newest CrashMZ file in CrashDumps from
  CommandersOnlineData.
