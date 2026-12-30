## Windows 3.0.1demo · x64 便携修订版

**此次更新使用数字标签 v3.0.1**，供旧版启动器识别。窗口和产品版本仍显示 3.0.1demo。旧的 v3.0.1demo 预发布包未被覆盖。若已安装第一版 Demo，两包的数值版本相同，请退出托盘后手动更新。

### 相对首个 Demo 补齐的内容
- **蓝匣便携组件**：集成 [rsh-cyber/BlueBox](https://github.com/rsh-cyber/BlueBox) [v1.2.5](https://github.com/rsh-cyber/BlueBox/tree/v1.2.5) 的标准格式源码，随包带运行时，无需安装外部蓝匣。恢复命令行后端入口，支持标准 NScripter SAR/NSA/NS2 归档扫描与提取、TLG5/6 转 PNG，以及 PNG 检查、zlib 解压。图像分类快捷键仍为 Ctrl+Shift+B。详见包内 bluebox/BACKEND.md。
- **范围**：这是标准格式组件，不是完整蓝匣桌面版或完整多引擎 CLI，不含密钥提取、受保护包解密和沙箱。仅处理所选目录顶层的上述归档，不把归档检查当成整作兼容性验证。
- **Unity**：恢复 Unity-DiffCut.cmd 拖放入口，可选择 LZ4HC、LZMA、还原或按需运行；修正独立入口未显式传入差分选项的问题。按需运行仍需要 WinFsp。
- **Godot**：补上 Theora 帧间编码器，保留独立 FFmpeg/FFprobe 探测与复核。增加组件清单、来源、许可证和升级检查。
- **更新**：修正可选助手 DLL 下载地址，完整更新会校验新增程序项。程序内检查更新后，确认安装才会替换本机程序。

### 从 v2.8.4 升级还将获得
- 手机与电脑四位码绑定、局域网裁剪与自动回传、USB + Wi-Fi 聚合及分阶段并行队列，支持批量发送 MV/MZ 游戏到手机。手机端请配套使用 [Android 0.7.3](https://github.com/774417678/Diffcut-Tool/releases/tag/android-v0.7.3)。
- 七档压缩预设、自定义预设、局域网独立预设，单游戏 NTFS/LZX 切换、占用缓存与菜单修复。
- MTool NodeWeb 适配、Unity 并行压缩、标准未加密 Godot PCK v3/v4 和标准 Kirikiri XP3 处理改进。实验引擎请先在副本测试，涉及有损转码时保留原件。

需要 Windows x64 和 .NET Framework 4.8。手动更新前请完成队列、退出游戏和托盘，备份设置与存档，完整解压到可写目录。不要删除 game、runtime 和 diffcut-paths.json。包内不含游戏、存档、ADB、NW.js 或通用媒体工具套件。
