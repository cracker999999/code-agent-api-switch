# codex-gemini-adapter Specification

## Purpose
让 Codex 通过现有本地 Responses 代理调用仅提供 Gemini Native API 的供应商，支持编程工具回合和流式输出。

## Requirements

### Requirement: Gemini 原生请求路由
系统 SHALL 将启用 Gemini Native 适配的 Codex HTTP POST /responses 请求转换为 Gemini 原生请求，不要求供应商提供 Responses 或 Chat Completions。

#### Scenario: 非流式请求
- **WHEN** Responses 请求的 stream 为 false 或缺省
- **THEN** 系统调用 models/{model}:generateContent，以 x-goog-api-key 鉴权，并返回 Responses JSON
- **AND** 模型取自请求，去除可选 models/ 前缀，不以供应商测试模型覆盖；BaseUrl 保留网关前缀和版本，缺省补充 /v1beta

#### Scenario: 流式请求
- **WHEN** Responses 请求的 stream 为 true，且供应商未开启非流式请求
- **THEN** 系统调用 models/{model}:streamGenerateContent?alt=sse，将文本、工具及终态转换为 Responses SSE
- **AND** 上游返回完整 JSON 时也转换为 Responses SSE
- **AND** 仅当流式端点返回 404、405 或 501 时回退一次 generateContent；429 等错误保留状态码，不重试

#### Scenario: 强制非流式上游
- **WHEN** Gemini 供应商开启 UseGeminiNonStreaming
- **THEN** 系统直接调用 generateContent，使用 application/json Accept，不添加 alt=sse
- **AND** 客户端 stream 为 true 时将完整响应转换为 Responses SSE，否则返回 Responses JSON，保留文本、工具、签名和终态处理
- **AND** HTTP 错误直接透传，不再回退到同一非流式端点；关闭选项后恢复原有流式路由

### Requirement: Responses 输入转换
系统 SHALL 转换 instructions、system/developer 消息、user/assistant 文本、图片和文件，以及生成参数和工具定义。

#### Scenario: 指令和媒体
- **WHEN** 请求包含多段系统或开发者指令、文本、data URL 图片或文件、HTTP(S) 或 gs 媒体地址
- **THEN** 系统合并指令时保留段落边界，媒体映射为 inlineData 或 fileData，不修改调用方 JSON
- **AND** OpenAI 加密 reasoning 不发给 Gemini

#### Scenario: 生成参数
- **WHEN** 请求设置 max_output_tokens、temperature、top_p、reasoning.effort 或 text.format
- **THEN** 系统映射 Gemini 输出上限、采样参数、适用模型的思考档位和 JSON 输出配置，保留 JSON Schema
- **AND** Gemini 2.5 使用 thinkingBudget，Gemini 3/4 使用 thinkingLevel；none/minimal 按该模型允许的最低思考档位处理

#### Scenario: 不支持的输入
- **WHEN** 请求包含 previous_response_id、conversation、item_reference、OpenAI file_id、未知内容类型或不支持的工具类型
- **THEN** 系统在发送上游前返回明确的 400 错误；会话历史必须通过完整 input 提交
- **AND** 适配范围为 HTTP Responses，不实现 WebSocket、服务端会话存储、内置 web_search 或远程压缩接口

### Requirement: 编程工具回合
系统 SHALL 支持 function、namespace 中的 function、custom 和 tool_search，并复用现有工具签名缓存。

#### Scenario: 工具声明和选择
- **WHEN** Codex 声明命名空间函数、apply_patch 等自定义工具，或指定 tool_choice
- **THEN** 系统保留函数 JSON Schema，自定义工具以字符串 input 参数声明，返回时恢复 Responses 工具类型和命名空间
- **AND** 支持 auto、none、required 和指定工具；tool_search_output 中发现的工具加入后续声明

#### Scenario: 多轮工具历史
- **WHEN** 客户端回传工具调用及对应结果
- **THEN** 系统以 call_id 关联 functionCall/functionResponse，未变更的调用原样回传参数、上游 ID 和 thoughtSignature
- **AND** 参数变化时不复用旧签名，缓存丢失或切换供应商时沿用已有 Gemini 3/4 历史兼容规则
- **AND** 同轮工具结果与后续用户文本、媒体分别放入独立的 user 消息，保留并行结果配对，避免 functionResponse 与普通内容混放

#### Scenario: 完整工具交付
- **WHEN** Gemini 返回工具调用
- **THEN** 系统校验工具已声明且参数有效，在完整流正常结束后才向 Codex 发布可执行调用
- **AND** 截断、拒绝、损坏流或尾部错误不得发布工具；异常终态不得被后续 STOP 覆盖
- **AND** parallel_tool_calls=false 但上游返回多个调用时明确失败，不擅自执行或丢弃其中的调用

### Requirement: 独立提示词替换
系统 SHALL 仅在当前 Codex 供应商开启 Gemini Native 和替换系统提示词时执行替换，默认关闭。

#### Scenario: Codex 身份声明
- **WHEN** 系统或开发者文本中有行首 You are Codex 身份声明且开关开启
- **THEN** 该行替换为 You are an interactive CLI coding agent.，同时复用现有指定 Claude 句式规则
- **AND** 保留项目路径、工具名称、用户消息、工具参数及结果；其他供应商的开关不影响本请求

### Requirement: Responses 输出语义
系统 SHALL 返回 Responses 消息、工具类型、用量和终态，SSE 事件的 sequence_number 连续递增。

#### Scenario: 正常完成和用量
- **WHEN** Gemini 正常结束并返回 usageMetadata
- **THEN** 系统发送 response.completed，input_tokens 包含缓存且明细单列，output_tokens 包含思考且明细单列
- **AND** thought 标记的内部摘要不作为可见回答输出，工具签名单独保存

#### Scenario: 截断、拒绝和错误
- **WHEN** Gemini 返回 MAX_TOKENS、安全拒绝、非法工具调用或流缺少 finishReason
- **THEN** 分别返回 response.incomplete、带 refusal 的 response.completed 或 response.failed；非流式无效上游响应返回 502
- **AND** 未知终态明确失败，HTTP 上游错误保留状态码及消息
