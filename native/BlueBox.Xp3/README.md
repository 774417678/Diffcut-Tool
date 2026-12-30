# DCTool BlueBox XP3-only 源码

从 BlueBox 1.2.5 源码（`src/BlueBox.Core`）裁剪而来，只保留 DCTool 受保护 XP3
处理路径需要的代码，编译为单个 `dctool-bluebox.exe`。

## 保留内容

- XP3 读取与解密核心：`Xp3Archive*.cs`、`Xp3Classic*`、`Xp3Modern*`、`Xp3Cx*`、
  `Xp3Hx*`、`Xp3Yuzu`、`Xp3VirtualBoxPackage`、`Xp3ClassicCompanions` 等。
- 载荷校验辅助：`Mapped*`、`AudioProof`、`Lz4Frame`、`KirikiriPbd*`、
  `Xp3HxNameResolver`、`Xp3HxPayload`、`Xp3HxIndex`。
- 内置配置资源：`Profiles/Xp3Classic.json`、`Xp3Modern.json`、`Xp3Cx.json`、
  `Xp3Neko.json`、`Cx204-2F9.bin`。
- 最小命令行入口：`Program.cs`，只提供 `probe` 与 `extract`。
- 兼容桩：`DctStubs.cs`（`SafeFiles` 路径校验、`DataJson` CP932、`ProjectOrganizer`
  路径检查、`TlgImage.HasSignature`、`KirikiriMedia.HasOpusHeader` 等）。
- `LegacyCompressionLzss.cs` 只保留 XP3 classic companions 需要的 LZSS。

## 移除内容

- 桌面 WPF 工程、其他游戏引擎读取器、AVG 剧情/图像分类（`AvgImageRoles`、
  `AvgScenario`、`AvgPack` 已由 DCTool 的 `BlueBox.cs` 实现）；
- 语义/翻译/ONNX/Tokenizers/NVorbis/Iced 相关代码；
- 更新/遥测/MCP/工具库/项目整理/媒体预览/任务系统；
- 加密沙箱辅助程序与 `skill/`（完整发布保留在工作区 `BlueBoxRelease/`）。

裁剪时只替换了这些边界：`PackageCoverage` 仅保留 `IsBootstrap` 与
`NameSampleLimit`，`ResourceSlice` 保留 XP3 所需字段，`Xp3Hxv4Compat` 仅保留
`Magic`，`TlgImage`/`KirikiriMedia` 仅保留 XP3 校验用到的签名判断。

## 构建

在上一级 `DCToolBlueBox` 目录运行：

```powershell
python deploy_bluebox.py
```

等价于：

```powershell
dotnet publish bluebox-src/DctCore.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishTrimmed=true -p:TrimMode=partial -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -o <输出目录>
```

需要 .NET SDK 10。裁剪产生的 IL2026 警告来自内置 JSON 配置的反序列化；项目已设置
`JsonSerializerIsReflectionEnabledByDefault=true`，输出改为 ASCII 转义的 JSON，
并通过真实 `scn.xp3` / `data.xp3` 验证。若继续裁剪配置类型，需要改为源生成 JSON。
