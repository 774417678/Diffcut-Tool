# Diffcut Tool · Android 0.3.1 测试版

默认横屏，左侧选游戏、右侧启动或编辑按键，目录授权与重新扫描位于顶部。支持 Android 8.0 起的系统 WebView，建议使用近期版本。这里是独立的 Android Studio 工程，不附带游戏、RPG Maker 引擎或 NW.js。应用没有联网权限和全盘存储权限。

1. 在内部存储根目录建立 `DiffcutTool`，在应用点「授权游戏目录」并选择它。首次授权可创建 `game`，也可手动创建并直接授权 `game`。只保留读取权限；不需要 root。
2. 把可信且有使用权的游戏按以下结构放入 `/storage/emulated/0/DiffcutTool/game/`。每款游戏一个文件夹，不加 MV/MZ 层。启动时自动扫描，复制新游戏后可点「重新扫描」。程序只读游戏，不会自动移动旧目录。

```text
DiffcutTool/
└─ game/
   ├─ 游戏一/www/index.html
   ├─ 游戏二/index.html
   └─ 游戏三-Delta/
      ├─ diffcut-translation.json
      └─ www/index.html
```

3. 网页根需要 `index.html`、`data/System.json` 以及 `js/rpg_core.js` 或 `js/rmmz_core.js`。横屏触控，方向键移动，A 确认、B 取消、Shift 加速，右上角菜单切换按键或离开。离开前先在游戏内保存。
4. 游戏来源以目录路径区分，存档使用引擎网页模式的 localStorage / IndexedDB，而非 PC save。按键配置和存档保留在应用数据内。旧版快捷方式可展开；换目录或改名不会自动迁移存档。清数据、卸载或清理网页存储可能丢失存档。

## Windows 副本兼容范围

请选择原版或「独立运行版」。Windows 2.4.1 起的「DCTool 版」依赖桌面启动器，不适用于本测试版。

支持带 `js/cgt-index.json`、包含 `prefix` 的 v2 索引。每帧解码后的 RGBA 上限 16 MiB，索引上限 8 MiB / 40,000 项。按需还原并校验，不把原图写回游戏目录。MV + PIXI 4 超大图集可按当前小帧上传。已挂载 `js/cgt-mtool.js` 的副本会读取游戏文件夹中的 `diffcut-translation.json`（最大 32 MiB），有 `diffcut-translation.off` 时停用。译表仅影响显示。

不提供通用 Node / DLL 支持。已识别的桌面 Text2Frame 事件编写插件在移动端跳过，不执行磁盘写入。联网、PC 存档转换、旧差分索引和译表管理不在本版支持范围。

移动端只读取已生成的 RPG 差分，不生成压缩副本，不打包或运行 Unity 游戏。

## 自定义虚拟按键

游戏详情「虚拟按键」或游戏内「☰ → 编辑按键 · 导入 / 导出」进入横屏编辑器。拖动位置，轻点编辑，重叠时使用控件列表；工具栏在窄屏可横向滑动。点击保存才应用到本游戏；取消丢弃草稿，导出保存当前草稿，不修改原文件。属性可设置名称、说明、按下与松开的振动（取决于硬件）。导入后先核对数量并选择使用布局。

支持 UTF-8 JSON、最多 256 KiB / 64 个控件，根对象 `elements` 中可放 `button` 和 `stick`。`x/y` 为屏幕中心比例，`scale` 为 0.25–4，`alpha` 为 0–1 背景不透明度。使用网页 keyCode，不是 Android 键码。摇杆 maps 依次设置上下左右，可调死区、四/八向、触点中心。只处理对应网页实际监听的键码，修改标签不会改变功能。保留右上角菜单位置，避免控件遮挡。

## 构建

Android Studio 打开本目录（AGP 8.7.3，Gradle 8.9，SDK 34）。Windows 无网络构建可用 `python android/build_debug.py`，需要标准调试密钥、JDK 17+（DIFFCUT_JDK）及 Android SDK 34/build-tools 34.0.0 和 37.0.0（D8；ANDROID_HOME）。产物在 `app/build`，仅供本地调试，非正式签名。独立脚本和 Gradle 使用相同 Java 源码、资源及清单。
