using System.Text;

namespace GameLauncher.Scanners;

/// <summary>Minimal parser for Valve's text KeyValues format (.vdf / .acf).</summary>
internal sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? this[string key] => Values.TryGetValue(key, out var v) ? v : null;
    public VdfNode? Child(string key) => Children.TryGetValue(key, out var c) ? c : null;

    public static VdfNode Parse(string text)
    {
        int i = 0;
        var root = new VdfNode();
        ParseInto(root, text, ref i);
        return root;
    }

    private static void ParseInto(VdfNode node, string s, ref int i)
    {
        while (true)
        {
            var key = NextToken(s, ref i);
            if (key is null || key == "}") return;
            var next = NextToken(s, ref i);
            if (next is null) return;
            if (next == "{")
            {
                var child = new VdfNode();
                ParseInto(child, s, ref i);
                node.Children[key] = child;
            }
            else
            {
                node.Values[key] = next;
            }
        }
    }

    private static readonly char[] QuoteOrEscape = ['"', '\\'];

    private static string? NextToken(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c is '{' or '}') { i++; return c == '{' ? "{" : "}"; }
            if (c == '"')
            {
                i++;
                // Most tokens have no escapes: cut them straight out of the text.
                var end = s.IndexOfAny(QuoteOrEscape, i);
                if (end < 0 || s[end] == '"')
                {
                    var plain = end < 0 ? s[i..] : s[i..end];
                    i = end < 0 ? s.Length : end + 1;
                    return plain;
                }
                var sb = new StringBuilder();
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        i++;
                        sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', _ => s[i] });
                    }
                    else sb.Append(s[i]);
                    i++;
                }
                i++; // closing quote
                return sb.ToString();
            }
            // unquoted token
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) i++;
            return s[start..i];
        }
        return null;
    }
}
