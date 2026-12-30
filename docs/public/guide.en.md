# User guide

[简体中文](guide.md)

See the [home page](../../README.en.md#install-in-three-steps) to install, and the [installation notes](../../advisor-mod/README.en.md) to update or remove.

## First use

Before combat, press F11 (or your configured key) at the main menu and check automatic actions in every fight, item use and shortcuts. With no previous settings, automatic actions every fight are off, while item use and service auto-start are on. Updates, reinstalls and rollbacks may keep old settings.

## Read the panel

![Compact advice with the skill, target, win estimate and reason for changing position](screenshots/01-combat-panel.jpg)

From top to bottom: status (waiting, calculating, disconnected, incompatible), advice (move, target, reason), the [win estimate](combat-results.en.md#the-win-rate-on-the-panel) and the automatic action button. The bar at the bottom shows the time until this move.

If a boss enters a new phase and information is missing, the panel says what is missing with a short tip, withholds win estimates and stops automatic actions. Play manually; the advisor recalculates once the information is there.

## Start, stop and take over

On your turn with advice ready, press F10 alone or click the automatic action button to start. With the game in front, F10 stops automatic actions for this fight immediately; a move already submitted still resolves. After you make a move yourself during automatic actions, it will not take over again in this fight. Switching to another window only pauses it. The default wait is 2 seconds per move, and hiding the panel does not affect automatic actions. You pick the duelist in the Cowardice boss fight, then it can continue.

After a stop, the advisor resumes according to settings only once it confirms the fight was won, lost or retreated from and sees a new one; returning to the menu does not lift it. [A stop lasts only for the current session](../../README.en.md#before-you-use-it).

Recording software often uses Alt+F10, which also stops automatic actions with the game in front; change the key in settings if needed.

![After stopping, the panel keeps the advice and shows automatic actions off](screenshots/05-stopped.jpg)

## Settings

Pause the game first if in combat, then press F11. Settings save automatically.

| Option | What it does |
| --- | --- |
| Panel / markers / details / high contrast | Controls what is shown and the contrast. |
| Position / size | Picks a screen corner and scales. |
| Automatic actions every fight | When on, reloading a fight after a restart also acts automatically. Pauses after errors in 2 automatic fights in a row; restart it by hand and finish one fight normally to recover. Retreats do not count. |
| Allow items | When off, automatic actions pause if the advice is an item. |
| Delay per move | None, 2 seconds or 4 seconds. |
| Shortcuts | Click one, then press a new key. Esc cancels; F5 and F6 are left to the game. |
| Start with game | Turning it off does not remove the plugin. |
| Combat recording: off / summary / detailed | Summary by default. Applies the next time the companion service starts. |
| Export issue report / delete recordings | Available once the service is connected. |

## Records and export

F7 shows up to 6 confirmed automatic moves, cleared at the next fight; manual moves are not listed.

“Export issue report” picks the most recently written fight, previews the content categories and asks you to confirm within 120 seconds. The ZIP contains only a trimmed `battle.json`, in `%LOCALAPPDATA%\DD2Advisor\exports`, or failing that `%LOCALAPPDATA%\DD2Advisor\service-logs\exports`. Check it before sharing. “Delete recordings” cannot be undone and removes only the current service’s two recording files. For other cleanup see [Recordings and privacy](privacy.en.md).

## FAQ

### No panel

Enter combat, wait for your turn and press F8. Check that `BepInEx/plugins/DD2Advisor/` is directly inside the game folder, without an extra level. Make sure BepInEx is installed. If still missing, look at `BepInEx/LogOutput.log` and your security software’s history.

### Cannot connect

Check that “start with game” is on, and note the advisor version, error text and steps to reproduce.

### Unsupported version, or broken after a game update

Play manually and wait for an advisor ZIP that supports your game version. Do not mix files from different versions; you can also [remove the advisor](../../advisor-mod/README.en.md#remove) for now.

### “Incomplete state information”

The advisor cannot verify this move’s state. Play it manually; it checks again next move. If it keeps happening, note the fight and round.

### Using other mods

Mods that affect combat may disable advice and automatic actions, or leave text advice only. Try again with other mods temporarily moved away.

### Stuttering

Stop automatic actions, set combat recording to summary or off, and restart the game to compare.

### Antivirus warnings

Stop running it, keep protection on, do not restore quarantined files and first [verify the download](../../advisor-mod/README.en.md#verify-the-download). A matching checksum only shows the file is unchanged. When reporting, give the version, file name and detection name, with account names and local paths removed.

### Does it go online or change my save

See [Recordings and privacy](privacy.en.md).
