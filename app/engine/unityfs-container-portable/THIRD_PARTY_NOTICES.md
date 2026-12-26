# 第三方依赖与协议声明

本仓库源码使用 MIT（见 `LICENSE`）。发布包（Release 里的便携环境）额外包含下列第三方组件，
各自仍受其原始协议约束。完整协议原文见 `licenses/`。

## 运行环境

| 组件 | 版本 | 协议 | 说明 |
|---|---|---|---|
| CPython | 3.12.16（python-build-standalone） | PSF-2.0 | `licenses/CPython-PSF.txt` |

## Python 依赖

| 组件 | 版本 | 协议 |
|---|---|---|
| UnityPy | 1.25.3 | MIT |
| texture2ddecoder | 1.0.6 | MIT |
| etcpak | 0.9.15 | MIT |
| astc-encoder-py | 0.1.12 | MIT |
| brotli | 1.2.1 | MIT |
| attrs | 26.1.0 | MIT |
| tpk_ar | 0.2.4 | MIT |
| lz4 | 4.4.5 | BSD-3-Clause |
| numpy | 2.3.5 | BSD-3-Clause |
| fsspec | 2026.9.0 | BSD-3-Clause |
| archspec | 0.2.8 | Apache-2.0 OR MIT |
| Pillow | 12.0.0 | MIT-CMU（HPND 变体） |

## Crunch 编码器

`crunch_x64.exe` 是可选的 Crunch 模式使用的编码器，来自
[Unity-Technologies/crunch](https://github.com/Unity-Technologies/crunch)（`unity` 分支）。

> crunch/crnlib uses the ZLIB license
> Copyright (c) 2010-2016 Richard Geldreich, Jr. and Binomial LLC

Zlib 协议要求保留版权声明、不得声称原创、修改版必须标注。本项目**未修改**该二进制，
仅随发布包原样分发（`crunch/crunch_x64.exe`），协议原文见 `licenses/crunch-Zlib.txt`。

已验证的二进制校验值：

```
SHA-256  8ae949bfc3e3e4a1717dca8845ce8ed480638de68cbf1d7cbe912e99e35ce06f
```

## 刻意排除的组件

UnityPy 默认会安装 `fmod_toolkit` / `pyfmodex`。它们捆绑了 **FMOD 的私有库 `fmod.dll`**
（Firelight Technologies，授权不允许随意外再分发），而本工具只处理纹理与序列化数据，
不需要音频解码。发布包已卸载这两个包，并在便携环境里验证过 UnityPy 仍可正常解析资源。

## 再分发注意

- 若你要二次分发本项目的发布包，请保留 `licenses/` 与 `crunch/crunch_x64.exe` 旁的协议文件。
- 不是本项目的东西（游戏本体素材、Unity 运行时 DLL 等）**不包含**在任何发布物里。

## Unity 只读挂载的可选原生依赖

- liblzma 5.6.4（XZ Utils），0BSD，https://tukaani.org/xz/
- liblz4 1.9.4，BSD-2-Clause，https://github.com/lz4/lz4
- WinFsp 由用户在系统中安装，宿主通过其 .NET 接口读取资源。

```
 *  Copyright (C) 2011-2020, Yann Collet.

   BSD 2-Clause License (http://www.opensource.org/licenses/bsd-license.php)

   Redistribution and use in source and binary forms, with or without
   modification, are permitted provided that the following conditions are
   met:

       * Redistributions of source code must retain the above copyright
   notice, this list of conditions and the following disclaimer.
       * Redistributions in binary form must reproduce the above
   copyright notice, this list of conditions and the following disclaimer
   in the documentation and/or other materials provided with the
   distribution.

   THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
   "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
   LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
   A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
   OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
   SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
   LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
   DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
   THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
   (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
   OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
