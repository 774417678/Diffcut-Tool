# DCTool · 蓝匣多引擎后端（协议 1）

这是可选的提取/解码接口，不改变现有游戏队列和内置 XP3 核心，也不提供新引擎回封。完整版独立安装，不随此启动器分发。按顺序查找：环境变量 `DCTOOL_BLUEBOX_CLI` 绝对路径、DCTool 下 `bluebox/full/bluebox-cli.exe`、`bluebox/backend.local.json` 的 `cli` 绝对路径。本机配置不要打入公开包。

## 调用

启动 `Diffcut Tool.exe --bluebox-backend`，标准输入写一行 UTF-8 JSON，读取标准输出的一行 JSON。每次启动只处理一个请求。DCTool 的 Python 组件也可导入 `rpg/bluebox_backend.py` 调用 `run(request)`。使用绝对路径，不接受透传命令或自定义可执行文件参数。

```jsonl
{"action":"capabilities"}
{"action":"scan","path":"D:/samples/game"}
{"action":"decode","path":"D:/samples/picture.tlg","dest":"D:/output/image","format":"auto"}
{"action":"extract","path":"D:/samples/game","dest":"D:/output/project"}
```

- `capabilities` 返回当前 CLI 版本、引擎与解码器清单。`scan` 在 `data.candidates` 中返回候选引擎，空列表不表示识别成功。
- `decode` 处理单文件，`format` 默认 `auto`，可指定 `zlib` 等受支持的格式，流解压可选 `expected_size`（字节）。核对 `data.outputs` 的文件长度、SHA-256，返回 `verifiedFiles`。
- `extract` 处理游戏目录，生成蓝匣项目而非原游戏目录镜像，不注册项目、不启用语义匹配或立绘合成。返回 `manifest`（assets.jsonl）、`records`、`rawFiles`，检查清单中的原始文件存在且在项目内；保留 `data.coverageSummary` 和缺口报告。绝对路径写入项目，勿随意移动。
- `dest` 是必须不存在的新目录，不能位于输入游戏目录内。失败时可能保留未完成的输出，检查后另选新目录重试。`timeout` 单位秒，1–86400，提取默认 3600，其余默认 300。
- 成功要求退出码 0 且 `ok=true`，读取 `data`；出错或仅部分完成时退出码 1，查看 `error`、`partial`、`warnings`、`data`。单个格式可读不代表整作都能提取。

PowerShell 7 自检（从 DCTool 根目录运行）：

```powershell
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$r = '{"action":"capabilities"}' | & '.\Diffcut Tool.exe' --bluebox-backend | ConvertFrom-Json
$r | Select-Object ok, version, backend
```
