## Windows 3.0.2 · x64 便携版

相对 [2.8.4](https://github.com/774417678/Diffcut-Tool/releases/tag/v2.8.4)，新增手机与电脑之间的局域网裁剪、双向传输、七档压缩预设，并更新游戏库和多引擎处理。配套手机端为 [Android 0.7.3](https://github.com/774417678/Diffcut-Tool/releases/tag/android-v0.7.3)。

本版合并并替代原有两份 3.0.1 发布公告。窗口显示 3.0.2demo，更新标签为 v3.0.2。

### 电脑与手机协作
- 首次连接用动态四位码配对，绑定记录保存在本地。电脑接收手机发来的 MV/MZ 游戏，按独立的局域网预设裁剪并回传，手机校验后自动解压为新副本。ZIP STORE 将小文件打包后传输，不做额外的压缩编码。
- 电脑游戏库新增「发送到设备」按钮和右键菜单，可单选或批量发送 MV/MZ 网页游戏。手机须打开游戏库并确认接收；不重复裁剪，不带 Windows 运行库、存档，不覆盖同名游戏。
- 接收、裁剪、回传分阶段排队，互相独立。手机上传、下载和解压也可并行。显示任务进度，支持取消、失败后继续和重试。
- 支持普通局域网、USB 直连和 USB + Wi-Fi 聚合。链路中断时由另一条线路补传缺失分片，保留分片确认及整包校验。USB 需要安装 ADB 并在手机授权。
- 游戏库与接收端共用进程，可在托盘继续接收。设置 → 局域网可启用登录后后台接收，默认不开机自启。完全退出托盘后无法接收手机任务。
- 启动时自动检查正式版与公告，手动检查仍保留。公告栏补充了 2.8.4 的 Godot/Kirikiri 兼容提醒和新引擎测试邀请。

### 预设、磁盘与游戏库
- 新增 none、low、medium、high、xhigh、max、ultra 七档预设，提供颜色、动效和简短说明。none 保留手动配置，最高档 ultra 为橙色。高档位可能采用有损转码，请保留原件。
- 支持另存、重命名、增删和恢复预设；切换不会改写当前批次。局域网预设独立保存，初始参数与 medium 相同。
- 分引擎控制图片差分或资源去重，可与媒体转码分别选择。新增 BlueBox 图像分类入口（Ctrl+Shift+B）。
- 可为单款游戏切换或解除 NTFS/LZX，支持只处理静态资源。体积快照跨会话保留，切换选中项时刷新逻辑体积、实际占用和比例；修复菜单关闭时的控件释放异常。

### 游戏兼容与处理
- **RPG Maker**：MV/MZ 的 MTool 启动版导出增加 Android NodeWeb 适配，更新 PNG 解析及差分组件检查。缺少标准项目配置时保留无法处理的封装音频并提示。RGSS 与 MV/MZ 均接入独立差分开关。
- **Unity**：普通压缩并行处理外部资源包，优化 LZ4HC 阶段；收益随游戏和磁盘而异。
- **Godot（实验）**：支持标准 PCK v3/v4 的入库、去重、校验和回封（含符合布局要求的内嵌 EXE，可排除同级工程目录）。加密目录/逐文件加密（AES-256-CFB）的独立、嵌入 EXE、PE section 与 ELF PCK 可解包与校验；`findkey` 通过目录/文件 MD5 与边界校验提取密钥（不写入真实密钥）；独立加密 PCK 支持按原加密布局 `repack-encrypted` 回封并逐项复核，嵌入包仍只读。按版本与包型提供 CTEX、WebP、BCn、配音及视频处理。修复独立 PCK 缺少同名 EXE 时无法执行普通去重的问题。移除全关键帧选项，保留 Theora 帧间和 AV1。具体媒体能力受引擎和加载库版本限制。
- **Kirikiri（实验）**：标准 XP3 与外置媒体增加独立音频、视频转码选项，默认关闭；加强条目检查与回封验证。受保护/加密 XP3 由内置蓝匣 XP3 核心（bluebox/dctool-bluebox.exe）静态解密后逐项提取：原始 XP3 只读，导出资源经 SHA-256 校验，解包后按标准 XP3 回封；未收录的 Hxv4 变体返回 profile-unverified，需完整蓝匣桌面端加密沙箱。
- 仅描述本包随附功能。包内已包含受保护 XP3 解密核心（BlueBox XP3-only）、Godot PCK 密钥提取与加密包解包/回封；完整 BlueBox 桌面端与多引擎 CLI 不随包分发，可用 --bluebox-backend 接入外部完整版 1.2.5（capabilities/scan/decode/extract）。Godot 和 Kirikiri 请先用少量副本测试，检查启动、存读档和媒体播放后再批量使用。

### 便携组件与修订
- **蓝匣便携组件**：集成 [rsh-cyber/BlueBox](https://github.com/rsh-cyber/BlueBox) [v1.2.5](https://github.com/rsh-cyber/BlueBox/tree/v1.2.5) 的源码：标准格式组件（NScripter SAR/NSA/NS2 扫描与提取、TLG5/6 转 PNG、PNG 检查、zlib 解压）保留在 native/BlueBox.Imaging；受保护/加密 XP3 的静态解密核心裁剪为 XP3-only（41 个 C# 文件 + 5 个配置资源，native/BlueBox.Xp3），由 release.py 用 .NET 10 发布为自包含单文件 bluebox/dctool-bluebox.exe。图像分类快捷键仍为 Ctrl+Shift+B。详见包内 bluebox/README.txt。
- **范围**：包内不含完整蓝匣桌面端、WPF、加密沙箱共解、语义/翻译模型与完整多引擎 CLI；多引擎提取/解码通过可选的 --bluebox-backend 适配器调用外部完整 BlueBox 1.2.5 CLI（环境变量 DCTOOL_BLUEBOX_CLI、bluebox/full/bluebox-cli.exe 或 bluebox/backend.local.json），支持 capabilities/scan/decode/extract，不接管原生队列与回封。详见包内 bluebox/BACKEND.md。
- **Unity**：恢复 Unity-DiffCut.cmd 拖放入口，可选择 LZ4HC、LZMA、还原或按需运行；修正独立入口未显式传入差分选项的问题。按需运行仍需要 WinFsp。
- **Godot**：补上 Theora 帧间编码器，保留独立 FFmpeg/FFprobe 探测与复核。增加组件清单、来源、许可证和升级检查。
- **更新**：修正可选助手 DLL 下载地址，完整更新会校验新增程序项。程序内检查更新后，确认安装才会替换本机程序。

### 安装
需要 Windows x64 和 .NET Framework 4.8。兼容的旧版客户端可检查正式通道并在确认后安装更新。等待任务结束并从托盘彻底退出旧版，备份后将完整 ZIP 解压到可写目录，运行 Diffcut Tool.exe。保留原 game、runtime、diffcut-paths.json 及存档。包内不含游戏、存档、ADB 或 NW.js；部分媒体处理另需 FFmpeg。助手 DLL 为可选附件。
