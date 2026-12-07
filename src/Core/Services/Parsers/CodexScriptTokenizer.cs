using System.Text.RegularExpressions;

namespace APISwitch.Services.Parsers;

internal static class CodexScriptTokenizer
{
    // 字符串和注释必须整体跳过，避免把命令正文中的示例当成真实调用，或被正文中的括号截断。
    private static readonly Regex ScriptTokens = new(
        """
        (?<literal>"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\x60(?:\\.|[^\x60\\])*\x60)|(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/)|(?<identifier>[A-Za-z_$][\w$]*)|[^\s]
        """,
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static Match[] Tokenize(string script) =>
        ScriptTokens.Matches(script).Where(token => !token.Groups["comment"].Success).ToArray();
}
