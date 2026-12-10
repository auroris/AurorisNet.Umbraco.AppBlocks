using System.Data;
using System.Data.Common;
using System.Text;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>The bind variables editor SQL may use: facts about the signed-in account, the clock, request parameters, field values and application values, each bound as a parameter.</summary>
public enum BindVariableKind
{
    /// <summary>The external login provider's key for the account, which is not necessarily a Windows SID; null when no external login is linked.</summary>
    UserSid,
    /// <summary>The member's or backoffice user's username.</summary>
    UserName,
    /// <summary>The key the application uses for the account: the member id, or <c>backoffice:</c> and the user id.</summary>
    UserKey,
    UserEmail,
    /// <summary>The Member Group names, or for a backoffice User the User Group names, usable only as <c>IN (:USER_GROUPS)</c>.</summary>
    UserGroups,
    /// <summary>The current date and time as the data source's date-times hold it: the web server's local time, or UTC for a source that keeps UTC.</summary>
    Now,
    /// <summary>The current moment in UTC, bound in the form each dialect compares with stored UTC stamps.</summary>
    NowUtc,
    /// <summary>A query parameter of the form request.</summary>
    Param,
    /// <summary>The current value of another field of the record.</summary>
    Field,
    /// <summary>A value the application's registered <c>IBindVariableProvider</c> computes for the operation, written <c>:APP.name</c>.</summary>
    App,
    /// <summary>A value a backing class passes with its own statement, written <c>:ARG.name</c>; editor SQL has none.</summary>
    Arg,
    /// <summary>
    /// A value Interactive Reports binds for a report with parameters, written <c>:REPORT.name</c>: a parameter, a period's bounds or the
    /// cutoff. Only a row source may use it. In SQL handed to Interactive Reports it is the dialect's own marker with the bare name, which
    /// Interactive Reports binds; everywhere else it binds null.
    /// </summary>
    Report,
}

/// <summary>One bind variable as written, such as <c>:USER_SID</c> or <c>:FIELD.customer</c>.</summary>
public sealed record BindVariable(BindVariableKind Kind, string? Name = null)
{
    private static readonly Dictionary<string, BindVariableKind> Fixed = new(StringComparer.OrdinalIgnoreCase) {
        ["USER_SID"] = BindVariableKind.UserSid, ["USER_NAME"] = BindVariableKind.UserName, ["USER_KEY"] = BindVariableKind.UserKey,
        ["USER_EMAIL"] = BindVariableKind.UserEmail, ["USER_GROUPS"] = BindVariableKind.UserGroups, ["NOW"] = BindVariableKind.Now,
        ["NOW_UTC"] = BindVariableKind.NowUtc,
    };

    public override string ToString() => Kind switch {
        BindVariableKind.Param => ":PARAM." + Name,
        BindVariableKind.Field => ":FIELD." + Name,
        BindVariableKind.App => ":APP." + Name,
        BindVariableKind.Arg => ":ARG." + Name,
        BindVariableKind.Report => ":REPORT." + Name,
        _ => ":" + Fixed.First(pair => pair.Value == Kind).Key,
    };

    /// <summary>Reads a variable written without its colon (<c>USER_SID</c>, <c>PARAM.region</c>); null when it is not one.</summary>
    public static BindVariable? Parse(string text)
    {
        var dot = text.IndexOf('.');
        if (dot < 0) return Fixed.TryGetValue(text, out var kind) ? new(kind) : null;
        var name = text[(dot + 1)..];
        if (!SqlTemplate.IsIdentifier(name)) return null;
        return text[..dot].ToUpperInvariant() switch {
            "PARAM" => new(BindVariableKind.Param, name),
            "FIELD" => new(BindVariableKind.Field, name),
            "APP" => new(BindVariableKind.App, name),
            "ARG" => new(BindVariableKind.Arg, name),
            "REPORT" => new(BindVariableKind.Report, name),
            _ => null,
        };
    }
}

/// <summary>Where editor SQL is used, which decides what it may contain.</summary>
public enum SqlUse
{
    /// <summary>A SELECT used as the row source: one statement, no :FIELD values.</summary>
    RowSource,
    /// <summary>A predicate added to every fetch and write: only the signed-in person's values, :NOW and :NOW_UTC.</summary>
    RowRestriction,
    /// <summary>A custom insert, update or delete, run whole.</summary>
    Statement,
    /// <summary>A backing class's own statement or block, run whole, the only SQL that takes :ARG values.</summary>
    Handler,
}

/// <summary>
/// SQL written by an editor, split once into literal text and bind variables. Rendering replaces each variable with
/// a parameter marker and binds its value, so editor text never receives a value and values never become text.
/// The scan understands strings, quoted names and comments, so a colon inside <c>'10:30'</c> or a comment is text.
/// </summary>
public sealed class SqlTemplate
{
    private readonly object[] parts;

    /// <summary>The indexes in <see cref="parts"/> of the variables whose occurrence only tests for null, as <c>:PARAM.x IS NULL</c> does.</summary>
    private readonly IReadOnlySet<int> nullTests;

    private SqlTemplate(string text, object[] parts, IReadOnlyList<string> statements, IReadOnlyList<string> topLevelWords, IReadOnlySet<int> nullTests)
    {
        Text = text;
        this.parts = parts;
        this.nullTests = nullTests;
        Statements = statements;
        TopLevelWords = topLevelWords;
        Variables = parts.OfType<BindVariable>().Distinct().ToArray();
    }

    public string Text { get; }
    public IReadOnlyList<BindVariable> Variables { get; }
    /// <summary>The statements between top-level semicolons, for checks that take one statement at a time.</summary>
    public IReadOnlyList<string> Statements { get; }
    /// <summary>The words of code outside every parenthesis, strings, quoted names and comments, in order, for checks on the outer query.</summary>
    internal IReadOnlyList<string> TopLevelWords { get; }

    public static bool IsIdentifier(string text) => text.Length is > 0 and <= 64 && (char.IsAsciiLetter(text[0]) || text[0] == '_')
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>The first word of code, past comments and opening parentheses; null when there is none.</summary>
    public static string? FirstWord(string sql) => new Scanner(sql).FirstWord();

    /// <summary>The first word of code, reading block comments as <paramref name="nestedComments"/> says the database does.</summary>
    internal static string? FirstWord(string sql, bool nestedComments) => new Scanner(sql, nestedComments).FirstWord();

    /// <summary>Whether the first non-comment token is an opening parenthesis (e.g. PostgreSQL EXPLAIN option list).</summary>
    internal static bool StartsWithParenthesis(string sql) => new Scanner(sql).StartsWithParenthesis();

    /// <summary>Whether a row source is a query rather than a table name: its first word is SELECT or WITH.</summary>
    public static bool IsQuery(string source) => IsQuery(source, nestedComments: true);

    /// <summary>Whether a row source is a query, reading block comments as <paramref name="nestedComments"/> says the database does.</summary>
    internal static bool IsQuery(string source, bool nestedComments)
        => new Scanner(source, nestedComments).FirstWord() is { } word
            && (word.Equals("SELECT", StringComparison.OrdinalIgnoreCase) || word.Equals("WITH", StringComparison.OrdinalIgnoreCase));

    /// <param name="label">Names the SQL in messages, such as "The row restriction".</param>
    public static SqlTemplate? Parse(string sql, SqlUse use, string label, ICollection<string> errors, bool bracketIdentifiers = true)
        => Parse(sql, use, label, errors, bracketIdentifiers, nestedComments: true);

    /// <summary>
    /// Splits SQL as <paramref name="dialect"/> reads it: square brackets quote names only on SQL Server and SQLite, and a block comment
    /// nests only on SQL Server and PostgreSQL, while SQLite and Oracle end it at the first <c>*/</c>. Reading the comments as the
    /// database does keeps a semicolon the database sees as code from hiding inside what looks like a comment.
    /// </summary>
    /// <param name="label">Names the SQL in messages, such as "The row restriction".</param>
    public static SqlTemplate? ParseFor(string sql, SqlUse use, string label, ICollection<string> errors, SqlDialect dialect)
        => Parse(sql, use, label, errors, dialect.BracketIdentifiers, dialect.NestedComments);

    private static SqlTemplate? Parse(string sql, SqlUse use, string label, ICollection<string> errors, bool bracketIdentifiers, bool nestedComments)
    {
        var start = errors.Count;
        var parts = new List<object>();
        var literal = new StringBuilder();
        var tokens = new List<string>();
        var groups = new List<int>();
        var topLevelWords = new List<string>();
        var occurrences = new List<(int Part, int Token)>();
        var statements = new List<string>();
        var statementStart = 0;
        var depth = 0;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            var alternative = Scanner.EndOfAlternative(sql, i);
            if (alternative != i)
            {
                if (alternative < 0) { errors.Add($"{label} has an unterminated quoted string."); return null; }
                literal.Append(sql, i, alternative - i);
                tokens.Add("'");
                i = alternative;
                continue;
            }
            if (c is '\'' or '"' or '`' || (bracketIdentifiers && c == '['))
            {
                var end = Scanner.EndOfQuoted(sql, i);
                if (end < 0) { errors.Add($"{label} has an unterminated string or quoted name."); return null; }
                literal.Append(sql, i, end - i);
                tokens.Add(c == '\'' ? "'" : "\"");
                i = end;
                continue;
            }
            if (c == '-' && next == '-')
            {
                var end = sql.IndexOf('\n', i);
                end = end < 0 ? sql.Length : end;
                literal.Append(sql, i, end - i);
                i = end;
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = Scanner.EndOfComment(sql, i, nestedComments);
                if (end < 0) { errors.Add($"{label} has an unterminated comment."); return null; }
                literal.Append(sql, i, end - i);
                i = end;
                continue;
            }
            if (c == ':' && (char.IsAsciiLetter(next) || next == '_') && (i == 0 || !IsWordChar(sql[i - 1]) && sql[i - 1] != ':'))
            {
                var end = i + 1;
                while (end < sql.Length && IsWordChar(sql[end])) end++;
                if (end + 1 < sql.Length && sql[end] == '.' && (char.IsAsciiLetter(sql[end + 1]) || sql[end + 1] == '_'))
                {
                    end++;
                    while (end < sql.Length && IsWordChar(sql[end])) end++;
                }
                var written = sql[i..end];
                var variable = BindVariable.Parse(written[1..]);
                if (variable is null) errors.Add($"{label} uses {written}, which is not a bind variable (use :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :USER_GROUPS, :NOW, :NOW_UTC, :PARAM.name, :FIELD.alias or :APP.name{(use == SqlUse.Handler ? ", or :ARG.name" : use == SqlUse.RowSource ? ", or :REPORT.name" : "")}).");
                else if (variable.Kind == BindVariableKind.Report && use != SqlUse.RowSource)
                    errors.Add($"{label} cannot use {written}: report parameters bind only in a row source.");
                else if (variable.Kind == BindVariableKind.Arg && use != SqlUse.Handler)
                    errors.Add($"{label} cannot use {written}: :ARG. values are what a backing class passes with its own statements.");
                else if (use == SqlUse.RowRestriction && variable.Kind is BindVariableKind.Param or BindVariableKind.Field)
                    errors.Add($"{label} cannot use {written}: the caller controls request parameters and field values, so a restriction built on them restricts nothing.");
                else if (use == SqlUse.RowSource && variable.Kind == BindVariableKind.Field)
                    errors.Add($"{label} cannot use {written}: the row source is read before any field has a value.");
                else
                {
                    if (literal.Length > 0) { parts.Add(literal.ToString()); literal.Clear(); }
                    occurrences.Add((parts.Count, tokens.Count));
                    parts.Add(variable);
                    if (variable.Kind == BindVariableKind.UserGroups) groups.Add(tokens.Count);
                }
                tokens.Add(":");
                i = end;
                continue;
            }
            if (IsWordChar(c))
            {
                var end = i;
                while (end < sql.Length && IsWordChar(sql[end])) end++;
                tokens.Add(sql[i..end]);
                if (depth == 0) topLevelWords.Add(sql[i..end]);
                literal.Append(sql, i, end - i);
                i = end;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) { errors.Add($"{label} closes a parenthesis it never opened."); return null; }
            else if (c == ';')
            {
                if (use is not (SqlUse.Statement or SqlUse.Handler)) { errors.Add($"{label} must be one statement without semicolons."); return null; }
                statements.Add(sql[statementStart..i]);
                statementStart = i + 1;
            }
            if (!char.IsWhiteSpace(c)) tokens.Add(c.ToString());
            literal.Append(c);
            i++;
        }
        if (depth != 0) errors.Add($"{label} leaves a parenthesis open.");
        foreach (var index in groups)
        {
            var inList = index >= 2 && tokens[index - 1] == "(" && tokens[index - 2].Equals("IN", StringComparison.OrdinalIgnoreCase)
                && index + 1 < tokens.Count && tokens[index + 1] == ")";
            if (!inList) errors.Add($"{label} uses :USER_GROUPS outside IN (:USER_GROUPS); it stands for a list of groups.");
        }
        if (use == SqlUse.RowSource && !IsQuery(sql, nestedComments)) errors.Add($"{label} must start with SELECT or WITH.");
        // Publishing compiles a statement on SQL Server between SET NOEXEC ON and OFF; forbid NOEXEC, PARSEONLY and FMTONLY anywhere in the statement (including comma-separated SET lists).
        if (use == SqlUse.Statement && tokens.FirstOrDefault(token =>
            token.Equals("NOEXEC", StringComparison.OrdinalIgnoreCase)
            || token.Equals("PARSEONLY", StringComparison.OrdinalIgnoreCase)
            || token.Equals("FMTONLY", StringComparison.OrdinalIgnoreCase)) is { } option)
            errors.Add($"{label} cannot use SET {option.ToUpperInvariant()}: publishing sets it to check the statement without running it.");
        if (literal.Length > 0) parts.Add(literal.ToString());
        statements.Add(sql[statementStart..]);
        // An occurrence that only asks whether the value is null: IS NULL, IS NOT NULL, ISNULL or NOTNULL right after it.
        bool Word(int index, string word) => index < tokens.Count && tokens[index].Equals(word, StringComparison.OrdinalIgnoreCase);
        var nullTests = occurrences.Where(o => Word(o.Token + 1, "IS") && (Word(o.Token + 2, "NULL") || Word(o.Token + 2, "NOT") && Word(o.Token + 3, "NULL"))
            || Word(o.Token + 1, "ISNULL") || Word(o.Token + 1, "NOTNULL")).Select(o => o.Part).ToHashSet();
        return errors.Count == start
            ? new SqlTemplate(sql, parts.ToArray(), statements.Where(s => new Scanner(s, nestedComments).FirstWord() is not null).ToArray(), topLevelWords.ToArray(), nullTests)
            : null;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';

    /// <summary>Renders the SQL with a parameter marker for every variable, binding each value through <paramref name="parameters"/>.</summary>
    /// <param name="value">The value of a variable; for :USER_GROUPS a list of names, expanded to one parameter each.</param>
    /// <param name="reportMarker">
    /// For SQL handed to Interactive Reports: the dialect's marker for a bare name, written in place of each <c>:REPORT.</c> variable so
    /// that Interactive Reports binds it. Without it a <c>:REPORT.</c> variable binds its value, which is null.
    /// </param>
    public string Render(SqlParameters parameters, Func<BindVariable, object?> value, Func<string, string>? reportMarker = null)
    {
        var text = new StringBuilder(Text.Length + 16);
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part is string literal) { text.Append(literal); continue; }
            var variable = (BindVariable)part;
            if (variable.Kind == BindVariableKind.Report && reportMarker is not null) text.Append(reportMarker(variable.Name!));
            else if (variable.Kind == BindVariableKind.UserGroups)
            {
                var names = value(variable) as IReadOnlyList<string> ?? [];
                text.Append(names.Count == 0 ? "NULL" : string.Join(", ", names.Select(name => parameters.Add(name, variable))));
            }
            else text.Append(parameters.AddVariable(value(variable), variable, nullTests.Contains(index)));
        }
        return text.ToString();
    }

    /// <summary>A forward-only reader over code, skipping strings, quoted names and comments.</summary>
    /// <param name="nestedComments">Whether a block comment nests, as on SQL Server and PostgreSQL; SQLite and Oracle end it at the first <c>*/</c>.</param>
    private readonly struct Scanner(string sql, bool nestedComments = true)
    {
        public bool StartsWithParenthesis()
        {
            var i = 0;
            while (i < sql.Length)
            {
                var c = sql[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') { var end = sql.IndexOf('\n', i); if (end < 0) return false; i = end; continue; }
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { var end = EndOfComment(sql, i, nestedComments); if (end < 0) return false; i = end; continue; }
                return c == '(';
            }
            return false;
        }

        public string? FirstWord()
        {
            var i = 0;
            while (i < sql.Length)
            {
                var c = sql[i];
                if (char.IsWhiteSpace(c) || c == '(') { i++; continue; }
                if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') { var end = sql.IndexOf('\n', i); if (end < 0) return null; i = end; continue; }
                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { var end = EndOfComment(sql, i, nestedComments); if (end < 0) return null; i = end; continue; }
                if (!IsWordChar(c)) return null;
                var stop = i;
                while (stop < sql.Length && IsWordChar(sql[stop])) stop++;
                return sql[i..stop];
            }
            return null;
        }

        /// <summary>The index after a quoted run that starts at <paramref name="start"/>; doubled closing quotes are escapes. -1 when unterminated.</summary>
        public static int EndOfQuoted(string sql, int start)
        {
            var close = sql[start] == '[' ? ']' : sql[start];
            var escapes = close == '\'' && start > 0 && sql[start - 1] is 'e' or 'E'
                && (start < 2 || !IsWordChar(sql[start - 2]));
            for (var i = start + 1; i < sql.Length; i++)
            {
                if (escapes && sql[i] == '\\') { i++; continue; }
                if (sql[i] != close) continue;
                if (i + 1 < sql.Length && sql[i + 1] == close) { i++; continue; }
                return i + 1;
            }
            return -1;
        }

        /// <summary>The index after the block comment that starts at <paramref name="start"/>; -1 when unterminated.</summary>
        public static int EndOfComment(string sql, int start, bool nested)
        {
            var nesting = 1;
            for (var i = start + 2; i + 1 < sql.Length; i++)
            {
                if (nested && sql[i] == '/' && sql[i + 1] == '*') { nesting++; i++; }
                else if (sql[i] == '*' && sql[i + 1] == '/') { i++; if (--nesting == 0) return i + 1; }
            }
            return -1;
        }

        // Oracle q'[...]'/nq'[...]' and PostgreSQL $tag$...$tag$ are literals, including any bind-like text inside.
        public static int EndOfAlternative(string sql, int start)
        {
            if (start > 0 && IsWordChar(sql[start - 1])) return start;
            var quote = sql[start] is 'n' or 'N' && start + 1 < sql.Length && sql[start + 1] is 'q' or 'Q' ? start + 1 : start;
            if (sql[quote] is 'q' or 'Q' && quote + 2 < sql.Length && sql[quote + 1] == '\'')
            {
                var close = sql[quote + 2] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var c => c };
                var end = sql.IndexOf($"{close}'", quote + 3, StringComparison.Ordinal);
                return end < 0 ? -1 : end + 2;
            }
            if (sql[start] != '$') return start;
            var tagEnd = start + 1;
            while (tagEnd < sql.Length && (char.IsLetterOrDigit(sql[tagEnd]) || sql[tagEnd] == '_')) tagEnd++;
            if (tagEnd == sql.Length || sql[tagEnd] != '$' || tagEnd > start + 1 && char.IsDigit(sql[start + 1])) return start;
            var tag = sql[start..(tagEnd + 1)];
            var stop = sql.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
            return stop < 0 ? -1 : stop + tag.Length;
        }
    }
}

/// <summary>A value with the database type it must be bound as, where the provider would otherwise infer a different one.</summary>
public sealed record TypedValue(object? Value, DbType Type);

/// <summary>Text for a column of a type the dialect does not list, bound so the database reads it as the column's type (<see cref="SqlDialect.BindUntyped"/>).</summary>
/// <remarks>On PostgreSQL a <c>:PARAM.</c> value is also bound this way, so the server types it from where the SQL uses it; null for an absent parameter.</remarks>
internal sealed record UntypedText(string? Value);

/// <summary>
/// The parameters of one command, named ds0, ds1 and so on. Every value a statement uses arrives here: editor
/// literals, request values and the signed-in person's facts alike. Bounded below SQL Server's 2100.
/// </summary>
/// <param name="commandTimeout">The command's timeout in seconds (<see cref="DataSourceOptions.CommandTimeoutSeconds"/>).</param>
public sealed class SqlParameters(SqlDialect dialect, int commandTimeout = DataSourceOptions.DefaultCommandTimeoutSeconds, SqlPreviewTrace? trace = null)
{
    public const int Max = 2000;
    private readonly List<(string Name, object? Value)> values = [];

    /// <summary>Bound parameter names and values, in the order in which the statement allocates them.</summary>
    public IReadOnlyList<(string Name, object? Value)> Bindings => values;

    private readonly List<string>? bindingNames = trace is null ? null : [];
    private readonly List<BindVariable?> variables = [];
    private Dictionary<BindVariable, (object? Value, string Marker)>? shared;

    public string Add(object? value, BindVariable? variable = null)
    {
        if (values.Count >= Max) throw new DataSourceException($"A data source statement may bind at most {Max} values.");
        var name = "ds" + values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        values.Add((name, value));
        variables.Add(variable);
        var marker = dialect.Marker(name);
        if (variable is { } source) bindingNames?.Add($"{marker} = {source}");
        return marker;
    }

    /// <summary>
    /// Binds one occurrence of a bind variable in editor SQL. On PostgreSQL a <c>:PARAM.</c> value is sent without a type, so the server
    /// reads it as whatever the SQL compares it with (an integer, a timestamp, text), and every occurrence of a variable with the same
    /// value shares one parameter, so <c>col = :PARAM.x OR col2 &lt; :PARAM.x</c> is one parameter of one inferred type. PostgreSQL
    /// cannot type a parameter whose first use only tests for null, so such an occurrence (<paramref name="nullTest"/>) gets a parameter
    /// of its own, holding the same text or null as text: whether a value is null does not depend on its type. The other databases bind
    /// each occurrence as before.
    /// </summary>
    internal string AddVariable(object? value, BindVariable variable, bool nullTest = false)
    {
        if (nullTest && dialect.ParametersUntyped && value is null or string) return Add(new TypedValue(value, System.Data.DbType.String), variable);
        if (variable.Kind == BindVariableKind.Param && dialect.ParametersUntyped && value is null or string) value = new UntypedText((string?)value);
        if (!dialect.SharesRepeatedVariables) return Add(value, variable);
        shared ??= new();
        if (shared.TryGetValue(variable, out var known) && Equals(known.Value, value)) return known.Marker;
        var marker = Add(value, variable);
        shared[variable] = (value, marker);
        return marker;
    }

    /// <summary>The bind variable whose value the parameter at <paramref name="index"/> holds, in the order the statement allocated them; null for an engine value.</summary>
    internal BindVariable? VariableAt(int index) => index >= 0 && index < variables.Count ? variables[index] : null;

    /// <summary>
    /// A bound value as a caller that binds it through its own provider receives it: the value of a <see cref="TypedValue"/>, or the text
    /// of a value bound without a type; anything else as it is.
    /// </summary>
    public static object? ProviderValue(object? value) => value switch {
        TypedValue typed => typed.Value,
        UntypedText untyped => untyped.Value,
        _ => value,
    };

    public DbCommand Command(DbConnection connection, DbTransaction? transaction, string text)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        if (trace is not null) trace.Statement = [$"{dialect.Kind}: {text}", .. bindingNames!];
        command.CommandTimeout = commandTimeout;
        dialect.ConfigureCommand(command);
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = dialect.Marker(name);
            if (value is TypedValue typed) { parameter.DbType = typed.Type; parameter.Value = typed.Value ?? DBNull.Value; }
            else if (value is UntypedText untyped) { parameter.Value = (object?)untyped.Value ?? DBNull.Value; dialect.BindUntyped(parameter); }
            else parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command;
    }
}

/// <summary>A problem the editor or the caller can act on, reported as a message rather than a server error.</summary>
public sealed class DataSourceException(string message, Exception? inner = null) : Exception(message, inner);
