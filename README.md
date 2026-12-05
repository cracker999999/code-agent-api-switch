# APISwitch

用于可视化管理 **Codex**、**Claude Code** 和 **Grok Build** 的 API 供应商，并支持一键切换激活配置。  
当前仓库包含两套前端：

- 新版：`src/UI`（Avalonia，跨平台）
- 旧版：`src/WPF`（WPF/WinForms，仅 Windows）

## 功能与界面

### 供应商管理

- 供应商管理：按工具类型（Codex / Claude Code / Grok）分别管理供应商，激活状态与排序按分类隔离；支持搜索、备注、拖拽排序及配置快速复制/粘贴
- 供应商连通性测试：按工具类型及所选适配协议发送请求；支持全局默认测试模型和供应商级覆盖

![供应商管理](docs/screenshots/providers.png)

### 编辑供应商与协议适配

为 Codex 或 Claude Code 供应商启用“Chat 适配”或“Gemini 适配”后，APISwitch 会把客户端请求转换为上游对应协议，并把响应转换回客户端原生格式。两种适配不能同时启用。

![编辑供应商](docs/screenshots/provider-edit.png)

- Chat 适配：对接上游 `/chat/completions`
- Gemini 适配：对接上游 `generateContent` / `streamGenerateContent`；支持按供应商开启“非流式请求”和“替换系统提示词”，两项默认关闭
- Codex 本地代理地址固定为 `http://127.0.0.1:24821`，接收 Responses API 请求
- Claude Code 本地代理地址固定为 `http://127.0.0.1:24822`，接收 Messages API 请求
- 代理支持非流式和 SSE 流式响应，以及文本、图片和客户端工具调用转换

当前 Codex 的 Gemini 适配支持 HTTP Responses 和完整 `input` 历史，不支持 WebSocket、`previous_response_id`、内置 `web_search` 和远程压缩。

#### 配置写入与备份

激活供应商时写入对应工具的配置，覆盖已有配置文件前自动生成 `.bak` 备份。

- Codex：读取 `~/.codex/config.toml` 顶层的 `model_provider`，更新对应 `[model_providers.<名称>]` 段下的 `base_url`，并写入 `~/.codex/auth.json` 的 `OPENAI_API_KEY`
- Claude Code：写入 `~/.claude/settings.json` 的 `env.ANTHROPIC_AUTH_TOKEN` 与 `env.ANTHROPIC_BASE_URL`
- Grok Build：写入 `~/.grok/config.toml` 的 `endpoints.models_base_url`、`endpoints.xai_api_base_url`，以及 `model."grok-4.5".api_key`、`model."grok-4.6".api_key`

### 会话管理

扫描并管理 Codex / Claude / Grok 会话，支持按项目分组、搜索、查看详情、恢复和删除；Codex 另支持父子会话树及清洗，清洗时保留独立备份。会话删除目前支持 Windows 回收站和 macOS 废纸篓，Linux 暂不支持该操作。

![会话管理](docs/screenshots/sessions.png)

### Prompt 收藏夹

支持新增、编辑、删除和一键复制常用提示词。

![Prompt 收藏夹](docs/screenshots/prompts.png)

### 模型查询

输入模型 ID 或片段，按每批最多 10 个并发查询所有分类下的供应商并列出包含该内容的匹配项（忽略大小写）；支持查看失败详情和停止查询。

![模型查询](docs/screenshots/models.png)

### 设置

可分别为三类工具配置默认测试模型、端点路径、Prompt 与客户端版本，并打开对应配置目录。

![设置](docs/screenshots/settings.png)

## 技术栈

- .NET 8
- 新版 UI：Avalonia 11（`net8.0`）
- 旧版 UI：WPF/WinForms（`net8.0-windows`）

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

需要 .NET 8 SDK，构建和运行时会自动还原依赖。

新版 Avalonia（Windows / macOS / Linux）：

```pwsh
dotnet build src/UI/UI.csproj
dotnet run --project src/UI/UI.csproj
```

Windows 下构建完整解决方案并运行旧版 WPF：

```pwsh
dotnet build APISwitch.sln
dotnet run --project src/WPF/WPF.csproj
```

回归自检命令及覆盖范围见 [代理自检说明](tests/APISwitch.ProxyTests/README.md) 和 [会话界面自检说明](tests/APISwitch.Tests/README.md)。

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
- Windows 非自包含发布需要目标机安装 .NET 8 运行时；WPF 版需要 .NET 8 Desktop Runtime。

## PublishSingleFile 说明

- `PublishSingleFile=true`：输出以单个 `APISwitch.exe` 为主，便于分发
- WPF 项目已默认启用；Avalonia Windows CI 发布通过命令行参数启用
- 如需多文件发布，显式设置 `-p:PublishSingleFile=false`，部署时整体拷贝输出目录

## 配置文件路径

- `~/.APISwitch/apiswitch.db`

## 说明

- Codex 配置还需包含有效的顶层 `model_provider` 及对应的 `[model_providers.<名称>]` 段；缺失时会报错。
