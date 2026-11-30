# api-test Specification

## Purpose
TBD - created by archiving change test-model. Update Purpose after archive.
## Requirements
### Requirement: Codex 供应商测试请求
系统 SHALL 根据适配选择验证 Codex 供应商连通性：默认向 `{BaseUrl}/responses` 发送流式 POST 请求，Chat Completions 和 Gemini Native 分别使用对应协议，模型 ID 使用供应商 TestModel 或原有全局默认值。

#### Scenario: Codex 测试请求使用自定义模型
- **WHEN** 用户测试一个 ToolType=0（Codex）的供应商且 TestModel 不为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用 `provider.TestModel` 的值

#### Scenario: Codex 测试请求使用默认模型
- **WHEN** 用户测试一个 ToolType=0（Codex）的供应商且 TestModel 为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用默认值 `gpt-5.3-codex`

#### Scenario: Codex 测试 Gemini Native 适配
- **WHEN** 用户测试一个 ToolType=0 且 UseGeminiNative=true 的供应商
- **THEN** 系统使用与代理相同的 Responses 到 Gemini 请求转换和 x-goog-api-key 鉴权，发送 generateContent 请求，兼容仅提供非流式端点的供应商
- **AND** 根据该供应商的 ReplaceGeminiSystemPrompt 选择执行替换，默认保留 Codex 身份提示词
- **AND** 必须收到合法且完整的 Gemini 响应才算连通，拒绝、损坏、缺少终态和 HTTP 错误均返回失败，不重试 429

### Requirement: Claude Code 供应商测试请求
系统 SHALL 向 `{BaseUrl}/v1/messages` 发送流式 POST 请求验证 Claude Code 供应商连通性，使用供应商配置的 TestModel 作为模型 ID。

#### Scenario: Claude Code 测试请求使用自定义模型
- **WHEN** 用户测试一个 ToolType=1（Claude Code）的供应商且 TestModel 不为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用 `provider.TestModel` 的值

#### Scenario: Claude Code 测试请求使用默认模型
- **WHEN** 用户测试一个 ToolType=1（Claude Code）的供应商且 TestModel 为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用默认值 `claude-opus-4-6`

#### Scenario: Claude Code 测试 Chat Completions 适配
- **WHEN** 用户测试一个 ToolType=1 且 `UseChatCompletions=true` 的供应商
- **THEN** 系统将 Claude Messages 请求转换后发送到 `{BaseUrl}/chat/completions`，并接受流式或 JSON 成功响应

#### Scenario: Claude Code 测试 Gemini Native 适配
- **WHEN** 用户测试一个 ToolType=1 且 UseGeminiNative=true 的供应商
- **THEN** 系统使用相同的 Gemini 请求转换与 x-goog-api-key 鉴权，发送 generateContent 请求，兼容仅提供非流式端点的供应商
- **AND** 测试模型使用供应商 TestModel 或原有全局默认值，接受流式或 JSON 响应并报告上游错误
- **AND** 根据供应商的 ReplaceGeminiSystemPrompt 选择执行系统提示词替换，与实际代理一致；未开启时保留原提示词

#### Scenario: Gemini 拒绝或未完成
- **WHEN** Gemini 返回拒绝、无效 JSON 响应或没有 finishReason 的提前结束流
- **THEN** 测试结果为失败，完整流读取受 60 秒超时限制

#### Scenario: Gemini 请求构造校验失败
- **WHEN** Gemini 测试模型名称无效（例如 models/），或 BaseUrl 未通过地址校验
- **THEN** 系统返回包含校验信息的失败测试结果，不向界面抛出未处理异常

#### Scenario: Gemini 流包含损坏的数据帧
- **WHEN** Gemini SSE 数据帧不是有效 JSON 对象，无论正常 finishReason 出现在该帧之前还是之后
- **THEN** 系统立即返回 JSON 错误，与实际代理的失败判断一致
- **AND** SSE 心跳注释及 event、id、retry 控制字段不作为 JSON 数据帧校验
- **AND** 同一帧的多个 data 行合并后解析，合法的多行 JSON 不判为损坏帧

### Requirement: Grok 供应商测试请求
系统 SHALL 向 Grok 供应商发送 Responses API 流式 POST 请求验证连通性，使用供应商配置的 TestModel 作为模型 ID。

#### Scenario: Grok 测试请求使用自定义模型
- **WHEN** 用户测试一个 ToolType=2（Grok）的供应商且 TestModel 不为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用 `provider.TestModel` 的值

#### Scenario: Grok 测试请求使用默认模型
- **WHEN** 用户测试一个 ToolType=2（Grok）的供应商且 TestModel 为空
- **THEN** 系统发送 POST 请求，body 中 `model` 字段使用默认值 `grok-4.6`

### Requirement: 流式判定成功
系统 SHALL 使用 `HttpCompletionOption.ResponseHeadersRead` + `ReadAsStreamAsync` 实现流式读取，收到首个 stream chunk 即判定成功。

#### Scenario: 收到首个 chunk
- **WHEN** 请求返回 HTTP 2xx 且收到首个 stream chunk
- **THEN** 判定为成功，记录从请求发出到收到首个 chunk 的响应时间（ms）

### Requirement: 超时 30 秒
系统 SHALL 设置 30 秒请求超时。

#### Scenario: 请求超时
- **WHEN** 请求在 30 秒内未收到响应
- **THEN** 判定为失败，返回超时错误信息

### Requirement: HTTP 错误处理
系统 SHALL 在收到非 2xx 状态码时判定失败。

#### Scenario: HTTP 状态码非 2xx
- **WHEN** 请求返回非 2xx HTTP 状态码
- **THEN** 判定为失败，返回 HTTP 状态码和错误内容

### Requirement: ApiTestResult 返回结构
`TestProviderAsync` 方法 SHALL 返回 `ApiTestResult`，包含 `bool Success`、`string Message`、`long? ResponseTimeMs`。

#### Scenario: 成功结果
- **WHEN** 测试成功
- **THEN** 返回 `Success=true`、`Message` 为空或描述信息、`ResponseTimeMs` 为响应时间

#### Scenario: 失败结果
- **WHEN** 测试失败
- **THEN** 返回 `Success=false`、`Message` 为错误描述、`ResponseTimeMs=null`

### Requirement: 测试结果状态映射
系统 SHALL 将测试结果映射为可持久化状态码，供供应商卡片状态点展示使用。

#### Scenario: 测试成功映射
- **WHEN** `TestProviderAsync` 返回 `Success=true`
- **THEN** 调用方 MUST 将该供应商状态写入 `TestStatus=1`（可用）

#### Scenario: 测试失败映射
- **WHEN** `TestProviderAsync` 返回 `Success=false`
- **THEN** 调用方 MUST 将该供应商状态写入 `TestStatus=2`（失败）
