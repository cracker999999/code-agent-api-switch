# config-writer Specification

## Purpose
TBD - created by archiving change apiswitch-desktop-app. Update Purpose after archive.
## Requirements
### Requirement: Codex 配置写入
系统 SHALL 在激活 Codex 供应商时写入两个配置文件：config.toml 和 auth.json。

#### Scenario: 写入 config.toml 的 base_url
- **WHEN** 用户激活一个 Codex 供应商
- **THEN** 系统读取 `%USERPROFILE%\.codex\config.toml` 的顶层 `model_provider` 字符串，定位对应的 `[model_providers.<model_provider>]` 段并更新或补上 `base_url`
- **AND** 保留其他供应商段、配置字段及注释，不修改 `model_provider`

#### Scenario: 自定义供应商段名
- **WHEN** 顶层配置为 `model_provider = "Custom"`，且存在 `[model_providers.Custom]` 段
- **THEN** 系统仅更新该段的 `base_url`，不修改 `[model_providers.OpenAI]` 等其他段

#### Scenario: 缺少顶层 model_provider
- **WHEN** config.toml 中未配置有效的顶层 `model_provider` 字符串，即使其他表中存在同名字段
- **THEN** 系统明确报错，不修改 config.toml 或 auth.json，不回退到固定的供应商段

#### Scenario: 对应供应商段不存在
- **WHEN** 顶层 `model_provider` 指定的供应商段不存在
- **THEN** 系统报错并显示缺失的段名，不自动创建该段，不修改 config.toml 或 auth.json

#### Scenario: 写入 auth.json 的 OPENAI_API_KEY
- **WHEN** 用户激活一个 Codex 供应商
- **THEN** 系统修改 `%USERPROFILE%\.codex\auth.json` 中的 `OPENAI_API_KEY` 字段并 JSON 序列化写回

#### Scenario: Codex 使用 Gemini Native 适配
- **WHEN** 用户激活已开启 Gemini Native 适配的 Codex 供应商
- **THEN** 系统将当前供应商段的 `base_url` 写为 `http://127.0.0.1:24821`，保留供应商 ApiKey 作为 `OPENAI_API_KEY`
- **AND** 不修改客户端模型选择，运行时模型来自 Responses 请求，测试模型仅用于连通测试

### Requirement: Claude Code 配置写入
系统 SHALL 在激活 Claude Code 供应商时写入 settings.json。

#### Scenario: 写入 settings.json
- **WHEN** 用户激活一个 Claude Code 供应商
- **THEN** 系统修改 `%USERPROFILE%\.claude\settings.json` 中的 `env.ANTHROPIC_AUTH_TOKEN` 和 `env.ANTHROPIC_BASE_URL`

#### Scenario: env 节点不存在
- **WHEN** settings.json 中不存在 `env` 节点
- **THEN** 系统 SHALL 自动创建 `env` 节点并写入对应字段

#### Scenario: Claude Code 使用 Chat Completions 适配
- **WHEN** 用户激活已开启 Chat Completions 适配的 Claude Code 供应商
- **THEN** 系统将 `env.ANTHROPIC_BASE_URL` 写为 `http://127.0.0.1:24822`，并保留供应商 ApiKey 作为 `env.ANTHROPIC_AUTH_TOKEN`

### Requirement: 写入前备份
系统 SHALL 在写入任何配置文件前先备份原文件。

#### Scenario: 备份原文件
- **WHEN** 系统即将写入配置文件
- **THEN** 系统先将原文件复制为 `.bak` 后缀的备份文件

### Requirement: config.toml 不存在时报错
当 config.toml 不存在时系统 SHALL 报错提示用户先安装 Codex，不自动创建。

#### Scenario: config.toml 不存在
- **WHEN** 用户激活 Codex 供应商但 config.toml 不存在
- **THEN** 系统显示错误提示"请先安装 Codex"，不写入任何文件

### Requirement: JSON 配置文件自动创建
auth.json 和 settings.json 不存在时系统 SHALL 自动创建。

#### Scenario: auth.json 不存在
- **WHEN** 用户激活 Codex 供应商但 auth.json 不存在
- **THEN** 系统自动创建 auth.json 并写入 OPENAI_API_KEY

#### Scenario: settings.json 不存在
- **WHEN** 用户激活 Claude Code 供应商但 settings.json 不存在
- **THEN** 系统自动创建 settings.json 并写入 env 节点

### Requirement: 配置路径动态获取
系统 SHALL 使用 `Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)` 动态获取用户目录，不硬编码用户名。

#### Scenario: 动态路径
- **WHEN** 系统需要读写配置文件
- **THEN** 使用运行时获取的用户目录拼接路径

### Requirement: Grok 配置写入
系统 SHALL 在激活 Grok 供应商时写入 Grok Build 的 `config.toml`。

#### Scenario: 写入 Grok config.toml
- **WHEN** 用户激活一个 ToolType=2（Grok）的供应商
- **THEN** 系统写入 `models_base_url`、`xai_api_base_url`、`api_key` 三个顶层 TOML 字段

#### Scenario: Grok 配置路径
- **WHEN** 系统需要定位 Grok 配置文件
- **THEN** 系统使用 `%USERPROFILE%\.grok\config.toml`

#### Scenario: Grok config.toml 不存在
- **WHEN** 用户激活 Grok 供应商但 `config.toml` 不存在
- **THEN** 系统自动创建目录和 `config.toml` 并写入 Grok 字段

#### Scenario: Grok config.toml 已存在
- **WHEN** 用户激活 Grok 供应商且 `config.toml` 已存在
- **THEN** 系统先备份为 `.bak`，再仅更新或插入顶层 Grok 字段
