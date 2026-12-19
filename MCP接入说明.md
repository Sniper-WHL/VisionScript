# VisionScript · 视觉脚本 MCP 接入说明

用自然语言告诉 AI 要找什么图、等多久、成功或失败后做什么。AI 编排并另存 JSON，你在 VisionScript · 视觉脚本里检查步骤，再决定是否回放。

## 第一次使用

需要 Windows 10 或 11、.NET Framework 4.8，以及能启动**本地 stdio MCP 服务**的 AI 客户端。无需安装 Python、Node.js 或另外配置此工具的 API 密钥。只接受远程服务网址的客户端无法直接使用这个版本。

1. 将 `VisionScript · 视觉脚本.exe` 放到自己可写的本地文件夹。双击程序，在主窗口右上角点 **AI 脚本 · MCP**。配置窗口和提示词已经内置。
2. 在 AI 客户端中添加本地 MCP 服务，名称填 `visionscript`，传输类型选 `stdio`。点 **复制程序路径** 填入命令栏，点 **复制参数** 把 `--mcp` 填入参数栏。若客户端使用配置文件，可从右上角选择 JSON 或 TOML，点 **复制配置**。程序不会代改客户端设置。
3. 保存后在客户端重新加载服务，或重启客户端。对 AI 说「请调用 visionscript 的 list_workspace，告诉我有哪些图片和脚本，先不创建文件。」看到两个空列表也表示连接成功。
4. 点 **打开图片素材**，放入图标截图，例如 `确认.png`、`成功.png`。也可在 VisionScript 中框选图片并保存为脚本，让 AI 复用其中的图片。纯按键脚本无需图片。
5. 点 **复制提示词**，把最后一行换成自己的需求，发送给 AI。
6. 点 **打开生成的脚本** 或主界面的 **打开脚本**，选择 `脚本` 文件夹里的新文件。点 **编辑步骤** 检查选点和分支，在主界面选择回放范围、循环次数和间隔。建议先试一轮。F9 可开始或停止。

同一个 EXE 支持两种启动方式。普通双击打开 VisionScript，客户端带 `--mcp` 参数启动时只提供脚本服务，不打开窗口、不注册回放快捷键。使用 AI 时可以关闭 VisionScript 窗口。移动程序后，请重新复制路径或配置。

**从旧版升级**时，在 AI 客户端里更新已有服务的命令，使用新版 EXE 的完整路径，参数填 `--mcp`，服务名建议改为 `visionscript`。旧脚本可以直接打开。

## 一段可以直接用的提示词

> 请用 visionscript MCP，先查看素材。最多等 5 秒找「确认.png」，如果找不到就结束本轮。找到后等 500 毫秒点中心。点击后 2 秒内看到「成功.png」才按住 Enter 80 毫秒，否则结束本轮。请先校验，另存为「确认流程.json」，告诉我执行顺序，不要回放。

修改已有脚本时可以这样说。

> 读取「确认流程.json」，只把第 1 步找图超时改成 8 秒，把第 2 步按住时间改为 120 毫秒。其他设置保持不变。校验后另存为「确认流程-v2.json」。

## 目录和权限

```text
VisionScript 目录
├─ VisionScript · 视觉脚本.exe    内置 VisionScript、接入助手和 MCP 服务
├─ 脚本\            读取和新建脚本
└─ 图片素材\        存放用于识图的图片
```

- 服务只处理这两个数据目录下的普通文件，不递归，不接受自定义路径或网址。找不到 `脚本` 目录时会在首次保存时创建。素材支持 PNG、JPG、JPEG、BMP、ICO，宽高各 8 至 4096 像素。建议截取有明显文字或图案的小区域，保持与回放时相同的缩放。
- AI 可列出文件名，读取步骤和图片尺寸，并通过 `preview_image` 取得指定图片的缩略图。工具本身不截屏、不联网。客户端可能把工具返回的内容发送给模型提供商，只放入愿意提供给 AI 的文件。
- 服务只能新建脚本。同名会拒绝保存，无法删除、覆盖、执行脚本或发送按键。脚本使用内嵌图片，生成完成后不依赖原图片文件。请勿把自己的工作目录直接打包发给别人，建议转发原始分享压缩包。
- 校验可以发现缺图、非法按键、越界选点和不存在的跳转等问题，并提示无限等待和向前跳转。它无法预知实际屏幕上会出现什么，也不保证所有分支都能结束。旧脚本中已停用的录制内容不会转入新脚本。

## 手动接入示例

下面假设解压到了 `D:\VisionScript`。以接入助手显示的路径为准。三种配置只选一种。客户端已有其他服务时，只合并 `visionscript` 这一项，保留其他配置。路径输入框使用单个反斜杠，JSON 字符串内使用双反斜杠。

**使用 mcpServers 的 JSON 客户端**

```json
{
  "mcpServers": {
    "visionscript": {
      "command": "D:\\VisionScript\\VisionScript · 视觉脚本.exe",
      "args": ["--mcp"]
    }
  }
}
```

**使用 servers 的 JSON 客户端**

```json
{
  "servers": {
    "visionscript": {
      "type": "stdio",
      "command": "D:\\VisionScript\\VisionScript · 视觉脚本.exe",
      "args": ["--mcp"]
    }
  }
}
```

**可选的 Codex TOML 配置**

```toml
[mcp_servers.visionscript]
command = "D:\\VisionScript\\VisionScript · 视觉脚本.exe"
args = ["--mcp"]
```

如需停用，在客户端管理页停用或删除 `visionscript`，也可以移除自己添加的相应配置。服务没有自启动项。

## V1.2 限定识图区域

在 `click` 或 `decision` 步骤中使用 `region`。当 `verify` 为 `appears` 时，用 `expectedRegion` 独立设置验证图的区域。默认使用全部范围。修改已有步骤时，将区域设为字符串 `"all"` 可以清除限制，省略该字段会保留原区域。

```json
{
  "steps": [
    {
      "type": "click", "image": "确认.png",
      "region": { "x": 200, "y": 150, "width": 480, "height": 320 },
      "missing": "timeout", "searchTimeoutMs": 5000,
      "verify": "appears", "expected": "成功.png",
      "expectedRegion": { "x": 400, "y": 150, "width": 600, "height": 300 }
    }
  ]
}
```

区域内的 x、y 是查找矩形的左上角，单位为像素。全局模式使用屏幕坐标，后台模式使用窗口内容区内的坐标。请区分步骤自身的 x、y，它们指定模板内的点击位置。生成脚本后在相应模式下用 **区域与测试** 检查效果。MCP 仅用于编排，无法启动测试、读取屏幕或日志，也无法执行调试或回放。

## 供 AI 和开发者参考

| 工具 | 功能 |
| --- | --- |
| `list_workspace` | 返回脚本和图片文件名。`includeKeys: true` 还会返回可用按键表。 |
| `read_script` | 按 `name` 读取步骤。`images` 中的引用可直接用于新步骤，保留原始图片尺寸。 |
| `preview_image` | 按 `image` 读取单张图片，返回原始尺寸及最长边不超过 512 像素的缩略图。 |
| `validate_script` | 接受完整 `steps` 或 `source` 加 `edits`，预览并校验，不写文件。 |
| `create_script` | 同样的参数加新文件名 `name`。再次校验、写入、读回检查，然后保存为新文件。 |

下面是第一个示例的 `create_script` 参数。校验时去掉 `name` 字段。这里的参数只传给 MCP，VisionScript 打开的是 MCP 生成的脚本文件。

```json
{
  "name": "确认流程.json",
  "steps": [
    {
      "type": "click", "image": "确认.png", "beforeClickMs": 500,
      "missing": "timeout", "searchTimeoutMs": 5000, "onTimeout": "end_round",
      "verify": "appears", "expected": "成功.png", "verifyTimeoutMs": 2000,
      "no": "end_round"
    },
    { "type": "key", "key": "Enter", "holdMs": 80, "requiresMatch": true }
  ]
}
```

只修改指定字段的示例。

```json
{
  "name": "确认流程-v2.json",
  "source": "确认流程.json",
  "edits": [
    { "step": 1, "set": { "searchTimeoutMs": 8000 } },
    { "step": 2, "set": { "holdMs": 120 } }
  ]
}
```

- 最多 256 步。时间单位为毫秒，步骤编号从 1 开始。`yes`、`no` 可设置为步骤编号或 `next`、`skip_next`、`end_round`、`stop`。找图超时分支 `onTimeout` 不支持 `skip_next`。重排、增删或改变步骤类型时，先读脚本，再提交完整 `steps` 并重新核对跳转编号。
- `click` 默认等待图标出现，找到后等 500 毫秒再点中心。可同时提供原图内的 `x` 和 `y`，左上角为 (0, 0)。`similarity` 默认 95，可填 85 至 100。`missing` 选 `wait` 一直等、`skip` 查一次或 `timeout` 限时等。限时默认 5000 毫秒，超时走 `onTimeout`。
- `verify` 选 `none` 不验证、`gone` 等原图消失或 `appears` 等 `expected` 图出现。`verifyTimeoutMs` 默认 2000，`retries` 是失败后额外重试次数，默认 0。点击成功走 `yes`，验证最终失败或直接跳过走 `no`。`decision` 只判断一次，找到走 `yes`，未找到走 `no`。
- `key` 每步一个键，`holdMs` 默认 60。`requiresMatch: true` 表示仅在上方最近的识图点击成功后按键。`waitMs` 表示成功执行或图片判断后的等待时间。F9、F12 为保留键。
- 图片可用文件名或 `read_script` 返回的引用，如 `script:1:确认流程.json` 或 `expected:1:确认流程.json`。修改时若更换图片而不指定坐标，将恢复中心点击。
- VisionScript 的循环次数、循环间隔和回放范围由主界面设置。它们不保存在脚本里。

程序使用 [MCP 标准输入输出传输](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/stdio)，支持 [版本协商](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning) 和 [较早版本的初始化握手](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle)。源码版内的 `src/Mcp` 存放服务和接入窗口，与主程序共用脚本模型。需要重新编译时，在源码目录中用 Windows PowerShell 运行 `.\build.ps1`。
