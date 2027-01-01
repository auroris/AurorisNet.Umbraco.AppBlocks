using AurorisNet.AppBlocks.Connections;

namespace AurorisNet.AppBlocks.SqlWorkspace;

/// <summary>One word, quoted run or symbol of code. Comments and white space are no tokens.</summary>
/// <param name="Depth">How many parentheses are open around it.</param>
/// <param name="Separator">A line a database's own client ends a batch or block with: <c>GO</c> on SQL Server, <c>/</c> on Oracle.</param>
internal readonly record struct SqlToken(string Text, int Start, int End, int Depth, bool Quoted = false, bool Separator = false)
{
    public bool Is(string word) => !Quoted && word.Equals(Text, StringComparison.OrdinalIgnoreCase);
    public bool IsAny(params ReadOnlySpan<string> words)
    {
        foreach (var word in words) if (Is(word)) return true;
        return false;
    }
}

/// <summary>A statement, or on SQL Server a batch, as one command runs it.</summary>
/// <param name="Start">Where it starts in the editor's text.</param>
/// <param name="Tokens">Its tokens, with positions in the editor's text.</param>
/// <param name="Block">A PL/SQL unit, whose closing semicolon belongs to it.</param>
internal sealed record SqlStatement(string Text, int Start, int End, IReadOnlyList<SqlToken> Tokens, bool Block)
{
    private static readonly string[] Starters = ["SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "DECLARE", "EXEC", "EXECUTE", "IF", "WHILE", "BEGIN", "RETURN", "PRINT"];

    public string Verb { get; } = Tokens.FirstOrDefault(token => token is { Text: not "(" }).Text?.ToUpperInvariant() ?? "";

    /// <summary>A statement that makes, changes or removes an object. On every database but SQL Server its text is sent as written, since <c>:NEW</c> in a trigger is no bind variable.</summary>
    public bool Defines => Verb is "CREATE" or "ALTER" or "DROP";

    /// <summary>A statement that Oracle commits by itself, along with everything before it.</summary>
    public bool CommitsOnOracle => Defines || Verb is "TRUNCATE" or "RENAME" or "GRANT" or "REVOKE" or "COMMENT" or "ANALYZE" or "AUDIT" or "NOAUDIT" or "FLASHBACK" or "PURGE";

    /// <summary>Whether it ends a transaction itself, which would keep the changes of a trial.</summary>
    public bool Commits => !Defines && (Tokens.Any(token => token.IsAny("COMMIT", "ROLLBACK")) || Verb is "END");

    /// <summary>Whether it may leave a transaction open.</summary>
    public bool OpensTransaction => !Defines && (Verb is "START" or "SAVEPOINT" or "BEGIN" || Tokens.Any(token => token.IsAny("TRAN", "TRANSACTION", "IMPLICIT_TRANSACTIONS")));

    /// <summary>Whether it changes settings of the connection itself, which SQLite and Oracle would keep for whatever uses the connection next.</summary>
    public bool ChangesSession => Verb is "PRAGMA" or "ATTACH" or "SET" || Defines && Tokens.Take(5).Any(token => token.IsAny("SESSION", "TEMP", "TEMPORARY"));

    /// <summary>Whether the number of rows a provider reports is one it wrote. SQLite repeats the last one after a statement that writes none.</summary>
    public bool Writes => !Defines && Tokens.Any(token => token.IsAny("INSERT", "UPDATE", "DELETE", "MERGE", "REPLACE", "EXEC", "EXECUTE", "CALL") || token.Is("BEGIN") && Tokens.Any(other => other.Is("END")));

    /// <summary>Whether it is one query that writes nothing, so its rows need not be read to the end.</summary>
    public bool OnlyReads => Verb is "SELECT" or "WITH" or "VALUES" or "TABLE"
        && !Tokens.Any(token => token.IsAny("INSERT", "UPDATE", "DELETE", "MERGE", "INTO", "EXEC", "EXECUTE"))
        && !Tokens.Take(Tokens.Count - 1).Any(token => token.Is(";"))
        && Tokens.Where((token, index) => token.Depth == 0 && token.Is("SELECT")
            && !(index > 0 && Tokens[index - 1].IsAny("UNION", "ALL", "DISTINCT", "EXCEPT", "INTERSECT", "MINUS"))).Count() <= 1;

    /// <summary>
    /// The first UPDATE or DELETE that would run with no WHERE of its own, wherever it stands in the statement: alone, in a common table
    /// expression, in a block or after another statement. Null when there is none.
    /// </summary>
    public string? Unfiltered()
    {
        if (Defines || Verb is "GRANT" or "REVOKE" || Verb == "EXPLAIN" && !Tokens.Any(token => token.Is("ANALYZE"))) return null;
        for (var i = 0; i < Tokens.Count; i++)
        {
            var verb = Tokens[i];
            if (!verb.IsAny("UPDATE", "DELETE") || i > 0 && Tokens[i - 1].IsAny("FOR", "ON", "KEY", ".")) continue;
            // What follows in MERGE and ON CONFLICT DO UPDATE, which choose their rows by matching, and UPDATE STATISTICS.
            if (i + 1 == Tokens.Count || Tokens[i + 1].IsAny("SET", "WHEN", "STATISTICS", ";", "OUTPUT", "RETURNING", "WHERE", "(", ")", ",")) continue;
            var filtered = false;
            var end = i + 1;
            for (; end < Tokens.Count && !filtered; end++)
            {
                var token = Tokens[end];
                if (token.Depth < verb.Depth || token.Depth == verb.Depth && (token.Is(";") || token.IsAny(Starters))) break;
                filtered = token.Depth == verb.Depth && token.Is("WHERE");
            }
            if (!filtered) return Text[(verb.Start - Start)..(Tokens[end - 1].End - Start)];
        }
        return null;
    }
}

/// <summary>
/// Finds the statements in an editor's text as the chosen database's own client does. SQLite and PostgreSQL end a statement at a
/// semicolon outside a trigger's or function's body. Oracle ends a PL/SQL unit at a line with only <c>/</c>. SQL Server ends a batch at
/// a line with only <c>GO</c>.
/// </summary>
internal static class SqlScript
{
    /// <summary>
    /// What Run runs: the statements of a selection in order, or, when <paramref name="from"/> and <paramref name="to"/> are the same
    /// place, the statement there. A selection on SQL Server runs as whole batches, so a variable declared in it is known to all of it.
    /// </summary>
    public static IReadOnlyList<SqlStatement> Choose(string sql, int from, int to, DatabaseDialect dialect)
    {
        (from, to) = (Math.Clamp(Math.Min(from, to), 0, sql.Length), Math.Clamp(Math.Max(from, to), 0, sql.Length));
        if (from != to) return Split(sql, from, to, dialect, batches: dialect == DatabaseDialect.SqlServer);
        var all = Split(sql, 0, sql.Length, dialect);
        // The cursor belongs to a statement up to the end of the line it finishes on, and after that to the next one.
        var at = all.FirstOrDefault(statement => {
            var line = sql.IndexOf('\n', statement.End);
            return from <= (line < 0 ? sql.Length : line);
        }) ?? all.LastOrDefault();
        return at is null ? [] : [at];
    }

    internal static IReadOnlyList<SqlStatement> Split(string sql, DatabaseDialect dialect) => Split(sql, 0, sql.Length, dialect);

    private static List<SqlStatement> Split(string sql, int from, int to, DatabaseDialect dialect, bool batches = false)
    {
        var tokens = Lex(sql, from, to, dialect);
        var statements = new List<SqlStatement>();
        var first = -1;
        var nesting = 0;
        var (whole, nests, plsql) = (false, false, false);
        void Close(int last)
        {
            if (first >= 0)
            {
                var part = tokens.GetRange(first, last - first + 1);
                statements.Add(new(sql[part[0].Start..part[^1].End], part[0].Start, part[^1].End, part, plsql));
            }
            first = -1;
            nesting = 0;
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Separator) { Close(i - 1); continue; }
            if (first < 0)
            {
                if (token.Is(";")) continue;
                first = i;
                (whole, nests, plsql) = Shape(tokens, i, dialect);
                whole |= batches;
            }
            if (whole) continue;
            var next = i + 1 < tokens.Count ? tokens[i + 1] : default;
            if (nests)
            {
                if (token.Is("CASE") || token.Is("BEGIN") && !next.IsAny("TRAN", "TRANSACTION", "DISTRIBUTED", "DIALOG", "CONVERSATION")) nesting++;
                else if (token.Is("END") && !next.Is("CONVERSATION") && nesting > 0) nesting--;
            }
            if (token.Is(";") && token.Depth == 0 && nesting == 0 && !(dialect == DatabaseDialect.SqlServer && next.Is("ELSE"))) Close(i);
        }
        Close(tokens.Count - 1);
        return statements;
    }

    /// <summary>How the statement starting at <paramref name="first"/> ends: only at a separator, or at a semicolon outside BEGIN and END.</summary>
    private static (bool Whole, bool Nests, bool PlSql) Shape(List<SqlToken> tokens, int first, DatabaseDialect dialect)
    {
        var oracle = dialect is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        var i = first;
        SqlToken At(int index) => index < tokens.Count ? tokens[index] : default;
        if (oracle && (At(i).IsAny("BEGIN", "DECLARE", "<") || At(i).Is("WITH") && At(i + 1).IsAny("FUNCTION", "PROCEDURE"))) return (true, false, true);
        var creates = At(i).Is("CREATE") || dialect == DatabaseDialect.SqlServer && At(i).Is("ALTER");
        if (!creates) return (false, dialect == DatabaseDialect.SqlServer, false);
        i++;
        while (At(i).IsAny("OR", "REPLACE", "ALTER", "EDITIONABLE", "NONEDITIONABLE", "TEMP", "TEMPORARY")) i++;
        var kind = At(i);
        return dialect switch {
            _ when oracle => kind.IsAny("PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "TYPE", "LIBRARY") ? (true, false, true) : (false, false, false),
            DatabaseDialect.SqlServer => (kind.IsAny("PROCEDURE", "PROC", "FUNCTION", "TRIGGER"), true, false),
            DatabaseDialect.Postgres => (false, kind.IsAny("PROCEDURE", "FUNCTION"), false),
            _ => (false, kind.Is("TRIGGER"), false),
        };
    }

    private static List<SqlToken> Lex(string sql, int from, int to, DatabaseDialect dialect)
    {
        var tokens = new List<SqlToken>();
        var depth = 0;
        var nestedComments = dialect is DatabaseDialect.SqlServer or DatabaseDialect.Postgres;
        var brackets = dialect is DatabaseDialect.SqlServer or DatabaseDialect.Sqlite;
        var oracle = dialect is DatabaseDialect.Oracle or DatabaseDialect.Oracle11g;
        char At(int index) => index >= from && index < to ? sql[index] : '\0';
        static bool Word(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';
        int Until(string text, int start)
        {
            var end = sql.IndexOf(text, start, to - start, StringComparison.Ordinal);
            return end < 0 ? to : end + text.Length;
        }
        bool AloneOnLine(int start, int end)
        {
            for (var i = start - 1; i >= 0 && sql[i] != '\n'; i--) if (!char.IsWhiteSpace(sql[i])) return false;
            for (var i = end; i < sql.Length && sql[i] != '\n'; i++) if (!char.IsWhiteSpace(sql[i])) return false;
            return true;
        }
        for (var i = from; i < to;)
        {
            var c = sql[i];
            var start = i;
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && At(i + 1) == '-') { i = Until("\n", i); continue; }
            if (c == '/' && At(i + 1) == '*')
            {
                var open = 1;
                for (i += 2; i < to && open > 0;)
                {
                    if (At(i) == '*' && At(i + 1) == '/') { open--; i += 2; }
                    else if (nestedComments && At(i) == '/' && At(i + 1) == '*') { open++; i += 2; }
                    else i++;
                }
                i = Math.Min(i, to);
                continue;
            }
            if (dialect == DatabaseDialect.Postgres && c == '$')
            {
                var tag = i + 1;
                while (Word(At(tag)) && At(tag) != '$') tag++;
                if (At(tag) == '$' && !char.IsDigit(At(i + 1)))
                {
                    i = Until(sql[i..(tag + 1)], tag + 1);
                    tokens.Add(new(sql[start..i], start, i, depth, Quoted: true));
                    continue;
                }
            }
            var literal = oracle && c is 'n' or 'N' && At(i + 1) is 'q' or 'Q' ? i + 1 : i;
            if (oracle && At(literal) is 'q' or 'Q' && At(literal + 1) == '\'' && literal + 2 < to)
            {
                var close = At(literal + 2) switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var same => same };
                i = Until($"{close}'", literal + 3);
                tokens.Add(new(sql[start..i], start, i, depth, Quoted: true));
                continue;
            }
            if (c is '\'' or '"' or '`' || brackets && c == '[')
            {
                var close = c == '[' ? ']' : c;
                // PostgreSQL's E'...' takes a backslash as an escape; its E was read as a word of its own just before.
                var escapes = dialect == DatabaseDialect.Postgres && c == '\'' && tokens.Count > 0 && tokens[^1].End == i && tokens[^1].Is("E");
                for (i++; i < to; i++)
                {
                    if (escapes && sql[i] == '\\') i++;
                    else if (sql[i] == close) { if (At(i + 1) != close) break; i++; }
                }
                i = Math.Min(i + 1, to);
                tokens.Add(new(sql[start..i], start, i, depth, Quoted: true));
                continue;
            }
            if (Word(c))
            {
                while (Word(At(i))) i++;
                var word = sql[start..i];
                tokens.Add(new(word, start, i, depth, Separator: dialect == DatabaseDialect.SqlServer && word.Equals("GO", StringComparison.OrdinalIgnoreCase) && AloneOnLine(start, i)));
                continue;
            }
            i++;
            if (c == ')' && depth > 0) depth--;
            tokens.Add(new(c.ToString(), start, i, depth, Separator: oracle && c == '/' && AloneOnLine(start, i)));
            if (c == '(') depth++;
        }
        return tokens;
    }
}
