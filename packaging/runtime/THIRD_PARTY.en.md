# Windows x64 runtime licenses

[简体中文](THIRD_PARTY.md)

## Python and Microsoft components

See [inputs.json](inputs.json) for the official CPython 3.14.11 Windows x64 embeddable archive and SHA-256. Retain the upstream LICENSE.txt with Python, bundled component and additional Windows binary terms. Only the module search path configuration changes. The package uses the original vcruntime140.dll and vcruntime140_1.dll and Windows’ own UCRT. It does not distribute NumPy, OpenBLAS or a separate MSVCP140 copy.

Under the additional Windows terms in LICENSE.txt, keep Microsoft’s rights notices, neither claim Microsoft origin nor endorsement, run it only on a Microsoft platform and keep it out of malicious, deceptive or unlawful programs. Redistribution must keep equivalent downstream protections. [Microsoft redistribution terms](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution)

## Simulator and weights

The source is not published for the combat simulator, including the fast follow-up play used in simulations, some of the scoring and the default weights inside it; these ship only as compiled files with the package. We reimplemented the combat rules with reference to the game’s code. Everything else is open source under the MIT License.

As part of this project’s package, you may use the compiled combat simulator free of charge and redistribute it unchanged. The simulator is provided without source code or warranty and is excluded from the MIT License.

The [Rust components](licenses/CRATES.txt) keep their upstream licenses. live_weights.json holds locally tuned project strategy parameters.

[Project license](../../LICENSE) · [Simulator terms](../../SIMULATOR-LICENSE.txt)
