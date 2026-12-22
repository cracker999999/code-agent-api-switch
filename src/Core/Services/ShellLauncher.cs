using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace APISwitch.Services;

public enum OpenDirectoryStatus
{
    Ok,
    NotFound,
    Failed,
}

public readonly record struct OpenDirectoryResult(OpenDirectoryStatus Status, string? ErrorMessage);

public enum OpenTerminalStatus
{
    Ok,
    Failed,
}

public readonly record struct OpenTerminalResult(OpenTerminalStatus Status, string? ErrorMessage);

public static class ShellLauncher
{
    // 用系统 shell 打开目录：Windows 走 explorer，macOS 走 open，Linux 走 xdg-open。
    public static OpenDirectoryResult OpenDirectory(string? path, string? selectFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new OpenDirectoryResult(OpenDirectoryStatus.NotFound, null);
        }

        var trimmed = path.Trim();
        if (!Directory.Exists(trimmed))
        {
            return new OpenDirectoryResult(OpenDirectoryStatus.NotFound, null);
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = trimmed,
                UseShellExecute = true,
            };
            // 文件已被删除时仍打开目录；只有文件存在时才请求文件管理器选中它。
            if (File.Exists(selectFilePath))
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    // 由 Windows Shell 定位并激活窗口，避免 explorer.exe 转交请求后丢失前台焦点。
                    var itemIdList = IntPtr.Zero;
                    try
                    {
                        SHParseDisplayName(Path.GetFullPath(selectFilePath), IntPtr.Zero, out itemIdList, 0, out _);
                        SHOpenFolderAndSelectItems(itemIdList, 0, IntPtr.Zero, 0);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(itemIdList);
                    }

                    return new OpenDirectoryResult(OpenDirectoryStatus.Ok, null);
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    startInfo.FileName = "/usr/bin/open";
                    startInfo.ArgumentList.Add("-R");
                    startInfo.ArgumentList.Add(Path.GetFullPath(selectFilePath));
                }
                // shortcut: Linux 暂时只打开目录，需选中文件时接入文件管理器的定位接口。
            }

            Process.Start(startInfo);
            return new OpenDirectoryResult(OpenDirectoryStatus.Ok, null);
        }
        catch (Exception ex)
        {
            return new OpenDirectoryResult(OpenDirectoryStatus.Failed, ex.Message);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHParseDisplayName(string name, IntPtr bindContext, out IntPtr itemIdList,
        uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHOpenFolderAndSelectItems(IntPtr itemIdList, uint itemCount, IntPtr items, uint flags);

    public static OpenTerminalResult OpenTerminalCommand(string command, string? workingDirectory = null, string? tabColor = null)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return new OpenTerminalResult(OpenTerminalStatus.Failed, "命令不能为空");
        }

        var normalizedWorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Environment.CurrentDirectory
            : workingDirectory.Trim();

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // ShellExecute 可能把 wt.exe 解析到 App Paths 中的安装路径；商店版应通过应用别名启动。
                var terminalPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WindowsApps", "wt.exe");
                // Windows 这里必须传真实目录，不能传 %V 这类仅限资源管理器上下文菜单的占位符。
                // 在最近使用的管理员终端中新增标签页；没有管理员窗口时由 Windows Terminal 新建。
                var startInfo = new ProcessStartInfo
                {
                    FileName = File.Exists(terminalPath) ? terminalPath : "wt.exe",
                    ArgumentList =
                    {
                        "-w", "0", "new-tab", "-d", normalizedWorkingDirectory,
                        "pwsh.exe", "-NoExit", "-Command", command,
                    },
                    UseShellExecute = true,
                    Verb = "runas",
                };
                if (!string.IsNullOrWhiteSpace(tabColor))
                {
                    startInfo.ArgumentList.Insert(5, "--tabColor");
                    startInfo.ArgumentList.Insert(6, tabColor);
                }
                Process.Start(startInfo);
                return new OpenTerminalResult(OpenTerminalStatus.Ok, null);
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var terminalCommand = $"cd {ShellQuote(normalizedWorkingDirectory)}; clear; exec {command}";
                // 与 MacFinderActions 保持一致：先通过系统服务创建 Terminal 标签页，避免命令进入当前忙碌会话。
                var openedTerminalTab = TryOpenMacTerminalTab(normalizedWorkingDirectory);
                var appleScript = openedTerminalTab
                    ? $"""
                      tell application id "com.apple.Terminal"
                          activate
                          delay 0.3
                          do script "{EscapeAppleScriptString(terminalCommand)}" in front window
                      end tell
                      """
                    : $"""
                      tell application id "com.apple.Terminal"
                          activate
                          do script "{EscapeAppleScriptString(terminalCommand)}"
                      end tell
                      """;
                var startInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/osascript",
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("-e");
                startInfo.ArgumentList.Add(appleScript);

                Process.Start(startInfo);
                return new OpenTerminalResult(OpenTerminalStatus.Ok, null);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "sh",
                Arguments = "-lc \"" + command.Replace("\"", "\\\"") + "\"",
                WorkingDirectory = normalizedWorkingDirectory,
                UseShellExecute = false,
            });
            return new OpenTerminalResult(OpenTerminalStatus.Ok, null);
        }
        catch (Exception ex)
        {
            return new OpenTerminalResult(OpenTerminalStatus.Failed, ex.Message);
        }
    }

    private static bool TryOpenMacTerminalTab(string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "/usr/bin/osascript",
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add("JavaScript");
        startInfo.ArgumentList.Add("-e");
        startInfo.ArgumentList.Add(OpenMacTerminalTabScript);
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(workingDirectory);

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 && string.Equals(output.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    private const string OpenMacTerminalTabScript = """
        ObjC.import("AppKit");
        ObjC.import("Foundation");

        function run(argv) {
            const directory = argv[0];
            const pasteboard = $.NSPasteboard.pasteboardWithName("com.leen.APISwitch.terminal-tab");
            pasteboard.clearContents;

            const item = $.NSPasteboardItem.alloc.init;
            const directoryUrl = $.NSURL.fileURLWithPathIsDirectory(directory, true);
            item.setStringForType(directoryUrl.absoluteString, $.NSPasteboardTypeFileURL);
            item.setStringForType(directory, $.NSPasteboardTypeString);

            const objects = $.NSArray.arrayWithObject(item);
            if (!pasteboard.writeObjects(objects)) {
                return "false";
            }

            return $.NSPerformService("New Terminal Tab at Folder", pasteboard) ? "true" : "false";
        }
        """;

    private static string EscapeAppleScriptString(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static string ShellQuote(string value)
    {
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }
}
