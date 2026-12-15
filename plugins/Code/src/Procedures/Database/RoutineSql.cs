using AurorisNet.AppBlocks.Connections;
using AurorisNet.AppBlocks.DataSources;

namespace AurorisNet.AppBlocks.Procedures;

/// <summary>Reads a routine header while keeping SQL bodies and quoted text intact.</summary>
internal static class RoutineSql
{
    internal sealed record Header(string Kind, string? Schema, string Name, bool NameQuoted,
        int Start, int End, int Body, string Text);
    internal sealed record Token(string Text, int Start, int End, bool Identifier = false, bool Quoted = false);

    internal static Header Parse(string source, DatabaseDialect dialect)
    {
        var sql = source.Trim();
        if (dialect is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g)
        {
            var lines = sql.Replace("\r\n", "\n").Split('\n');
            if (lines[^1].Trim() == "/") sql = string.Join("\n", lines[..^1]).TrimEnd();
        }
        var tokens = Lex(sql, dialect);
        var i = 0;
        bool Take(string value) => i < tokens.Count && !tokens[i].Quoted &&
            tokens[i].Text.Equals(value, StringComparison.OrdinalIgnoreCase) && ++i > 0;
        if (!Take("CREATE")) throw new ArgumentException("Expected a CREATE routine statement.");
        if (Take("OR") && !Take(dialect == DatabaseDialect.SqlServer ? "ALTER" : "REPLACE"))
            throw new ArgumentException("Invalid routine replacement statement.");
        string kind;
        if (Take("PROCEDURE") || (dialect == DatabaseDialect.SqlServer && Take("PROC"))) kind = "PROCEDURE";
        else if (Take("FUNCTION")) kind = "FUNCTION";
        else throw new ArgumentException("Expected a procedure or table-returning function.");
        if (i >= tokens.Count || !tokens[i].Identifier) throw new ArgumentException("Expected a routine name.");
        var first = tokens[i++];
        var last = first;
        string? schema = null;
        if (Take("."))
        {
            schema = Fold(first, dialect);
            if (i >= tokens.Count || !tokens[i].Identifier) throw new ArgumentException("Expected a qualified routine name.");
            last = tokens[i++];
        }
        if (i >= tokens.Count) throw new ArgumentException("The routine definition is incomplete.");
        for (var j = i; j < tokens.Count; j++)
        {
            var t = tokens[j];
            if (t.Quoted) continue;
            if (t.Text.Equals("GO", StringComparison.OrdinalIgnoreCase) && IsBatchLine(sql, t) || t.Text == "/" && IsLine(sql, t, "/"))
                throw new ArgumentException("Client batch commands are not supported.");
            if (t.Text.Equals("CREATE", StringComparison.OrdinalIgnoreCase) && j + 1 < tokens.Count &&
                (tokens[j + 1].Text.Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase) ||
                 tokens[j + 1].Text.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase) ||
                 tokens[j + 1].Text.Equals("OR", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Only one routine definition is allowed.");
        }
        // PostgreSQL function bodies are normally dollar quoted. A semicolon outside that
        // body terminates the statement and cannot introduce another command.
        if (dialect == DatabaseDialect.Postgres)
        {
            var semi = tokens.FindIndex(i, t => !t.Quoted && t.Text == ";");
            if (semi >= 0 && semi != tokens.Count - 1) throw new ArgumentException("Only one routine definition is allowed.");
        }
        if (dialect == DatabaseDialect.SqlServer)
        {
            // An explicitly delimited body ends at its matching END. Reject a
            // second statement after it, while allowing the paired TRY/CATCH form.
            var begin = tokens.FindIndex(i, t => !t.Quoted && t.Text.Equals("BEGIN", StringComparison.OrdinalIgnoreCase));
            if (begin > 0 && tokens[begin - 1].Text.Equals("AS", StringComparison.OrdinalIgnoreCase))
            {
                var depth = 0;
                for (var j = begin; j < tokens.Count; j++)
                {
                    var t = tokens[j];
                    if (t.Quoted) continue;
                    if (t.Text.Equals("BEGIN", StringComparison.OrdinalIgnoreCase) || t.Text.Equals("CASE", StringComparison.OrdinalIgnoreCase)) depth++;
                    if (!t.Text.Equals("END", StringComparison.OrdinalIgnoreCase) || --depth != 0) continue;
                    var tail = j + 1;
                    if (tail < tokens.Count && tokens[tail].Text.Equals("TRY", StringComparison.OrdinalIgnoreCase))
                    {
                        tail++;
                        if (tail < tokens.Count && tokens[tail].Text.Equals("BEGIN", StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    if (tail < tokens.Count && tokens[tail].Text.Equals("CATCH", StringComparison.OrdinalIgnoreCase)) tail++;
                    while (tail < tokens.Count && tokens[tail].Text == ";") tail++;
                    if (tail < tokens.Count) throw new ArgumentException("Only one routine definition is allowed.");
                    break;
                }
            }
        }
        return new(kind, schema, Fold(last, dialect), last.Quoted, first.Start, last.End, i, sql);
    }

    internal static string Emit(Header header, SqlDialect dialect, string schema, string name, DatabaseDialect kind, bool replace = true)
    {
        var prefix = "CREATE ";
        if (replace) prefix += kind == DatabaseDialect.SqlServer ? "OR ALTER " : "OR REPLACE ";
        return prefix + header.Kind + " " + dialect.Quote(schema) + "." + dialect.Quote(name) + header.Text[header.End..];
    }

    internal static string PostgresDeclaration(Header header)
    {
        var declaration = header.Text[header.End..];
        var tokens = Lex(declaration, DatabaseDialect.Postgres);
        var depth = 0;
        var i = 0;
        for (; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Quoted) continue;
            if (token.Text == "(") depth++;
            if (token.Text == ")" && --depth == 0) break;
        }
        if (i >= tokens.Count) return "";
        var end = tokens[i].End;
        if (i + 2 >= tokens.Count || !tokens[i + 1].Text.Equals("RETURNS", StringComparison.OrdinalIgnoreCase) ||
            tokens[i + 2].Text.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            return declaration[..end].Trim();
        for (i += 2; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (depth == 0 && !token.Quoted && token.Text.ToUpperInvariant() is
                "LANGUAGE" or "TRANSFORM" or "WINDOW" or "IMMUTABLE" or "STABLE" or "VOLATILE" or "LEAKPROOF" or
                "NOT" or "CALLED" or "RETURNS" or "STRICT" or "SECURITY" or "EXTERNAL" or "PARALLEL" or
                "COST" or "ROWS" or "SUPPORT" or "SET" or "AS" or "RETURN" or "BEGIN" or ";")
                break;
            if (!token.Quoted && token.Text == "(") depth++;
            if (!token.Quoted && token.Text == ")") depth--;
            end = token.End;
        }
        return declaration[..end].Trim();
    }

    private static string Fold(Token t, DatabaseDialect d) => t.Quoted ? t.Text : d switch {
        DatabaseDialect.Postgres => t.Text.ToLowerInvariant(),
        DatabaseDialect.Oracle or DatabaseDialect.Oracle11g => t.Text.ToUpperInvariant(),
        _ => t.Text
    };

    private static bool IsLine(string s, Token t, string value)
    {
        var start = s.LastIndexOf('\n', Math.Max(0, t.Start - 1)) + 1;
        var end = s.IndexOf('\n', t.End);
        if (end < 0) end = s.Length;
        return s[start..end].Trim().Equals(value, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBatchLine(string s, Token t)
    {
        var start = s.LastIndexOf('\n', Math.Max(0, t.Start - 1)) + 1;
        var end = s.IndexOf('\n', t.End);
        if (end < 0) end = s.Length;
        var parts = s[start..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length is 1 or 2 && parts[0].Equals("GO", StringComparison.OrdinalIgnoreCase) &&
            (parts.Length == 1 || int.TryParse(parts[1], out _));
    }

    internal static List<Token> Lex(string s, DatabaseDialect dialect)
    {
        var result = new List<Token>();
        for (var p = 0; p < s.Length;)
        {
            var start = p;
            var c = s[p++];
            if (char.IsWhiteSpace(c)) continue;
            if (c == '-' && p < s.Length && s[p] == '-') { while (p < s.Length && s[p] != '\n') p++; continue; }
            if (c == '/' && p < s.Length && s[p] == '*')
            {
                p++;
                var depth = 1;
                while (p < s.Length && depth > 0)
                {
                    if (p + 1 < s.Length && s[p] == '*' && s[p + 1] == '/') { depth--; p += 2; }
                    else if (p + 1 < s.Length && s[p] == '/' && s[p + 1] == '*' && dialect is DatabaseDialect.SqlServer or DatabaseDialect.Postgres) { depth++; p += 2; }
                    else p++;
                }
                if (depth != 0) throw new ArgumentException("Unclosed SQL comment.");
                continue;
            }
            if (c == '$' && dialect == DatabaseDialect.Postgres)
            {
                var endTag = s.IndexOf('$', p);
                if (endTag >= p && s[p..endTag].All(x => char.IsLetterOrDigit(x) || x == '_'))
                {
                    var tag = s[start..(endTag + 1)];
                    var end = s.IndexOf(tag, endTag + 1, StringComparison.Ordinal);
                    if (end < 0) throw new ArgumentException("Unclosed SQL dollar quote.");
                    p = end + tag.Length;
                    result.Add(new(s[start..p], start, p, Quoted: true));
                    continue;
                }
            }
            if (c is '\'' or '"' || c == '[' && dialect == DatabaseDialect.SqlServer)
            {
                var close = c == '[' ? ']' : c;
                var value = new System.Text.StringBuilder();
                var closed = false;
                while (p < s.Length)
                {
                    var x = s[p++];
                    if (x != close) { value.Append(x); continue; }
                    if (p < s.Length && s[p] == close) { value.Append(close); p++; continue; }
                    closed = true; break;
                }
                if (!closed) throw new ArgumentException("Unclosed SQL quote.");
                result.Add(new(value.ToString(), start, p, c != '\'', true));
                continue;
            }
            if (char.IsLetterOrDigit(c) || c is '_' or '@' or '#')
            {
                while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] is '_' or '@' or '$' or '#')) p++;
                result.Add(new(s[start..p], start, p, true));
            }
            else result.Add(new(c.ToString(), start, p));
        }
        return result;
    }
}
