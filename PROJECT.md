# 项目维护入口

当前源码版本 V2.4.4；技术栈 C# / WinForms / .NET Framework 4.8，Windows x64。

- 用户与开发说明：[README](README.md)。
- 唯一需求基准：[docs/REQUIREMENTS.md](docs/REQUIREMENTS.md)。
- 贡献规范：[CONTRIBUTING](CONTRIBUTING.md)；授权：[LICENSE](LICENSE)。
- 构建：build.ps1；验证：tools/test.ps1；本地输出：dist/PeriBatt.exe。
- 正式 Logo 母版：assets/PeriBatt_Logo_Approved.png；嵌入资源：src/assets；所有设备类型图标在 src/App.cs 中保留。

本仓库维护单份当前源码与需求基准，历史版本见 Git 标签和发布记录。功能边界与待实机验证项以唯一需求文档为准。

[V2.4.4 发布页](https://github.com/Jiangpf9611/Peripheral-Battery/releases/tag/v2.4.4) 提供单文件 PeriBatt.exe 和 SHA-256 校验文件。此版本包含后台监测、Windows 低电量通知和托盘运行，依赖系统 .NET Framework 4.8。
