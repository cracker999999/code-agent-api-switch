在 Windows 上运行无需额外测试依赖的内存回归自检：

```pwsh
dotnet run --project tests/APISwitch.Tests -c Release
dotnet run --project tests/APISwitch.Tests -c Release -p:SessionUi=Avalonia
```

测量 WPF 默认 Codex 列表的实际打开、关闭内存（不选择会话，不由测试手动触发 GC）：

```pwsh
dotnet run --project tests/APISwitch.Tests -c Release -- --measure-session-list
```

该模式只读扫描本机 Codex 日志，连续三次完成加载后关闭，并验证加载中直接关闭也能回收窗口。

测量 WPF 详情的关闭回收（测试不额外触发 GC）：

```pwsh
dotnet run --project tests/APISwitch.Tests -c Release -- --measure-session-details
```

该模式连续三次加载包含约 40 MB 工具文本的详情，覆盖未进入可视区域的消息，记录工作集、私有内存和托管堆。长弱引用检查确保正文在终结器处理后也已释放。

默认自检从临时 JSONL 验证 Claude 和 Codex 工具配对，覆盖同名并行调用、逆序结果、普通消息混排、自定义工具、空结果、错误和图片；缺失或重复 ID 时不得错配或丢失记录。Codex exec 标题另覆盖命令摘要、多个调用、注释和字符串排除、动态参数及长摘要截断。另检查计划的三种状态、Markdown 中 `\$` 转义和夹有代码、链接的强调的显示、读取取消和文件释放，并创建不可见窗口，连续三次加载 Markdown、含图片的工具组、普通工具消息和计划后切换、关闭，用弱引用确认窗口、虚拟化控件和消息集合可回收。Avalonia 额外检查切换和关闭时位图已释放。

测试用普通 Window 承载 SessionView，关闭时调用 DisposeView 并清空窗口内容，直接检查视图的防抖、消息和图片清理。视图构造时会按正常流程扫描本机 Grok 会话目录，测试关闭时取消扫描，不修改会话文件。测试中的强制 GC 仅用于检查对象引用，不用于降低任务管理器显示的工作集。
