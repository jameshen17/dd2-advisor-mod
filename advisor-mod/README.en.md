# Installation notes, updating and removal

[简体中文](README.md)

Installation steps and risks are on the [home page](../README.en.md#install-in-three-steps). Supported setups are under [Before you use it](../README.en.md#before-you-use-it), and [In-game verification](../README.en.md#in-game-verification) is there too.

The package includes the Python it needs, with no installer, system Python or Git required. No administrator rights are needed if the game folder is writable. After installing you should have `BepInEx/plugins/DD2Advisor/DD2Advisor.dll`.

## Verify the download

Download the package from [Releases](https://github.com/jameshen17/dd2-advisor-mod/releases). Before extracting, open PowerShell in the download folder:

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath ".\DD2Advisor-0.2.0.zip"
```

Compare every character with the SHA-256 for the same file on the release page, ignoring case. If it differs or there is no checksum, do not install.

## Update and roll back

Exit the game and wait for the advisor service to exit. Back up the whole advisor folder outside `plugins`, move the old folder away and extract the new full package; do not overwrite or mix files. To roll back, move the current folder away and restore the old folder or ZIP. Settings are in `BepInEx/config/local.dd2.advisor-ui.json`, which you can back up too. Rolling back the advisor does not roll back your game save.

## Remove

Exit the game and delete `BepInEx/plugins/DD2Advisor/`. BepInEx, other mods, advisor settings and recordings are kept. To disable it temporarily, move the whole folder out of `plugins`.

## Strategy patches

Check the base version and SHA-256 in the patch notes, then extract the patch ZIP into the game folder; at startup the newest strategy for your version is chosen. To roll back, exit the game and delete only the version subfolder the patch added under `strategies/`. If startup fails, move that subfolder out first, then restore a full backup if needed.

## Upgrading from an old development version

First use the original tool to back up and remove `DD2Advisor.dll`, `DD2CombatProbe.dll`, `DD2NativeCombatAction.dll`, `.dd2-advisor-install.json` and `DD2Suite.sha256` if present. The whole `plugins` tree is checked, so keep backups outside it. Do not delete the whole `config` folder.

[User guide](../docs/public/guide.en.md) · [FAQ](../docs/public/guide.en.md#faq)
