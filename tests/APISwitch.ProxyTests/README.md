运行 Gemini 适配回归自检（无需新增测试框架）：

```pwsh
dotnet run --project tests/APISwitch.ProxyTests
```

使用临时数据库和随机本地端口模拟上游，不读取或修改真实供应商配置，不调用外部 API。
覆盖 Claude/Codex 请求与响应转换、供应商独立的系统提示词替换及默认关闭、多文本块边界、并行工具及签名回传、流式错误和用量、数据库迁移、模型分页、接口测试与原 Chat 适配。
覆盖供应商独立的非流式请求选项、旧数据默认值、保存和剪贴板兼容、关闭后恢复流式端点，以及强制非流式时的 SSE/JSON 输出和错误不重试。

Codex 额外覆盖命名空间函数、自定义补丁工具、动态工具搜索、图片和文件、JSON 输出和思考档位，以及通过 HTTP 代理模拟“读取文件 → 应用补丁 → 执行测试 → 最终回答”的完整工具回合。校验 generateContent 回退、运行时模型与测试模型独立、截断/拒绝/尾部错误不交付工具及 parallel_tool_calls=false 约束。

未运行真实 Codex CLI、供应商 API 或图形界面。当前适配仅支持 HTTP Responses 和完整 input 历史，不支持 WebSocket、previous_response_id、内置 web_search 和远程压缩；使用时需在 Codex 中选择实际 Gemini 模型。
