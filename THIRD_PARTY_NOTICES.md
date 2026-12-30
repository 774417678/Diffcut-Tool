# 第三方版权和许可

Diffcut Tool 的非商业许可仅约束本项目原创部分。以下组件及上游衍生部分的版权归各自权利人，按各自许可条款分发。

| 组件 | 用途及许可 | 随附声明 |
| --- | --- | --- |
| [libdeflate 1.22](https://github.com/ebiggers/libdeflate/tree/v1.22) | 静态链接，用于 PNG 无损编码，MIT。 | `app/rpg/cgt-png/libdeflate-LICENSE.txt` |
| [libdeflate](https://github.com/ebiggers/libdeflate) | Windows 图片裁剪的可选 PNG 解压与差分压缩，MIT。 | `app/rpg/libdeflate-LICENSE.txt` |
| [pngjs](https://github.com/pngjs/pngjs) | RPG 图片的 PNG 编解码，MIT。Copyright (c) 2015 Luke Page & Original Contributors；基于 Copyright (c) 2012 Kuba Niegowski。 | `app/rpg/cgt-png/LICENSE` |
| [unityfs-container](https://github.com/774417678/unityfs-container) | UnityFS 打包器，MIT。Copyright (c) 2026 Cinene。DT 集成版 `pack.py` 增加独立输出路径等适配；该文件按上游 MIT 分发。 | `app/engine/unityfs-container-portable/LICENSE` |
| [CPython](https://www.python.org/) 及 Python 运行库依赖 | Windows 便携包所含组件；包括 NumPy、Pillow、lz4、UnityPy 等。 | `app/engine/unityfs-container-portable/THIRD_PARTY_NOTICES.md`、`licenses/`、以及便携 Python 目录中的许可和各包元数据 |
| [Crunch](https://github.com/Unity-Technologies/crunch)（`unity` 分支） | 可选 Crunch 重编码工具，原样分发，zlib 许可。 | `app/engine/unityfs-container-portable/crunch/license.txt`、`licenses/crunch-Zlib.txt` |

上表路径相对于源码仓库；便携包的布局省略 `app/` 前缀。保留原始许可、版权声明与随附第三方声明。便携包不分发游戏、游戏素材、存档、Unity/NW.js 游戏运行时或 FMOD 私有库。Windows 自带或单独安装的 .NET Framework 不随包再分发。

## 蓝匣 / BlueBox

[BlueBox](https://github.com/rsh-cyber/BlueBox) v1.2.5, commit 941d12324647a09634ec32a778517d0c06224a7d.
Copyright (c) 2026 rsh-cyber and BlueBox Contributors. MIT license: bluebox/LICENSE.txt.
This build adapts the TLG image reader (without desktop preview), PNG encoder,
NScripter archive reader, BurikoBits bit reader and Bzip2Payload in a separate
DCTool standard-format helper. The complete BlueBox product is not bundled.
The self-contained .NET 10 runtime license and notices are under bluebox/dotnet-*.

## FFmpeg • dedicated Theora encoder

tools/theora/ffmpeg.exe: FFmpeg 9.0.2 essentials build, unmodified executable from
imageio-ffmpeg (Gyan). Copyright the FFmpeg developers. GPL version 3, see
tools/theora/GPL-3.0.txt. [FFmpeg sources](https://ffmpeg.org/download.html)
· [Windows build information](https://www.gyan.dev/ffmpeg/builds/)
· [imageio-ffmpeg](https://github.com/imageio/imageio-ffmpeg).
This program is run as a separate process only for the inter-frame Theora mode.
