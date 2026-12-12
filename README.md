# Diffcut Tool

Diffcut Tool（DT）是一个 Windows 游戏库和独立副本生成工具。它给支持的 RPG Maker 游戏做无损图片差分，也能为符合条件的 Unity 桌面游戏重新打包松散资源。处理不修改原版游戏。

## 下载与使用

在 GitHub **Releases** 下载 Windows x64 便携包，完整解压到可写目录，运行 `Diffcut Tool.exe`。Python 和处理依赖已随包提供，无需另装 Python、Node.js 或 Unity 编辑器；Windows 需具备 .NET Framework 4.8。发行包不包含游戏、游戏引擎运行时或存档。

- 拖入游戏文件夹或游戏主程序 EXE 即可加入处理队列，点击「处理选中」或「处理全部」生成副本。只想完整复制时选「原样加入」。
- 游戏库实时读取工具同目录的 `game/`。直接把完整游戏文件夹放进去也能加入库；原版游戏仍可直接运行自己的 EXE。
- MV/MZ 差分副本保留本地 `save` 的原相对路径、文件字节和空目录；不会迁移 AppData 等系统用户目录中的存档。建议先验证副本的启动、读档和常用场景，再考虑清理原版。

## 当前兼容性（v2.0.1）

| 引擎 | 支持范围 |
| --- | --- |
| RPG Maker MV（Windows/NW.js） | 标准 `www/` 结构的游戏可生成原文件名图片差分，覆盖受支持的 `.png`、`.rpgmvp`。一些自定义加载方式或插件需逐游戏验证。 |
| RPG Maker MZ（Windows/NW.js） | 标准网页根结构的游戏可生成原文件名图片差分，覆盖受支持的 `.png`、`.png_`。不保证所有插件兼容。 |
| Unity（Windows 桌面） | 对符合 [unityfs-container](https://github.com/774417678/unityfs-container) 输入要求的松散 `_Data` 构建进行 UnityFS 重打包；默认 LZ4HC。可选 Crunch 会重编码纹理，有损。不是通用 Unity/Unity AssetBundle 压缩器。 |
| RPG Maker XP / VX Ace 及其他普通 Windows 游戏 | 可以原样入库并使用原 EXE 启动，不支持生成当前的 MV/MZ 图片差分。已存在且自带启动器的旧 RVF 副本保留启动路由。 |

## RPG 图片差分如何工作

1. **dHash 粗筛。** 图片按尺寸分组，在统一背景下计算 64 位 dHash，用汉明距离找候选，再比较抽样像素。相近的哈希并不等于图片相同或可压缩。
2. **Diffcut 差分。** 对候选图片和基准图计算 RGBA XOR，在整图与变化的 32×32 像素块之间比较实际压缩体积；仅采用能节省空间且可无损还原的差分。基准图保留原样，不形成多级依赖。差分仍放在原文件名下，不为 RPG 资源建立归档，也不使用 LZMA。
3. **运行时合并。** 游戏启动时加载中间层，通过索引识别受支持的 `Image.src`、异步 XHR、`fetch` 和部分 NW.js 文件读取。命中差分时读取基准图、逐像素合并并验证，再向引擎返回还原后的图像数据；未命中时按原方式读取。这保证受支持图片的像素还原，不承诺 PNG 的编码字节完全相同，也不覆盖引擎的全部原生 I/O。

Unity 路线独立于 RPG 差分，使用 [unityfs-container](https://github.com/774417678/unityfs-container) 将兼容的松散资源重新打入 `data.unity3d`。

## 后续更新方向

- **兼容外挂翻译。** 测试常见外挂翻译与文本补丁工具，优先解决加载顺序、文件拦截冲突和译文数据保留。当前尚未承诺通用兼容。
- **提高 Cut 准确率、缩小成品体积。** 优化相似图检索和基准选择，以实际差分字节数衡量收益，并继续验证还原后的像素一致性和运行开销。

## 从源代码构建

需要 Windows、.NET Framework 4.8 自带的 C# 编译器，以及装有 Pillow 的 Python。`python build.py` 编译 `app/Diffcut Tool.exe`。源码仓库不提交便携运行时二进制；如需运行自编译版，把本项目对应发行包中的 `engine/unityfs-container-portable/python/`（以及可选的 `crunch/`）放到 `app/engine/unityfs-container-portable/` 下。运行时仍使用本仓库的 `pack.py`。只运行成品时直接使用 Releases 的便携包。

## 许可与版权

**DT 原创部分源码可见，仅限非商业用途，禁止商用。** 详见 [项目许可](LICENSE)。这不是 OSI 意义上的开源许可。第三方组件仍按各自原始许可分发，不受 DT 的非商业条款限制；见 [第三方声明](THIRD_PARTY_NOTICES.md)。游戏、引擎和商标归各自权利人；请只处理有权处理的游戏和素材。
