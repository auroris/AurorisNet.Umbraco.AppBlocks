using System.Text;

namespace AurorisNet.AppBlocks.DataSources;

/// <summary>A table or view as the database's catalog names it.</summary>
public sealed record TableName(string? Schema, string Name)
{
    public bool SchemaIsQuoted { get; init; }
    public bool NameIsQuoted { get; init; }
    public override string ToString() => Schema is null ? Name : Schema + "." + Name;

    /// <summary>
    /// Reads a table name as an editor writes it: <c>ORDERS</c>, <c>dbo.ORDERS</c>, <c>[dbo].[Order lines]</c> or
    /// <c>"main"."ORDERS"</c>. The result is only looked up in the catalog; the catalog's own spelling is what a
    /// statement quotes.
    /// </summary>
    public static TableName? Parse(string text)
    {
        text = text.Trim();
        var parts = new List<string>();
        var quoted = new List<bool>();
        var i = 0;
        while (i < text.Length)
        {
            string part;
            if (text[i] is '[' or '"' or '`')
            {
                var close = text[i] == '[' ? ']' : text[i];
                var name = new StringBuilder();
                var closed = false;
                i++;
                while (i < text.Length)
                {
                    var c = text[i++];
                    if (c != close) { name.Append(c); continue; }
                    if (i < text.Length && text[i] == close) { name.Append(close); i++; continue; }
                    closed = true;
                    break;
                }
                if (!closed) return null;
                part = name.ToString();
                quoted.Add(true);
            }
            else
            {
                var end = i;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '$' or '#')) end++;
                if (end == i) return null;
                part = text[i..end];
                i = end;
                quoted.Add(false);
            }
            if (part.Length is 0 or > 128 || part.Any(char.IsControl)) return null;
            parts.Add(part);
            if (i == text.Length) break;
            if (text[i] != '.' || ++i == text.Length) return null;
        }
        return parts.Count switch {
            1 => new(null, parts[0]) { NameIsQuoted = quoted[0] },
            2 => new(parts[0], parts[1]) { SchemaIsQuoted = quoted[0], NameIsQuoted = quoted[1] },
            _ => null,
        };
    }
}
