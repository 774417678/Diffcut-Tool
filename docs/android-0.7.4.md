## Android 0.7.4 · ARM64 测试版

相对 [0.7.3](android-0.7.3.md)，本次合并 Android PR #5 和 #6。

- 支持从 DCP 包读取游戏资源，需配套有效的 dcp-key.txt。同目录换包后重新加载缓存，拒绝损坏的索引、越界和超限资源。
- 游戏内「☰ → 修改工具」可设置自动存档间隔、保留数量和载入快照。默认每 5 分钟保存一次，保留 20 份，文件位于游戏目录的 DTAutoSave，不占用原游戏存档槽。
- 自动存档按 UTF-8 字节限制写入 16 MiB、读取 32 MiB。修复 Gecko 请求上限偏低的问题；修改时间相同时按文件名降序排列和清理。

[下载 Android 0.7.4](https://github.com/774417678/Diffcut-Tool/releases/tag/android-v0.7.4)
