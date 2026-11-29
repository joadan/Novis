using System.Collections.Frozen;
using System.Net;
using System.Text;

namespace Novis.Docs;

/// <summary>
/// Highlights code for the docs with a small tokenizer: enough for the C#, JSON and shell snippets
/// in the pages, with no script or library. Tokens are wrapped in <c>span</c>s with a class per kind
/// (<c>k</c> keyword, <c>t</c> type, <c>f</c> method, <c>s</c> string, <c>n</c> number,
/// <c>c</c> comment, <c>p</c> JSON property); everything else is written as escaped text.
/// </summary>
internal static class CodeHighlighter
{
    private static readonly FrozenSet<string> CSharpKeywords = FrozenSet.ToFrozenSet(
    [
        "abstract", "as", "async", "await", "base", "bool", "break", "case", "catch", "class", "const",
        "continue", "default", "do", "double", "else", "enum", "false", "finally", "for", "foreach", "if",
        "in", "init", "int", "interface", "internal", "is", "long", "namespace", "new", "null", "object",
        "out", "override", "params", "private", "protected", "public", "readonly", "record", "required",
        "return", "sealed", "static", "string", "struct", "switch", "this", "throw", "true", "try",
        "typeof", "using", "var", "void", "when", "while", "with", "yield", "get", "set",
    ], StringComparer.Ordinal);

    public static string Highlight(string code, string language) => language switch
    {
        "csharp" or "cs" => CSharp(code),
        "json" => Json(code),
        "powershell" or "pwsh" or "bash" or "sh" => Shell(code),
        _ => WebUtility.HtmlEncode(code),
    };

    private static string CSharp(string code)
    {
        StringBuilder html = new();
        int i = 0;
        while (i < code.Length)
        {
            char c = code[i];
            if (c == '/' && Peek(code, i + 1) == '/')
            {
                int end = code.IndexOf('\n', i);
                end = end < 0 ? code.Length : end;
                Span(html, "c", code[i..end]);
                i = end;
            }
            else if (c == '/' && Peek(code, i + 1) == '*')
            {
                int end = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? code.Length : end + 2;
                Span(html, "c", code[i..end]);
                i = end;
            }
            else if (c == '"' || ((c == '$' || c == '@') && Peek(code, i + 1) == '"') || (c == '$' && Peek(code, i + 1) == '@' && Peek(code, i + 2) == '"'))
            {
                int start = i;
                bool verbatim = false;
                while (code[i] != '"')
                {
                    verbatim |= code[i] == '@';
                    i++;
                }

                if (code.AsSpan(i).StartsWith("\"\"\""))
                {
                    int end = code.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    i = end < 0 ? code.Length : end + 3;
                }
                else
                {
                    i++;
                    while (i < code.Length && code[i] != '"' && code[i] != '\n')
                    {
                        i += !verbatim && code[i] == '\\' ? 2 : 1;
                    }

                    i = Math.Min(code.Length, i + 1);
                }

                Span(html, "s", code[start..i]);
            }
            else if (c == '\'' && i + 2 < code.Length)
            {
                int end = code.IndexOf('\'', i + (code[i + 1] == '\\' ? 3 : 2));
                end = end < 0 || end - i > 6 ? i + 1 : end + 1;
                Span(html, "s", code[i..end]);
                i = end;
            }
            else if (char.IsDigit(c))
            {
                int start = i;
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] is '.' or '_'))
                {
                    i++;
                }

                Span(html, "n", code[start..i]);
            }
            else if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] == '_'))
                {
                    i++;
                }

                string word = code[start..i];
                int next = i;
                while (next < code.Length && code[next] == ' ')
                {
                    next++;
                }

                if (CSharpKeywords.Contains(word))
                {
                    Span(html, "k", word);
                }
                else if (Peek(code, next) == '(' || (Peek(code, next) == '<' && char.IsUpper(word[0]) && IsGenericCall(code, next)))
                {
                    Span(html, char.IsUpper(word[0]) && IsAfterNewOrAttribute(code, start) ? "t" : "f", word);
                }
                else if (char.IsUpper(word[0]))
                {
                    Span(html, "t", word);
                }
                else
                {
                    html.Append(WebUtility.HtmlEncode(word));
                }
            }
            else
            {
                html.Append(WebUtility.HtmlEncode(c.ToString()));
                i++;
            }
        }

        return html.ToString();
    }

    private static string Json(string code)
    {
        StringBuilder html = new();
        int i = 0;
        while (i < code.Length)
        {
            char c = code[i];
            if (c == '"')
            {
                int start = i++;
                while (i < code.Length && code[i] != '"')
                {
                    i += code[i] == '\\' ? 2 : 1;
                }

                i = Math.Min(code.Length, i + 1);
                int next = i;
                while (next < code.Length && char.IsWhiteSpace(code[next]))
                {
                    next++;
                }

                Span(html, Peek(code, next) == ':' ? "p" : "s", code[start..i]);
            }
            else if (char.IsDigit(c) || (c == '-' && char.IsDigit(Peek(code, i + 1))))
            {
                int start = i++;
                while (i < code.Length && (char.IsDigit(code[i]) || code[i] is '.' or 'e' or 'E' or '+' or '-'))
                {
                    i++;
                }

                Span(html, "n", code[start..i]);
            }
            else if (char.IsLetter(c))
            {
                int start = i;
                while (i < code.Length && char.IsLetter(code[i]))
                {
                    i++;
                }

                Span(html, "k", code[start..i]);
            }
            else
            {
                html.Append(WebUtility.HtmlEncode(c.ToString()));
                i++;
            }
        }

        return html.ToString();
    }

    private static string Shell(string code)
    {
        StringBuilder html = new();
        foreach (string line in code.Split('\n'))
        {
            if (html.Length > 0)
            {
                html.Append('\n');
            }

            int hash = line.IndexOf('#');
            if (line.TrimStart().StartsWith('#'))
            {
                Span(html, "c", line);
            }
            else if (hash > 0 && line[hash - 1] == ' ')
            {
                html.Append(WebUtility.HtmlEncode(line[..hash]));
                Span(html, "c", line[hash..]);
            }
            else
            {
                html.Append(WebUtility.HtmlEncode(line));
            }
        }

        return html.ToString();
    }

    private static bool IsGenericCall(string code, int lessThan)
    {
        int close = code.IndexOf('>', lessThan);
        return close > 0 && close - lessThan < 60 && Peek(code, close + 1) == '(';
    }

    private static bool IsAfterNewOrAttribute(string code, int start)
    {
        int i = start - 1;
        while (i >= 0 && code[i] == ' ')
        {
            i--;
        }

        return (i >= 0 && code[i] == '[') || (i >= 2 && code.AsSpan(i - 2, 3).SequenceEqual("new"));
    }

    private static char Peek(string code, int index) => index < code.Length ? code[index] : '\0';

    private static void Span(StringBuilder html, string kind, string text) =>
        html.Append("<span class=\"").Append(kind).Append("\">").Append(WebUtility.HtmlEncode(text)).Append("</span>");
}
