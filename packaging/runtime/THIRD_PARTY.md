# Windows x64 运行时及许可

[English](THIRD_PARTY.en.md)

## Python 和 Microsoft 组件

官方内嵌 CPython 3.14.11 Windows x64 归档的地址和 SHA-256 见 [inputs.json](inputs.json)。保留原始 LICENSE.txt 的 Python、内置组件和 Windows 二进制附加条款。仅改模块路径配置。保留原归档的 vcruntime140.dll 和 vcruntime140_1.dll；还使用 Windows 自带的 UCRT，不分发 NumPy、OpenBLAS 或另行打包的 MSVCP140。

按 LICENSE.txt 的 Windows 附加条款，不更改微软权利标记，不冒称微软来源或背书，只在微软平台运行，不用于恶意、欺骗或非法程序。再次分发须保留对下游的同等保护。[微软分发说明](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution)

## 模拟器和权重

不公开源码的部分是战斗模拟器，以及它里面推演用的快速续招、部分评分和默认权重，只随安装包提供编译好的文件。模拟器重写了游戏的战斗规则，实现时参考了游戏代码。其余部分按 MIT 许可开源。

编译好的战斗模拟器可随本项目安装包免费使用和原样再分发。模拟器不提供源码，不附带任何担保，不在 MIT 许可范围内。

[Rust 组件](licenses/CRATES.txt)随附其原许可。live_weights.json 是本项目调校的策略参数。

[项目许可](../../LICENSE) · [模拟器使用条件](../../SIMULATOR-LICENSE.txt)
