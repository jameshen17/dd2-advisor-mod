# 安装补充、更新和卸载

[English](README.en.md)

安装步骤和风险说明见[首页](../README.md#安装三步)。支持范围见[使用前要知道](../README.md#使用前要知道)，[实机验证进度](../README.md#实机验证进度)也在首页。

安装包里已带运行所需的 Python，不需要安装程序、系统 Python 或 Git。游戏目录可写时无需管理员权限。装好后应有 `BepInEx/plugins/DD2Advisor/DD2Advisor.dll`。

## 核对下载文件

安装包从[发行页](https://github.com/jameshen17/dd2-advisor-mod/releases)下载。解压前在下载目录打开 PowerShell：

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath ".\DD2Advisor-0.2.0.zip"
```

和发行页上同一文件的 SHA-256 逐位比较，大小写可忽略。不一致或找不到校验值就不要安装。

## 更新和回退

退出游戏，等顾问服务退出。把整个顾问目录备份到 `plugins` 以外并移走旧目录，再解压新版整包，不要覆盖混装。回退时移走现有目录，恢复旧目录或旧 ZIP。设置文件是 `BepInEx/config/local.dd2.advisor-ui.json`，可一并备份。回退顾问不会回退游戏存档。

## 卸载

退出游戏后删除 `BepInEx/plugins/DD2Advisor/`。BepInEx、其他模组、顾问设置和记录会保留。临时停用时，把整个目录移出 `plugins` 即可。

## 打法补丁

核对补丁说明里的基础版本和 SHA-256 后，把补丁 ZIP 解压到游戏目录，启动时自动选用适用于当前版本的最新打法。回退时退出游戏，只删除补丁新增的 `strategies/` 版本子目录。启动异常时先移出该子目录，仍不行再恢复完整备份。

## 从旧开发版升级

先用原工具备份并移出 `DD2Advisor.dll`、`DD2CombatProbe.dll`、`DD2NativeCombatAction.dll`、`.dd2-advisor-install.json` 和可能存在的 `DD2Suite.sha256`。整个 `plugins` 树都会检查，备份也要放到树外。不要删除整个 `config` 目录。

[使用指南](../docs/public/guide.md) · [常见问题](../docs/public/guide.md#常见问题)
