# 参与贡献

[English](CONTRIBUTING.en.md)

## 提交改动

欢迎用中文或英文提交问题和拉取请求。请写出最小复现、预期和实际结果，并说明你跑过哪些测试。策略改动用同一起点和相同种子配对比较，注明结果来自模拟还是实机。游戏文件、账号、存档和原始记录请留在本机。共同遵守[行为准则](CODE_OF_CONDUCT.md)，安全问题用[私密报告](SECURITY.md)。

## 代码在哪里

`advisor-mod/` 是游戏内面板和自动出招，`advisor-service/` 校验局面并生成建议，`python/dd2trainer/` 是选招策略。战斗模拟器，以及它里面推演用的快速续招、部分评分和默认权重不公开源码，其余部分按 MIT 许可开源。接口见[模拟器接口](python/simulator-interface.md)，使用条件见[这里](SIMULATOR-LICENSE.txt)。

## 测试

无需游戏或模拟器。用 Python 3.11 在仓库根目录运行：

```powershell
py -3.11 -B tools/public/check_public.py HEAD --tests
```

新增公开文件要同步更新[公开文件清单](tools/public/source-allowlist.json)。改胜率数据时编辑 `docs/public/combat-results.json`，再运行 `py -3.11 -B tools/public/render_combat_results.py` 生成表和图。

## 编译 C# 插件

需要本机合法安装的游戏、[BepInEx 5.4.23.5 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5)、Roslyn、.NET Framework 工具和 .NET 6 或更新的运行时。`$game` 设为游戏目录：

```powershell
./combat-probe/compatibility/compare.ps1 -GameDir $game
./combat-probe/build-suite.ps1 -GameDir $game -OutputDir (Join-Path $PWD 'local/build')
```

游戏版本不符时先核对差异，不要移除版本保护来通过。游戏文件不要提交或分发。
