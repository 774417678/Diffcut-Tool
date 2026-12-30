## Windows 3.0.3 · x64 便携版

相对 [3.0.2](https://github.com/774417678/Diffcut-Tool/releases/tag/v3.0.2)，补齐此前未随包发布的完整外部 BlueBox 后端适配、Godot PCK 密钥提取与加密包处理、受保护/加密 XP3 静态解密。3.0.2 的局域网裁剪、双向传输、七档预设与游戏库更新全部保留。配套手机端仍为 [Android 0.7.3](https://github.com/774417678/Diffcut-Tool/releases/tag/android-0.7.3)。窗口显示 3.0.3demo，更新标签为 v3.0.3。

### 蓝匣完整多引擎后端（可选）
- `--bluebox-backend` 改为完整版适配器：capabilities / scan / decode / extract，调用外部安装的完整 BlueBox 1.2.5 CLI（`bluebox-cli.exe`），本机实测 25 个引擎、1288 个格式。完整 CLI 不随包分发。
- 查找顺序：环境变量 `DCTOOL_BLUEBOX_CLI` 绝对路径 → `bluebox/full/bluebox-cli.exe` → `bluebox/backend.local.json` 的 `cli`。只接受名为 bluebox-cli.exe 的可执行文件，不接受透传命令或自定义参数。
- 提取输出为蓝匣项目（assets.jsonl、bluebox.project.json）；适配器校验清单内原始文件存在、解码产物长度与 SHA-256。不接管原生队列与回封。

### Godot PCK 密钥提取与加密包
- 加密目录/逐文件加密（AES-256-CFB）PCK 支持 probe / list / verify / extract；独立 PCK、嵌入 EXE、PE section 与 ELF 内嵌包均可识别与只读提取。
- 新增 `findkey`：按目录与文件 MD5、边界与结构校验提取 32 字节密钥，不把真实密钥写入日志或文件。
- 独立加密 PCK 支持 `repack-encrypted`：保留原加密布局回封，允许按包内路径替换普通文件，回封后逐项复核；嵌入包仍只读。
- 视频回封在受保护包上同样走加密回封路径。

### 受保护/加密 XP3
- 新增 XP3-only 蓝匣核心 `bluebox/dctool-bluebox.exe`：从 native/BlueBox.Xp3 的 41 个 C# 文件与 5 个配置资源裁剪，.NET 10 自包含单文件，约 12.6 MiB。
- `kirikiri.py` 在本地严格读取器判定为受保护/非标准后，调用核心 probe / list / extract 静态解密并逐项导出；原始 XP3 只读，导出资源经 SHA-256 校验，再按标准 XP3 回封。
- 未收录的 Hxv4 变体返回 profile-unverified，提示需要完整蓝匣桌面端加密沙箱。

### 打包与许可
- release.py 新增 BlueBox.Xp3 的 dotnet publish 步骤并生成 bluebox/deploy.json；update.py 的便携清单加入 dctool-bluebox.exe、README.txt、deploy.json 与 licenses/。
- 第三方声明与包内 README 更新；licenses 文件改为 ASCII 文件名以通过完整更新包名称校验。
- 验收脚本 tests/check_portable_bluebox.py 改为按完整后端断言。

### 升级
- 支持从 v3.0.2 通过程序内检查更新安装完整包 `Diffcut-Tool-v3.0.3-Windows-x64.zip`。
- 旧版 2.8.1/2.8.4 更新器可识别 v3.0.3 并选到完整包；不提供增量包。
