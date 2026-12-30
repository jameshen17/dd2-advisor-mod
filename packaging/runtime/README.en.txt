Darkest Dungeon II Advisor · Windows x64 trial · Chinese in-game interface

Read the game EULA before installing
https://store.steampowered.com/eula/1940340_eula_0
This project has not received written permission from the studio. The loader and advisor plugin run inside the game process and still load when automatic actions are off. Use them at your own risk.
- Section 1 licenses personal, non-commercial play and requires prior written approval for activities such as modifying, reverse engineering, decompiling, copying or distributing the game.
- Section 11 bars modification, interference, reverse engineering and helping others violate the agreement. The studio may suspend or terminate access to the game.
- Section 14 says the game may inspect memory. If it detects an unauthorized third-party program, it may report account information, the IP address, program details and detection time without notice. Access to online portions may be terminated.

Installation
1. Exit the game. BepInEx 5.4.23.5 for Windows x64 is required and is not bundled. Without it the mod will not load. If needed, obtain BepInEx_win_x64_5.4.23.5.zip from the official release and follow its installation instructions.
   https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5
2. Obtain the Advisor archive from a trusted source. Compare its SHA-256 with the separately published value. In Steam, browse local files and extract the archive into the folder containing Darkest Dungeon II.exe. Check for BepInEx\plugins\DD2Advisor\DD2Advisor.dll. No installer, administrator rights, system Python or Git is required.
3. Launch the game normally. Start with game is on by default. Automatic moves for every battle are off when there are no saved preferences. Updating, reinstalling or rolling back can retain old preferences. Before combat, use F11 (or your configured key) at the main menu to check automatic actions, item use and shortcuts. Game updates and mod conflicts can disable features. Advice and simulations may be inaccurate.

With the game focused, press F10 (or your configured key) to stop automatic actions immediately for this fight. A move already submitted still resolves. After you press Stop, automatic actions stay off until the advisor confirms a win, loss or retreat and identifies a new fight. Returning to the menu alone does not clear the stop. You can restart manually once the fight is identified. Stopping lasts only for this game session. To prevent automatic actions from restarting when you relaunch the game and reload a fight, turn off “每场自动出招” (Automatic actions every fight) in settings. If you take a turn yourself while automatic actions are active, they will not take over again automatically during that fight. Switching windows pauses actions, which continue when you return to the game.

Update, roll back or remove
If the advisor reports a file version mismatch, exit the game, re-extract the complete package and restart the game. Replacing files while the game is running does not clear the warning.
Exit the game and wait for the local service to finish. Delete only BepInEx\plugins\DD2Advisor, then extract the new archive or a saved earlier version. To uninstall, just delete that folder. Settings and battle records remain. Leave the loader and other mods intact.
For older development builds, use the original tools to back up and move DD2Advisor.dll, DD2CombatProbe.dll, DD2NativeCombatAction.dll, .dd2-advisor-install.json and any old DD2Suite.sha256 out of the plugins tree first. Do not keep backups inside plugins.
Extract a compatible strategy patch into the game folder. The newest matching verified directory is selected at launch. To undo a patch, exit and remove the version directory added by that patch under strategies. Keep the base strategy. If files are missing, mixed or damaged, remove the damaged patch or replace the entire Advisor folder. If the main plugin cannot load it cannot show an error. Check BepInEx\LogOutput.log and your security software's protection history.

What it does
• Reads current combat state, legal actions and active mods in memory. Checks plugin names under BepInEx/plugins, hashes its own files and game assemblies under Managed, reads StreamingAssets\Excel and Localization\Poedit, and checks active mods' directories and table names. Shows advice or submits in-game combat actions according to your settings. The game saves the resulting progress normally.
• The plugin directly starts its local runtime\python.exe. A local service and a computation worker exit with the game. The probe uses a current-user Windows named pipe that rejects remote clients. Other IPC uses process pipes, mutexes and local files.
• Exemplar, Ambition and Cowardice are weak spots. Win rates come from simulations with only a few fixed parties.
• Skill names in advice stay in Chinese even when the game is in English. On startup the service only removes combat summaries closed normally more than 30 days ago that still match their closing markers. Remove detailed records and exported ZIPs manually.
• Settings live in BepInEx\config. Requests and results pass through BepInEx\native-combat-action. Under %LOCALAPPDATA%\DD2Advisor, live contains session files and recordings holds your chosen level of battle history. Confirmed exports go to exports or, as a fallback, service-logs\exports. Inspect these files before sharing them. You can turn recording off in settings. BepInEx manages its own logs, configuration and caches.
• Advisor opens no TCP/UDP listening port, contacts no external service, uploads nothing and does not download updates. It does not start PowerShell, set a startup task, write registry keys or edit save files directly. Steam, the game, BepInEx and other mods operate independently. Install only trusted releases and patches. Integrity checks cannot establish publisher identity.

The source is not published for the combat simulator, including the fast follow-up play used in simulations, some of the scoring and the default weights inside it; these ship only as compiled files with the package. We reimplemented the combat rules with reference to the game’s code. Everything else is open source under the MIT License.
As part of this project’s package, you may use the compiled combat simulator free of charge and redistribute it unchanged. The simulator is provided without source code or warranty and is excluded from the MIT License.

See LICENSE, SIMULATOR-LICENSE.txt, runtime\LICENSE.txt, runtime\THIRD_PARTY.md, runtime\THIRD_PARTY.en.md and runtime\licenses. Microsoft components are subject to the included Windows terms. Keep rights notices intact, use only on Microsoft platforms, do not imply Microsoft endorsement or use for malicious, deceptive or unlawful purposes, and require equivalent protections when redistributing.
