# APISwitch

APISwitch 用于可视化管理 **Codex**、**Claude Code** 和 **Grok Build** 的 API 供应商，并支持一键切换激活配置。  
当前仓库包含两套前端：

- 新版：`src/UI`（Avalonia，跨平台）
- 旧版：`src/WPF`（WPF/WinForms，仅 Windows）
- 共享核心：`src/Core`

## 界面预览

以下为「晴空冰川」主题的网页预览截图。

![供应商管理](docs/screenshots/providers.png)

![编辑供应商](docs/screenshots/provider-edit.png)

![会话管理](docs/screenshots/sessions.png)

![Prompt 收藏夹](docs/screenshots/prompts.png)

![模型查询](docs/screenshots/models.png)

![设置](docs/screenshots/settings.png)

## 功能说明

- 单窗工作台：侧栏切换线路、会话、Prompt、模型和设置；顶部展示三类工具的当前线路，已启用的供应商置顶展示，新增和编辑在窗内抽屉完成
- 供应商管理：按工具类型（Codex / Claude Code / Grok）分别管理供应商，激活状态与排序按分类隔离；支持搜索、备注、拖拽排序及配置快速复制/粘贴
- 数据持久化：使用 SQLite 存储供应商名称、BaseUrl、ApiKey、备注、测试模型、适配选项、激活状态、排序与测试状态，并保存全局设置和 Prompt 收藏夹
- 供应商连通性测试：卡片支持“测试”按钮，按工具类型及所选适配协议发送请求；支持全局默认测试模型和供应商级覆盖
- 模型查询：点击侧栏“模型”，输入模型 ID 或片段，按每批最多 10 个并发查询所有分类下的供应商并列出包含该内容的匹配项（忽略大小写）；支持查看失败详情和停止查询
- 测试状态：供应商卡片显示“正常”“失败”或“未测”徽章，状态持久化到数据库
- 配置写入：
  - Codex：读取 `~/.codex/config.toml` 顶层的 `model_provider`，更新对应 `[model_providers.<名称>]` 段下的 `base_url`，并写入 `~/.codex/auth.json` 的 `OPENAI_API_KEY`
  - Claude Code：写入 `~/.claude/settings.json` 的 `env.ANTHROPIC_AUTH_TOKEN` 与 `env.ANTHROPIC_BASE_URL`
  - Grok Build：写入 `~/.grok/config.toml` 的 `endpoints.models_base_url`、`endpoints.xai_api_base_url`，以及 `model."grok-4.5".api_key`、`model."grok-4.6".api_key`
- 会话管理：扫描并管理 Codex / Claude / Grok 会话，支持按项目分组、搜索、查看详情、恢复和删除；Codex 另支持父子会话树及清洗，清洗时保留独立备份
- Prompt 收藏夹：支持新增、编辑、删除和一键复制常用提示词
- 设置页：可分别为三类工具配置默认测试模型、端点路径、Prompt 与客户端版本，并打开对应配置目录
- 自动备份：覆盖已有配置文件前自动生成 `.bak` 备份
- 系统托盘：托盘可用时，关闭窗口后隐藏到托盘；支持托盘菜单显示主窗口与退出，托盘提示展示三类工具当前激活的供应商

### API 协议适配

在 Codex 或 Claude Code 供应商编辑抽屉中选择“Chat 适配”或“Gemini 适配”后，APISwitch 会把客户端请求转换为上游对应协议，并把响应转换回客户端原生格式。两种适配不能同时启用。

- Chat 适配：对接上游 `/chat/completions`
- Gemini 适配：对接上游 `generateContent` / `streamGenerateContent`；支持按供应商开启“非流式请求”和“替换系统提示词”，两项默认关闭
- Codex 本地代理地址固定为 `http://127.0.0.1:24821`，接收 Responses API 请求
- Claude Code 本地代理地址固定为 `http://127.0.0.1:24822`，接收 Messages API 请求
- 只有当前激活且启用适配的供应商会启动对应代理并写入客户端配置
- 多个供应商可以保存勾选状态，但每类客户端只复用一个本地代理
- 代理支持非流式和 SSE 流式响应，以及文本、图片和客户端工具调用转换

Codex 使用 Gemini 适配时，需要在 Codex 中选择实际的 Gemini 模型；供应商的“测试模型”只用于连通性测试。当前 Codex 的 Gemini 适配支持 HTTP Responses 和完整 `input` 历史，不支持 WebSocket、`previous_response_id`、内置 `web_search` 和远程压缩。

## 技术栈

- .NET 8
- 新版 UI：Avalonia 11（`net8.0`）
- 旧版 UI：WPF/WinForms（`net8.0-windows`）
- Core：`Microsoft.Data.Sqlite`

## 项目结构

```text
src/
  Core/                  # 共享业务与数据访问
  UI/                    # 新版 Avalonia 前端（跨平台）
  WPF/                   # 旧版 WPF 前端（Windows）
tests/
  APISwitch.Tests/       # 会话与界面回归自检（Windows）
  APISwitch.ProxyTests/  # 代理与协议适配回归自检
docs/screenshots/       # README 界面预览图
```

## 构建与运行

### 日常构建

需要 .NET 8 SDK。Windows 下构建完整解决方案（包含 WPF，SDK 会按需还原 NuGet 包）：

```powershell
dotnet build APISwitch.sln
```

macOS / Linux 构建跨平台前端：

```pwsh
dotnet build src/UI/UI.csproj
```

### 显式还原后再构建

首次克隆、清理 `obj`/`bin`、换机，或需要使用 `--no-restore` 时，**必须先还原**：

以下为 Windows 完整解决方案示例；macOS / Linux 请将命令中的 `APISwitch.sln` 替换为 `src/UI/UI.csproj`。

```powershell
dotnet restore APISwitch.sln
dotnet build APISwitch.sln --no-restore
```

不要跳过还原直接执行 `dotnet build ... --no-restore`。否则常见失败：

| 错误 | 含义 |
|------|------|
| `NETSDK1004` 找不到 `project.assets.json` | 该项目从未成功还原（例如 `src/WPF`） |
| `NU1101` 找不到 Avalonia / Microsoft.Data.Sqlite 等包 | 上次还原失败，留下了残缺的 assets |
| `NU1801` 无法加载 `https://api.nuget.org/v3/index.json` | 访问 nuget.org 失败（代理/防火墙/DNS）；源通后再 `dotnet restore` |

说明：`NU1101` 在 `NU1801` 之后出现时，多半是源不可达导致的误报，不是包不存在。网络恢复后重新 `dotnet restore APISwitch.sln` 即可。

### 运行

新版（推荐）：

```powershell
dotnet run --project src/UI/UI.csproj
```

旧版（仅 Windows）：

```powershell
dotnet run --project src/WPF/WPF.csproj
```

### 回归自检

代理与协议适配自检：

```pwsh
dotnet run --project tests/APISwitch.ProxyTests
```

Windows 上分别运行 WPF 和 Avalonia 会话界面自检：

```pwsh
dotnet run --project tests/APISwitch.Tests -c Release
dotnet run --project tests/APISwitch.Tests -c Release -p:SessionUi=Avalonia
```

覆盖范围及内存测量方式见 [代理自检说明](tests/APISwitch.ProxyTests/README.md) 和 [会话界面自检说明](tests/APISwitch.Tests/README.md)。

## 发布

新版 Avalonia 发布以 CI 为准

- 工作流：`.github/workflows/publish-cross-platform.yml`
- 触发方式：推送分支，或在 GitHub Actions 页面手动运行 `Publish Cross Platform`
- macOS：发布 `osx-x64` 自包含，打包为 `.app` 并生成 `.dmg`（含 Applications 快捷方式，可拖拽安装）
- Windows：发布 `win-x64` 单文件、非自包含，并打 zip
- 产物：workflow artifact 与 GitHub Release 附件

旧版 UI（WPF）如需本地发布：

```bat
repack.bat
```

- WPF 程序以管理员权限运行；打包时请右键以管理员身份运行 `repack.bat`，或先从系统托盘退出 APISwitch。
- 项目：`src\WPF\WPF.csproj`
- 输出：`.\Release\APISwitch.exe`
- 参数：`win-x64`、单文件、`--self-contained false`

## PublishSingleFile 说明

- `PublishSingleFile=true`：输出以单个 `APISwitch.exe` 为主，便于分发
- WPF 项目已默认启用；Avalonia Windows CI 发布通过命令行参数启用
- 如需多文件发布，显式设置 `-p:PublishSingleFile=false`，部署时整体拷贝输出目录

## JSON 序列化约束

当前 CI 发布显式设置 `PublishTrimmed=false`，未启用 Native AOT。若改为裁剪或 AOT 发布，默认反射序列化可能被禁用，需要检查以下兼容性要求：

- 不要在 `src/UI` 或 `src/Core` 的 Avalonia 运行路径中使用依赖默认反射的 `JsonSerializer.Serialize(obj)`、`JsonSerializer.Deserialize<T>(json)`、无参 `JsonNode.ToJsonString()`。
- 优先使用 `JsonSerializerContext` 源生成，并显式传入 `JsonTypeInfo` 或 `JsonSerializerContext.Default.Options`。
- `JsonNode` / `JsonObject` 生成字符串时，也必须传入包含相关值类型的源生成 options，例如字符串、布尔值、整数等。
- 否则裁剪/AOT 环境可能出现 `EmptyJsonTypeInfoResolver` 元数据缺失异常。

## 配置文件路径

- Codex: `~/.codex/config.toml`, `~/.codex/auth.json`；会话：`~/.codex/sessions`
- Claude Code: `~/.claude/settings.json`；会话：`~/.claude/projects`
- Grok Build: `~/.grok/config.toml`；会话：`~/.grok/sessions`
- APISwitch 数据库: `~/.APISwitch/apiswitch.db`

## 说明

- 若激活 Codex 供应商时缺少 `config.toml`，应用会提示“请先安装 Codex”，且不会创建该文件。
- Codex 配置还需包含有效的顶层 `model_provider` 及对应的 `[model_providers.<名称>]` 段；缺失时会报错。
- `auth.json`、`settings.json` 与 Grok 的 `config.toml` 在不存在时会自动创建（写入前会创建父目录）。
- 修改供应商的 BaseUrl、ApiKey 或适配选项后，测试状态重置为“未测”；只修改名称、备注或测试模型不会重置状态。
- Grok 默认测试模型为 `grok-4.6`，测试请求对齐 grok-shell 的 Responses API；可在设置页或供应商级 TestModel 覆盖。
- 会话删除目前支持 Windows 回收站和 macOS 废纸篓，Linux 暂不支持该操作。
- Windows 非自包含发布需要目标机安装 .NET 8 运行时；WPF 版需要 .NET 8 Desktop Runtime。
