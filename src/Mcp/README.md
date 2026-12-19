# VisionScript 本地 MCP 服务

在 AI 客户端中将 VisionScript 的 EXE 设为命令，将 `--mcp` 作为独立参数。服务通过标准输入输出通信，与桌面程序共用脚本和图片素材目录。

| 工具 | 用途 |
| --- | --- |
| `list_workspace` | 查看可用的脚本与图片 |
| `read_script` | 读取已有脚本 |
| `preview_image` | 预览图片素材 |
| `validate_script` | 在保存前检查步骤与参数 |
| `create_script` | 另存为新脚本 |

生成脚本后，在桌面程序中检查步骤和点击位置，再手动回放。有关配置和示例，请看 [MCP 接入说明](../../MCP接入说明.md)。
