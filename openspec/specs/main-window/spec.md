# main-window Specification

## Purpose
TBD - created by archiving change apiswitch-desktop-app. Update Purpose after archive.
## Requirements
### Requirement: 标签页切换
主窗口顶部 SHALL 显示 "Codex"、"Claude Code" 和 "Grok" 三个标签，点击切换显示对应 ToolType 的供应商列表。

#### Scenario: 切换到 Codex 标签
- **WHEN** 用户点击 "Codex" 标签
- **THEN** 列表显示所有 ToolType=0 的供应商卡片

#### Scenario: 切换到 Claude Code 标签
- **WHEN** 用户点击 "Claude Code" 标签
- **THEN** 列表显示所有 ToolType=1 的供应商卡片

#### Scenario: 切换到 Grok 标签
- **WHEN** 用户点击 "Grok" 标签
- **THEN** 列表显示所有 ToolType=2 的供应商卡片

### Requirement: 供应商卡片显示
每张供应商卡片 SHALL 显示名称（大字）、备注（名字右侧，浅色小字）、BaseUrl（小字灰色），右侧包含启用、测试、上移、下移、编辑、删除操作按钮；名称前 SHALL 根据测试状态显示状态点。

#### Scenario: 卡片内容展示
- **WHEN** 供应商列表加载完成
- **THEN** 每张卡片显示供应商名称和 BaseUrl，右侧显示启用、测试、上移、下移、编辑、删除操作按钮

#### Scenario: 备注显示
- **WHEN** 供应商 Remark 不为空
- **THEN** 备注文字显示在名称右侧同一行，颜色为 `#9CA3AF`，字号为 `11`

#### Scenario: 备注为空时不显示
- **WHEN** 供应商 Remark 为空或 null
- **THEN** 名称右侧不显示额外元素

#### Scenario: 测试按钮位置
- **WHEN** 卡片按钮区域渲染
- **THEN** "测试"按钮位于"启用"和"编辑"按钮之间

#### Scenario: 状态点显示位置
- **WHEN** 供应商卡片名称区域渲染
- **THEN** 状态点显示在供应商名称前方

#### Scenario: 状态点显示规则
- **WHEN** `TestStatus=1`
- **THEN** 显示绿色状态点，且不显示任何状态文字

#### Scenario: 状态点显示规则（失败）
- **WHEN** `TestStatus=2`
- **THEN** 显示红色状态点，且不显示任何状态文字

#### Scenario: 状态点显示规则（未知）
- **WHEN** `TestStatus=0` 或空值
- **THEN** 不显示状态点

#### Scenario: 上移按钮边界禁用
- **WHEN** 当前卡片为列表第一项
- **THEN** 上移按钮禁用

#### Scenario: 下移按钮边界禁用
- **WHEN** 当前卡片为列表最后一项
- **THEN** 下移按钮禁用

### Requirement: 激活卡片高亮
当前激活的供应商卡片 SHALL 有蓝色边框/高亮标识，与其他卡片区分。

#### Scenario: 激活项高亮显示
- **WHEN** 某供应商为当前激活项（IsActive=1）
- **THEN** 该卡片显示蓝色边框高亮

### Requirement: 启用按钮触发配置写入
点击启用按钮 SHALL 将该供应商设为激活并立即写入对应配置文件。

#### Scenario: 点击启用
- **WHEN** 用户点击某供应商卡片的启用按钮
- **THEN** 系统将该供应商设为激活，写入配置文件，UI 更新高亮状态

#### Scenario: 启用 Claude Code Chat Completions 适配
- **WHEN** 用户启用一个 `UseChatCompletions=true` 的 Claude Code 供应商
- **THEN** 系统启动本地 Messages-to-Chat 代理，并将 Claude Code 配置指向该代理

#### Scenario: 启用或切换 Gemini Native 适配
- **WHEN** 用户启用 UseGeminiNative=true 的 Codex 或 Claude Code 供应商，或编辑已激活供应商的协议选择
- **THEN** 系统复用对应工具的本地代理处理 Gemini 转换，将客户端配置指向代理，并更新供应商卡片的适配标记
- **AND** 协议改变时清除旧测试状态，关闭适配时恢复直连

#### Scenario: 重启恢复 Gemini Native 适配
- **WHEN** 应用启动时存在已激活的 Gemini Native Codex 或 Claude 供应商
- **THEN** 系统自动启动对应工具的本地代理并恢复该供应商

#### Scenario: 编辑 Gemini 请求选项
- **WHEN** 用户保存供应商的 ReplaceGeminiSystemPrompt 或 UseGeminiNonStreaming 变化
- **THEN** 清除该供应商的旧测试状态
- **AND** 若供应商已激活，立即更新本地代理使用的供应商设置

### Requirement: 新增按钮
主窗口右上角 SHALL 显示 `+` 按钮，点击弹出新增供应商对话框。

#### Scenario: 点击新增按钮
- **WHEN** 用户点击右上角 `+` 按钮
- **THEN** 弹出供应商编辑对话框，ToolType 默认为当前标签页对应的类型

### Requirement: 编辑按钮
点击编辑按钮 SHALL 弹出对话框，预填当前供应商信息。

#### Scenario: 点击编辑
- **WHEN** 用户点击某供应商卡片的编辑按钮
- **THEN** 弹出对话框，预填该供应商的 Name、BaseUrl、ApiKey、TestModel、Remark

### Requirement: 删除按钮
点击删除按钮 SHALL 弹出确认对话框，确认后删除。

#### Scenario: 确认删除
- **WHEN** 用户点击删除按钮并在确认对话框中确认
- **THEN** 系统删除该供应商记录并刷新列表

### Requirement: 测试按钮交互
点击测试按钮 SHALL 发送测试请求并以 MessageBox 显示结果，同时更新并持久化供应商最后测试状态。

#### Scenario: 测试按钮 loading 状态
- **WHEN** 用户点击测试按钮
- **THEN** 按钮变为禁用状态并显示"测试中..."

#### Scenario: 测试成功
- **WHEN** 测试请求成功返回
- **THEN** 系统将该供应商 `TestStatus` 更新为 `1` 并持久化，显示 MessageBox，标题"测试成功"，按钮恢复可用

#### Scenario: 测试失败
- **WHEN** 测试请求失败返回（HTTP 错误、超时或连接错误）
- **THEN** 系统将该供应商 `TestStatus` 更新为 `2` 并持久化，显示 MessageBox，标题"测试失败"，按钮恢复可用

### Requirement: 顺序调整按钮交互
点击上移/下移按钮 SHALL 在当前 ToolType 列表内调整供应商顺序并刷新显示。

#### Scenario: 点击上移
- **WHEN** 用户点击某卡片的上移按钮且该卡片不是第一项
- **THEN** 系统将该卡片与前一项交换顺序，列表立即按新顺序刷新

#### Scenario: 点击下移
- **WHEN** 用户点击某卡片的下移按钮且该卡片不是最后一项
- **THEN** 系统将该卡片与后一项交换顺序，列表立即按新顺序刷新

### Requirement: 供应商拖拽排序交互
WPF 和 Avalonia 主窗口 SHALL 支持通过卡片左侧拖动手柄调整当前 ToolType 的供应商顺序，并显示目标插入位置。

#### Scenario: 拖放供应商卡片
- **WHEN** 用户按住拖动手柄并将供应商卡片放到另一张卡片的上半区或下半区
- **THEN** 系统在目标卡片之前或之后插入该供应商，立即刷新列表并持久化新顺序

#### Scenario: 拖拽插入位置提示
- **WHEN** 用户拖动供应商卡片经过有效目标卡片
- **THEN** 主窗口在唯一的目标插入槽位显示一条提示线，相邻卡片不得为同一槽位分别显示提示线

#### Scenario: 在卡片间距释放
- **WHEN** 用户在两张供应商卡片之间的间距松开鼠标
- **THEN** 系统按该间距对应的插入槽位完成排序，不得取消本次拖拽

#### Scenario: 拖拽边缘自动滚动
- **WHEN** 用户拖动供应商卡片到列表可视区域的顶部或底部边缘
- **THEN** 列表自动向对应方向滚动并持续更新目标插入位置

#### Scenario: 鼠标移出窗口后继续滚动
- **WHEN** 用户拖动供应商卡片越过窗口顶部或底部边界且列表仍可继续滚动
- **THEN** 列表 SHALL 按对应方向持续滚动，直到到达滚动边界或拖拽结束

### Requirement: 会话管理按钮
主窗口右上角 SHALL 显示"会话管理"按钮，点击打开 SessionWindow。

#### Scenario: 点击会话管理按钮
- **WHEN** 用户点击右上角"会话管理"按钮
- **THEN** 系统以 `new SessionWindow { Owner = this }.Show()` 打开会话管理窗口

### Requirement: 模型查询入口
WPF 和 Avalonia 主窗口 SHALL 在供应商搜索框旁显示“查找模型”按钮，以非模态方式打开独立查询窗口并保留父窗口关联。

#### Scenario: 同时操作主窗口
- **WHEN** 查找模型窗口已打开
- **THEN** 用户仍可选中并操作主窗口，无需先关闭查找模型窗口

#### Scenario: 输入并查询
- **WHEN** 用户打开“查找模型”，输入模型 ID 并点击“查询”或按回车
- **THEN** 查询窗口展示已完成数量和供应商总数，并随请求完成逐条列出匹配供应商的名称、所属工具分类、BaseUrl 和实际匹配的模型 ID

#### Scenario: 查询中停止
- **WHEN** 模型查询正在进行
- **THEN** 模型 ID 输入框禁用，“查询”按钮改为“停止”，点击后终止本次查询
- **AND** 查询结束或停止后可重新输入并查询，新查询清空上一轮结果和错误

#### Scenario: 无匹配或部分失败
- **WHEN** 查询结束
- **THEN** 窗口显示匹配和失败数量，失败详情可展开查看
- **AND** 仅当全部请求成功且没有匹配时，明确显示未找到提供该模型的供应商

#### Scenario: 没有供应商
- **WHEN** 查询范围内没有保存任何供应商
- **THEN** 窗口显示“暂无供应商”，不发起请求
