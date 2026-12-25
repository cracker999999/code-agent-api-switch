# session-window Specification

## Purpose
TBD - created by archiving change session-management. Update Purpose after archive.
## Requirements
### Requirement: 窗口基本属性
SessionWindow SHALL 为 ~900x640 尺寸，CenterOwner 定位，顶栏包含标题和 Codex/Claude/Grok 选项卡。

#### Scenario: 打开会话管理窗口
- **WHEN** 用户点击主窗口“会话管理”按钮
- **THEN** 窗口以 ~900x640 尺寸居中于 MainWindow 显示，顶栏显示"会话管理"标题和 Codex/Claude/Grok 选项卡

### Requirement: 左右分栏布局
SessionWindow SHALL 采用左右分栏布局，左侧 ~300px 显示会话列表，右侧显示聊天详情。

#### Scenario: 分栏渲染
- **WHEN** SessionWindow 加载完成
- **THEN** 左侧面板宽度约 300px 显示会话列表，右侧面板占据剩余空间显示聊天详情

### Requirement: 会话列表显示
左侧面板 SHALL 显示会话计数页眉和使用 VirtualizingStackPanel 的会话列表，每项显示标题和相对时间。

#### Scenario: 会话列表加载
- **WHEN** 选项卡切换或窗口首次加载
- **THEN** 左侧面板页眉显示会话总数，列表按 LastActiveAt 降序显示会话，每项显示标题和相对时间

#### Scenario: 项目分组统计
- **WHEN** WPF 或 Avalonia 显示项目分组
- **THEN** 项目名右侧显示该组的会话数量和文件总大小（如 `12 个 · 3.5 MB`），折叠的子会话也计入一次
- **AND** 搜索时仅统计组内匹配的会话，清空搜索后恢复整组统计

#### Scenario: 无会话
- **WHEN** 扫描结果为空
- **THEN** 列表区域显示空状态

### Requirement: Codex 子代理分组
WPF 与 Avalonia 的 Codex 会话列表 SHALL 根据 ParentSessionId 将子代理折叠到对应主会话下，Claude Code 与 Grok 的列表行为保持不变。

#### Scenario: 主会话包含子代理
- **WHEN** Codex 扫描结果中存在 ParentSessionId 指向主会话 SessionId 的子代理
- **THEN** 列表默认只显示主会话，主会话摘要显示子代理数量，点击展开按钮后按缩进层级显示子代理

#### Scenario: 显示子代理身份
- **WHEN** 用户展开主会话的子代理
- **THEN** 子代理项使用 agent_path 的末级任务名作为标题，并在摘要中显示“subagent”和可用的 agent_nickname

#### Scenario: 子代理活动更新主会话排序
- **WHEN** 子代理的 LastActiveAt 晚于其主会话
- **THEN** 主会话使用自身及全部后代中的最新活动时间参与排序和相对时间显示

#### Scenario: 父会话不存在
- **WHEN** 子代理的 ParentSessionId 在当前扫描结果中找不到对应会话
- **THEN** 该子代理作为独立顶层项显示，不从列表中隐藏

#### Scenario: 非 Codex 会话列表
- **WHEN** 用户查看 Claude Code 或 Grok 选项卡
- **THEN** 会话继续按原有项目分组和平铺方式显示，不启用父子折叠

### Requirement: 选项卡切换重新扫描
切换 Codex/Claude 选项卡 SHALL 重新扫描对应目录并刷新列表。

#### Scenario: 切换到 Codex 选项卡
- **WHEN** 用户点击 Codex 选项卡
- **THEN** 系统调用 ScanCodexSessions() 并刷新左侧会话列表

#### Scenario: 切换到 Claude 选项卡
- **WHEN** 用户点击 Claude 选项卡
- **THEN** 系统调用 ScanClaudeSessions() 并刷新左侧会话列表

### Requirement: 会话搜索
WPF 与 Avalonia 的会话列表 SHALL 提供与主窗口供应商搜索框样式一致的搜索框，并按会话标题、会话 UUID（`SessionId`）或完整 `ProjectDir` 进行不区分大小写的本地过滤。

#### Scenario: 按会话标题搜索
- **WHEN** 用户输入会话标题的部分文本
- **THEN** 列表仅显示标题包含该文本的会话

#### Scenario: 按项目目录搜索
- **WHEN** 用户输入 `ProjectDir` 的部分路径
- **THEN** 列表仅显示项目目录包含该路径的会话

#### Scenario: 按会话 UUID 搜索
- **WHEN** 用户输入完整会话 UUID 或其部分文本，允许大小写差异和首尾空白
- **THEN** 列表显示 `SessionId` 包含该文本的会话，即使标题和项目目录均不包含该文本
- **AND** 命中的折叠子代理会话平铺显示，原有展开状态保持不变

#### Scenario: 清空搜索
- **WHEN** 用户清空搜索框
- **THEN** 列表恢复显示当前选项卡下的全部会话

### Requirement: 选中会话异步加载消息
选中会话列表项 SHALL 通过 Task.Run 异步加载该会话的全部消息并在右侧显示。

#### Scenario: 选中会话
- **WHEN** 用户点击左侧列表中的某个会话
- **THEN** 右侧页眉显示会话标题和删除按钮，通过 Task.Run 异步加载消息并以聊天气泡形式显示

### Requirement: 点击会话 UUID 定位文件
WPF 与 Avalonia 的会话详情 SHALL 在点击会话 UUID 时打开 `SourcePath` 所在目录，并在 Windows 资源管理器或 macOS Finder 中选中对应会话文件。

#### Scenario: 定位现有会话文件
- **WHEN** 用户点击会话 UUID，且会话文件存在
- **THEN** Windows 或 macOS 打开会话文件所在目录并选中该文件，路径包含空格或中文时仍可正确定位

#### Scenario: Windows 目录窗口显示在前台
- **WHEN** 用户在 APISwitch 前台窗口点击会话 UUID，且会话文件存在
- **THEN** 资源管理器打开或复用对应目录窗口、选中该文件，并将窗口激活到 APISwitch 前面
- **AND** 目录窗口已最小化时恢复显示，不将窗口设为永久置顶

#### Scenario: 会话文件已删除或移动
- **WHEN** 用户点击会话 UUID，会话文件已不存在但父目录仍存在
- **THEN** 保持原有行为，仅打开父目录

#### Scenario: 会话目录不存在或打开失败
- **WHEN** 会话文件父目录不存在、无法访问或文件管理器启动失败
- **THEN** 显示原有的目录不可访问提示或打开失败原因

#### Scenario: Linux 查看会话文件目录
- **WHEN** 用户在 Linux 上点击会话 UUID
- **THEN** 保持原有的打开会话文件所在目录行为

### Requirement: 聊天气泡样式
右侧详情面板 SHALL 以不同样式显示用户、助手、工具和错误消息。

#### Scenario: 用户消息样式
- **WHEN** 渲染 role=user 的消息
- **THEN** 显示蓝色背景、白色文字、靠右对齐的气泡

#### Scenario: Codex AGENTS.md 指令默认折叠
- **WHEN** WPF 或 Avalonia 渲染不含图片的 Codex `user` 消息，且 `content[0]` 的类型为 `input_text`、`text` 以 `# AGENTS.md instructions` 开头
- **THEN** 每次出现均以“用户”为标题默认折叠，保留时间，点击可展开查看完整正文；标题和展开后的消息块均靠右对齐
- **AND** 仅在正文中间或后续项出现该前缀时，仍按普通用户消息显示

#### Scenario: 助手消息样式
- **WHEN** 渲染 role=assistant 的消息
- **THEN** 显示浅灰色背景、靠左对齐的气泡

#### Scenario: 工具消息样式
- **WHEN** 渲染 role=tool 的消息
- **THEN** 默认折叠显示，点击可展开查看内容

#### Scenario: Codex 多代理角色指令默认折叠
- **WHEN** WPF 或 Avalonia 渲染 Codex 的 role=developer 消息，消息不含图片，正文去除首尾空白后由完整的 `<multi_agent_role>...</multi_agent_role>` 标签包裹
- **THEN** 无论该消息位于会话文件的第几行，均以 developer 标题默认折叠，点击可展开查看完整正文，并保留时间
- **AND** 首条 developer 消息的已有折叠规则保持不变，其他角色、提供商、非完整标签块和带图片消息保持原有显示方式

#### Scenario: Codex Ponytail 指令默认折叠
- **WHEN** WPF 或 Avalonia 渲染不含图片的 Codex `developer` 消息，且 `content[0]` 的类型为 `input_text`、`text` 以 `PONYTAIL MODE ACTIVE` 开头
- **THEN** 每次出现均以 `developer` 为标题默认折叠，保留时间，点击可展开查看完整正文
- **AND** 仅在正文中间或后续项出现该前缀时，不触发此规则

#### Scenario: 错误消息样式
- **WHEN** WPF 或 Avalonia 渲染 role=error 的消息，包括 Codex 任务完成事件中的错误
- **THEN** 在原消息位置直接显示红色错误文字，并保留完整错误正文和发生时间

### Requirement: 工具调用与结果配对显示
WPF 与 Avalonia SHALL 将 Claude Code 和 Codex 的普通工具调用及对应结果显示为同一个工具组，使用调用 ID 配对，并按调用在消息流中的顺序排列。

#### Scenario: 并行工具结果乱序返回
- **WHEN** 同时发起多个工具调用，结果以不同顺序返回
- **THEN** 每个工具组显示工具名称、调用参数和该 ID 对应的结果，结果不再单独插入消息流；同名工具也分别配对
- **AND** 保留调用和结果各自的时间、错误标记，以及普通消息的相对顺序

#### Scenario: 无法唯一配对
- **WHEN** 调用或结果缺少 ID、没有对应记录，或同一 ID 出现多个调用或多个结果
- **THEN** 不按名称、时间或相邻位置猜测配对，保留各条记录；无法匹配的调用显示“未找到对应结果”

#### Scenario: Claude Code 任务卡片去重
- **WHEN** `TaskCreate` 或 `TaskUpdate` 的结果已体现在计划卡片中，且调用与结果唯一配对、结果不含图片
- **THEN** 只显示卡片，不重复显示调用和结果的文字工具组；失败或未生成卡片的调用仍按原规则显示

#### Scenario: Claude Code PowerShell 调用换行
- **WHEN** 展开 Claude Code 的 PowerShell 工具组
- **THEN** 调用参数中的 JSON 换行转义 `\n` 和 `\r\n` 显示为实际换行，保留空行、缩进和转义的反斜杠，结果原文不变

#### Scenario: Codex exec 折叠标题摘要
- **WHEN** 显示 Codex 的 exec 或 functions.exec 工具组
- **THEN** 标题使用“工具 · 摘要”，不显示外层 exec 或 functions.exec 名称；摘要显示脚本内直接调用的工具名称，exec_command 的字面量 cmd 同时显示命令摘要，多个调用按脚本顺序列出
- **AND** 忽略注释和字符串中的示例调用；没有识别到工具时显示脚本开头，摘要合并空白并在超过 80 字符时添加省略号
- **AND** 摘要为空时标题仅显示“工具”
- **AND** 不执行脚本、不推算动态参数，展开后的完整调用、结果、配对和其他工具标题保持不变

#### Scenario: 工具组中的空结果与图片
- **WHEN** 对应结果为空或含有图片
- **THEN** 空结果仍与调用成组，图片结果在组内默认展开并支持原有预览操作；纯文本工具组默认折叠
- **AND** 展开时才创建纯文本内容控件，切换或关闭详情时沿用原有图片释放机制

### Requirement: 助手回复 Markdown 渲染
WPF 与 Avalonia 的会话详情 SHALL 渲染助手回复中的标题、强调、列表、引用、代码块、链接和表格，并支持选择与复制文本。

#### Scenario: Markdown 回复
- **WHEN** role=assistant 的正文包含 Markdown 格式
- **THEN** 使用富文本呈现格式，保留消息角色、时间和已有图片附件
- **AND** 正文中的 `\$` 转义显示为 `$`，代码块与行内代码保持原样
- **AND** 加粗、斜体或删除线中夹有行内代码或链接时，两侧文字照常显示强调样式且不显示星号，代码与链接本身不加强调

#### Scenario: 复制原始 Markdown
- **WHEN** 用户在助手的 Markdown 回复正文或代码块上右键并点击“复制原始markdown”
- **THEN** 将该条回复的完整原始 Markdown 正文复制到剪贴板，保留格式标记、缩进、换行与空白，不附加角色和时间
- **AND** 保留已有选中文字的复制功能，复制失败时提示错误

#### Scenario: Claude Code 超长 API 错误
- **WHEN** Claude Code 助手消息的顶层 `isApiErrorMessage` 为 `true`，且正文超过 8192 个 UTF-16 代码单元
- **THEN** WPF 与 Avalonia 仅以纯文本显示首行，最多保留 256 个 UTF-16 代码单元并追加省略号，不拆开代理对，不解析整条错误的 Markdown
- **AND** 在摘要上右键选择“复制全文”可复制完整错误正文，仍可选择和复制摘要；短错误和普通回复沿用原有显示方式

#### Scenario: 纯文本及其他消息
- **WHEN** 助手回复为纯文本，或消息角色为 user、tool、developer、error
- **THEN** 继续使用原有文本显示方式，保留原始正文、换行与空白，不修改会话文件

#### Scenario: 打开回复中的链接
- **WHEN** 用户点击 Markdown 链接
- **THEN** 仅允许打开 HTTP 或 HTTPS 网页，禁止启动本地文件或自定义协议，打开失败时提示错误

### Requirement: Codex 计划更新显示
WPF 与 Avalonia SHALL 在会话详情中按原始消息顺序直接显示计划更新，使用浅色圆角卡片、Updated Plan 标题和分段进度条，文本支持选择与复制。

#### Scenario: 显示计划说明与步骤
- **WHEN** 计划包含 explanation 和多个步骤
- **THEN** 标题下的进度条按步骤顺序显示等宽分段，completed 为绿色，in_progress 为蓝色，pending 为浅灰色；分段数量随步骤数量变化
- **AND** 进度条下以斜体显示说明，步骤列表与标题左侧对齐；pending 使用 ○，in_progress 使用 ▶ 和蓝色加粗文字，completed 使用 ✓
- **AND** 保留计划时间供悬停查看，缺少说明时不保留空说明行

#### Scenario: 多次更新计划
- **WHEN** 会话中多次调用 update_plan
- **THEN** 每次更新在对应位置显示当时的完整计划，不覆盖历史计划，也不折叠为普通工具结果

### Requirement: 以管理员身份恢复会话
WPF 与 Avalonia 在 Windows 上恢复 Codex、Claude Code 或 Grok 会话时 SHALL 请求管理员权限，使用 `-w 0 new-tab` 在最近使用的管理员 Windows Terminal 窗口中新增 PowerShell 标签页并执行对应恢复命令。

#### Scenario: 恢复三个 Agent 的会话
- **WHEN** 用户选中 Codex、Claude Code 或 Grok 会话并点击“恢复”
- **THEN** Windows 请求管理员授权，授权后在最近使用的管理员终端窗口中新增标签页并执行该 Agent 的恢复命令
- **AND** 保留所选会话的 Session ID 和项目工作目录

#### Scenario: 没有管理员终端窗口
- **WHEN** 当前没有可复用的管理员 Windows Terminal 窗口
- **THEN** Windows Terminal 新建管理员窗口承载该标签页，不将管理员会话加入普通权限窗口

#### Scenario: 拒绝管理员授权或启动失败
- **WHEN** 用户取消 Windows 管理员授权或终端启动失败
- **THEN** 系统显示恢复失败原因，不降级为普通权限启动

#### Scenario: 使用 Windows Terminal 应用别名
- **WHEN** Windows Terminal 在当前用户的 WindowsApps 目录中提供 wt.exe 应用别名
- **THEN** 系统使用该别名的完整路径请求管理员启动，避免名称解析到 App Paths 中的安装路径后未执行命令

#### Scenario: 在非 Windows 平台恢复会话
- **WHEN** 用户在 macOS 或 Linux 上点击“恢复”
- **THEN** 保持原有终端启动方式和恢复命令，不请求 Windows 管理员权限

### Requirement: 删除会话交互
右侧页眉的“删除”按钮 SHALL 弹出确认对话框，Windows 文案说明移入回收站，macOS 文案说明移入废纸篓。确认后回收会话文件并刷新列表。Codex 的确认文案 SHALL 说明同时回收全部子代理和清洗备份。

#### Scenario: 确认删除会话
- **WHEN** 用户点击删除按钮并在确认对话框中确认
- **THEN** 系统调用 DeleteSession 将文件移入系统回收站或废纸篓，Codex 会话同时回收其全部后代子代理及对应清洗备份，然后刷新左侧会话列表并清空右侧详情面板

#### Scenario: 取消删除
- **WHEN** 用户点击删除按钮后在确认对话框中取消
- **THEN** 不执行任何操作

### Requirement: 相对时间显示
会话列表中的时间 SHALL 以相对时间格式显示。

#### Scenario: 不足 1 分钟
- **WHEN** 会话 LastActiveAt 距当前不足 1 分钟
- **THEN** 显示"刚刚"

#### Scenario: 不足 60 分钟
- **WHEN** 会话 LastActiveAt 距当前不足 60 分钟
- **THEN** 显示"X 分钟前"

#### Scenario: 不足 24 小时
- **WHEN** 会话 LastActiveAt 距当前不足 24 小时
- **THEN** 显示"X 小时前"

#### Scenario: 不足 30 天
- **WHEN** 会话 LastActiveAt 距当前不足 30 天
- **THEN** 显示"X 天前"

#### Scenario: 超过 30 天
- **WHEN** 会话 LastActiveAt 距当前超过 30 天
- **THEN** 显示"YYYY/MM/DD"格式日期

### Requirement: 关闭窗口
关闭 SessionWindow SHALL 返回 MainWindow，不影响主程序运行。

#### Scenario: 关闭会话管理窗口
- **WHEN** 用户关闭 SessionWindow
- **THEN** 窗口关闭，MainWindow 保持正常运行

#### Scenario: 释放会话详情内存
- **WHEN** 用户关闭已加载详情或仍在加载的会话窗口
- **THEN** 取消后台扫描和消息读取、停止搜索防抖，并清空会话列表和消息控件的引用
- **AND** 已失效的加载结果不得重新填充已关闭的窗口
- **AND** Avalonia 在切换详情或关闭窗口时释放详情位图，独立的原图预览在关闭时释放自己的位图

#### Scenario: WPF 仅打开列表后关闭
- **WHEN** 用户打开 WPF 会话管理窗口后直接关闭，包括列表仍在加载的情况
- **THEN** 所有后台读取退出后，在界面空闲时执行一次压缩回收，归还扫描和详情占用的临时堆空间
- **AND** 扫描包含大段正文或图片的会话时，避免在共享字符池和 UTF-8 字节池中长期缓存大块记录缓冲

#### Scenario: 大会话读取
- **WHEN** 用户打开包含大量记录的会话
- **THEN** 逐行解析日志，避免同时保留完整日志字符串和解析后的消息

### Requirement: Grok 会话标签切换
切换 Grok 选项卡 SHALL 重新扫描 Grok 会话目录并刷新列表。

#### Scenario: 切换到 Grok 选项卡
- **WHEN** 用户点击 Grok 选项卡
- **THEN** 系统调用 ScanGrokSessions() 并刷新左侧会话列表

### Requirement: 清洗会话交互
WPF 与 Avalonia 的会话详情操作区 SHALL 在选中 Codex 会话时显示“清洗”按钮。

#### Scenario: 清洗所选 Codex 会话
- **WHEN** 用户点击“清洗”
- **THEN** 系统异步清洗点击时选中的会话原文件，期间禁用详情操作按钮，完成后恢复按钮并显示清洗记录数及备份路径
- **AND** 保持选中的会话和现有对话详情，用户可继续点击“恢复”

#### Scenario: 无需清洗或清洗失败
- **WHEN** 会话没有加密记录或清洗发生错误
- **THEN** 系统分别显示无需清洗的提示或失败原因，并恢复详情操作按钮

#### Scenario: 隐藏不适用的清洗按钮
- **WHEN** 未选中会话或选中 Claude Code、Grok 会话
- **THEN** 不显示“清洗”按钮
