DCTool BlueBox XP3 核心（1.2.5-dctool）
=====================================

来源：https://github.com/rsh-cyber/BlueBox（main/v1.2.5，MIT）
本目录只保留 DCTool 需要的 XP3 解密/提取部分，编译为单个自包含可执行文件：
  dctool-bluebox.exe  约 12.6 MiB（.NET 10，裁剪 + 单文件压缩）
未包含：桌面 WPF、其他引擎读取器、AVG 剧情/图像分类、语义/翻译模型、
ffmpeg/llama、引擎库网页、ONNX/Tokenizers、加密沙箱辅助程序 co-worker/co-trace/co-emu。
AVG 图像分类已由 DCTool 自己的 BlueBox.cs 实现，不依赖此程序。

DCTool 调用方式
---------------
- 解包受保护/加密 XP3 时，rpg/kirikiri.py 会调用 dctool-bluebox.exe：
    dctool-bluebox.exe probe   <file> [origin]
    dctool-bluebox.exe extract <file> <dest> [origin]
- 原始 XP3 只读；临时暂存和校验副本在完成后删除。
- 支持范围由内置 Xp3Classic / Xp3Modern / Xp3Cx / Xp3Neko 配置决定（含已收录
  Hxv4 参数）。未收录的 Hxv4 变体通常返回 profile-unverified；此类情况需要
  完整 BlueBox 桌面端的授权加密沙箱共解（完整发布保留在工作区 BlueBoxRelease/）。

从源码重建
----------
源码在 native/BlueBox.Xp3（仅 XP3 相关 41 个 C# 文件与 5 个配置资源）。
在仓库根目录运行：
  python release.py
release.py 会用 .NET SDK 10 执行 dotnet publish（win-x64、自包含、裁剪、单文件压缩），
把 dctool-bluebox.exe 放进 app/bluebox，并按其 SHA-256/字节数生成 app/bluebox/deploy.json。
生成的单文件 exe 自带运行时，分发时不需要安装 .NET。

手动检查
--------
  dctool-bluebox.exe probe   game\data.xp3
  dctool-bluebox.exe extract game\data.xp3 out\data 0
extract 会输出 JSON 清单（文件名、大小、SHA-256），并在目标目录写出资源。