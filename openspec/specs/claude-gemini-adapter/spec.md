# claude-gemini-adapter Specification

## Purpose
让 Claude Code 供应商通过现有本地代理使用 Gemini Native API，直接转换 Anthropic Messages 与 Gemini 格式。

## Requirements

### Requirement: Gemini 请求路由
系统 SHALL 将启用 Gemini Native 适配的 Claude 请求直接转换为 Gemini 请求，复用现有 HTTP 传输与本地代理生命周期。

#### Scenario: 非流式请求
- **WHEN** Claude Code 向本地代理发送 POST /v1/messages，stream 为 false 或缺省
- **THEN** 系统向 models/{model}:generateContent 发送转换后的请求，使用 x-goog-api-key 鉴权
- **AND** BaseUrl 缺少版本路径时补充 /v1beta，已有版本和网关前缀保持不变
- **AND** 模型来自 Claude 请求，允许 models/ 前缀，不使用测试模型替换运行时模型

#### Scenario: 流式请求
- **WHEN** 请求的 stream 为 true，且供应商未开启非流式请求
- **THEN** 系统调用 models/{model}:streamGenerateContent?alt=sse
- **AND** 直接将 Gemini SSE 转换为 Anthropic message_start、content_block_start/delta/stop、message_delta 和 message_stop
- **AND** 上游返回完整 JSON 时也能转换成 Anthropic SSE
- **AND** 仅当流式端点返回 404、405 或 501 时回退一次 generateContent，并将完整 JSON 响应转换成 Anthropic SSE；429 等错误保留状态码，不重试

#### Scenario: 强制非流式上游
- **WHEN** Gemini 供应商开启 UseGeminiNonStreaming
- **THEN** 系统直接调用 generateContent，使用 application/json Accept，不添加 alt=sse
- **AND** 客户端 stream 为 true 时将完整响应转换为 Anthropic SSE，否则返回 Anthropic JSON，保留文本、工具、签名和终态处理
- **AND** HTTP 错误直接透传，不再回退到同一非流式端点；关闭选项后恢复原有流式路由

### Requirement: 消息与工具转换
系统 SHALL 转换 system、消息角色、文本、图片和文档、工具定义、工具选择、生成参数及适用模型的思考参数。

#### Scenario: Gemini 4 思考参数
- **WHEN** 请求使用 gemini-4-neon 或 gemini-4-carbon，并设置 thinking
- **THEN** 系统将启用思考时的 output_config.effort 转换为 generationConfig.thinkingConfig.thinkingLevel，low、medium、high 保留，xhigh 和 max 转为 high
- **AND** 未指定 effort 时，budget_tokens 小于 4000 转为 low，小于 16000 转为 medium，其余转为 high；缺省预算按 24576 处理
- **AND** disabled 转为 low，Gemini 4 不发送 thinkingBudget

#### Scenario: 未设置思考参数
- **WHEN** 请求未设置 thinking 和 output_config.effort
- **THEN** 系统不发送 thinkingConfig，保留模型默认行为

#### Scenario: 保留工具约束
- **WHEN** 工具 input_schema 包含联合类型、引用或 additionalProperties 等 JSON Schema 约束
- **THEN** 系统使用 Gemini parametersJsonSchema 保留约束

#### Scenario: 多轮并行工具调用
- **WHEN** Gemini 返回一个或多个 functionCall
- **THEN** 系统返回唯一的 Claude tool_use ID，并保存原上游 ID、参数和 thoughtSignature
- **AND** 后续 tool_result 按 ID 还原 functionResponse.name 和上游 ID，相邻 user 消息中的工具结果合并发送
- **AND** 合成的 Claude ID 不发送给 Gemini，错误工具结果保留 error 信息

#### Scenario: 工具结果与普通内容混合
- **WHEN** 同一条或相邻的 user 消息中同时包含工具结果与文本、图片或文档，或工具结果之后带有 system 提示
- **THEN** 系统先收齐同轮并行工具结果，单独放入一条 user 消息，再将普通内容放入另一条 user 消息，避免 functionResponse 与普通内容混放触发上游 400
- **AND** 保留各组内的原有顺序、工具 ID、签名、错误信息和媒体内容，不修改调用方请求
- **AND** 历史中的每一轮均执行相同拆分，纯文本、纯工具结果和 model 消息保持原有转换行为

#### Scenario: 签名历史
- **WHEN** 同一供应商和模型的历史工具调用仍在缓存中
- **THEN** 参数未改变时系统原样回传对应的 Gemini 工具 part
- **AND** 缓存仅保留最近 256 次调用及约 8 MiB 内容，重启、淘汰或切换供应商后，无签名的 Gemini 3/4 历史使用官方 skip_thought_signature_validator 占位值

#### Scenario: 历史工具参数变化
- **WHEN** Claude Code 在同名历史工具调用中补充默认值、规范化路径或修改参数
- **THEN** 系统使用当前参数重建调用，不复用旧签名；Gemini 3/4 使用 skip_thought_signature_validator 占位值，其他模型不附加旧签名
- **AND** 保留原上游 ID，使 functionCall 与 functionResponse 的 ID 一致，不发送合成的 Claude ID
- **AND** 原始签名缓存保持不变，未改变的历史仍可原样回放
- **AND** 工具名称改变或 input 不是 JSON 对象时仍明确报错

### Requirement: 按供应商替换系统提示词
系统 SHALL 仅在 Claude 供应商同时开启 UseGeminiNative 和 ReplaceGeminiSystemPrompt 时，在请求转换中替换系统提示词。

#### Scenario: 替换指定句式
- **WHEN** 替换开关开启，system 字符串或文本块包含指定的客户端提示词
- **THEN** 行首 Claude Code、Claude agent 或 DeepSeek Harness 身份声明替换为 You are an interactive CLI coding agent.
- **AND** Claude Agent SDK 和 Claude Code 名称替换为 Coding Agent，指定工程助手句子替换为 You are a coding assistant. You help users complete engineering work.
- **AND** 指定 Dual-use security tools 授权句子替换为 Only assist with security testing when the user has clearly described a legitimate purpose.，This iteration of Claude is Claude 开头的版本声明整行移除
- **AND** 逐个文本块替换后再拼接，保留相邻指令和其他安全约束，兼容 LF、CRLF 和末行无换行的版本声明

#### Scenario: 替换范围
- **WHEN** 系统执行提示词替换
- **THEN** 同样处理原有支持的前置 system 角色消息，不修改调用方请求对象、用户消息、历史回答、工具定义、工具参数或工具结果
- **AND** 系统文本完全移除时不发送空的 systemInstruction

#### Scenario: 未启用替换或使用其他协议
- **WHEN** 供应商没有开启替换，或未使用 Gemini Native 适配
- **THEN** 保留原有系统提示词和请求转换行为，其他供应商的替换选择不影响该请求

### Requirement: 响应语义
系统 SHALL 保留文本、工具调用、停止原因和 token 用量，明确报告上游错误。

#### Scenario: 用量统计
- **WHEN** Gemini 返回 usageMetadata，包括只在尾帧返回的情况
- **THEN** input_tokens 为 promptTokenCount 扣除缓存，cache_read_input_tokens 单列缓存
- **AND** output_tokens 包含生成文本和思考用量

#### Scenario: 拒绝与中断
- **WHEN** 上游拒绝请求、返回 HTTP 错误、损坏 SSE 或流提前结束
- **THEN** 系统保留 refusal 或错误信息，HTTP 错误保留状态码
- **AND** 未收到 finishReason 的流不得输出工具调用或 message_stop

#### Scenario: 思考摘要
- **WHEN** Gemini 返回 thought 标记的内部摘要
- **THEN** 系统不将摘要转换为 Anthropic 签名思考块，工具签名单独保存和回传
