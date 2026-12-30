# Recordings and privacy

[简体中文](privacy.md)

## What it does in the game

The advisor reads the current fight and available actions from the game process and passes them to a local service for simulation. It submits moves through the game’s action interface only when automatic actions are on. Fights affect save progress as usual; the advisor itself does not rewrite saves.

Simulation uses only the enemies of the current wave and reinforcements. The temporary local snapshot also holds identifiers for every wave of the fight, which could in principle be matched to later enemies, so do not share the whole `live/` folder. Snapshots do not collect the random generator state, precomputed hit results or unlock progress.

## Local files

| Location | Purpose |
| --- | --- |
| `Darkest Dungeon II_Data` in the game | Read combat rules and language files, and check the version. |
| `BepInEx/plugins/DD2Advisor/` in the game | Installed files. The advisor scans plugin file names and enabled mods. |
| `BepInEx/config/` and `BepInEx/native-combat-action/` in the game | Plugin settings, and local requests and results. |
| `%LOCALAPPDATA%/DD2Advisor/` | Session data, logs, recordings and exported ZIPs. |

Recording settings take effect the next time the service starts. Even with recording off, the simulator still uses temporary local snapshots. Detailed recordings also retain the starting state, individual moves and combat events. At startup the service removes combat summaries that ended normally more than 30 days ago and are unchanged. Summaries left by crashes, detailed records and exported ZIPs must be removed manually.

## Network and sharing

The advisor communicates only through local pipes and files. In normal use it does not go online, upload or download updates, and writes no registry or startup entries. The plugin starts the bundled Python, which normally exits with the game. Issue reports are exported after you preview and confirm, and sharing is up to you. The game, Steam and other mods have their own network behavior, and the game may detect and report third-party programs; see [Terms and risks](disclaimer.en.md).
