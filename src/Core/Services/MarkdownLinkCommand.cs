using System.Diagnostics;
using System.IO;
using System.Windows.Input;

namespace APISwitch.Services;

public sealed class MarkdownLinkCommand(Action<Exception> onError) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }

    // 会话内容不可信，只允许打开网页或绝对本地文件，禁止启动其他协议。
    public bool CanExecute(object? parameter)
    {
        if (parameter is not string value)
        {
            return false;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            || TryGetLocalFilePath(value, out _);
    }

    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        try
        {
            var value = (string)parameter!;
            var target = Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                ? value
                : TryGetLocalFilePath(value, out var path) ? path : null;
            if (target is not null)
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            onError(ex);
        }
    }

    private static bool TryGetLocalFilePath(string value, out string path)
    {
        path = value;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            path = uri.LocalPath;
        }

        var lineSeparator = path.LastIndexOf(':');
        if (lineSeparator > path.LastIndexOfAny(['/', '\\']) &&
            int.TryParse(path.AsSpan(lineSeparator + 1), out _))
        {
            path = path[..lineSeparator];
        }

        return Path.IsPathFullyQualified(path);
    }
}
