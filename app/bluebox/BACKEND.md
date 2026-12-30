# BlueBox.Standard · DCTool 便携组件

上游：[蓝匣 BlueBox](https://github.com/rsh-cyber/BlueBox) · [v1.2.5 源码](https://github.com/rsh-cyber/BlueBox/tree/941d12324647a09634ec32a778517d0c06224a7d/src/BlueBox.Core) · MIT，见 LICENSE.txt。

此组件从上游标准格式源文件独立构建，不需要 BlueBox 桌面版、环境变量或本机配置。不是完整 CLI，不收集游戏信息，不启用网络服务。后端是命令行接口，不接管游戏库队列。

在 DCTool 根目录运行 Diffcut Tool.exe --bluebox-backend，每次从标准输入读取一行 UTF-8 JSON，标准输出返回一行 JSON。退出码 0 且 ok=true 表示成功。示例：

~~~jsonl
{"action":"capabilities"}
{"action":"scan","path":"D:/Samples/Game"}
{"action":"decode","path":"D:/Samples/Image.tlg","dest":"D:/Output/Preview"}
{"action":"extract","path":"D:/Samples/Game","dest":"D:/Output/Project"}
~~~

- 使用本地绝对路径。目标的父目录必须已存在，目标目录必须不存在，并位于输入目录外。遇到坏包、路径冲突或超出限制时，不发布部分结果。
- scan 和 extract 仅处理输入目录顶层标准 SAR、NSA、NS2 归档。输出为资源目录和 assets.jsonl（相对路径、原始输出路径、长度和 SHA-256）。不复制散文件，不判断游戏是否能启动。
- decode 支持 auto、png、tlg、tlg5、tlg6、zlib；可指定 expected_size。单文件输入及 zlib 输出上限 64 MiB，图片上限 16,777,216 像素。归档输出上限 2 GiB、100,000 个文件。
- 受保护、非标准封包不在本组件范围内。
