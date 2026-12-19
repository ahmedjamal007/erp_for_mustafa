using System.Text;

namespace MedicalTrading.Infrastructure.Backup;

/// <summary>What a dump file contains: its markers and the number of rows it holds for each table.</summary>
internal sealed record DumpSummary(bool HasHeader, bool IsComplete, IReadOnlyDictionary<string, long> RowsByTable);

/// <summary>
/// Reads a mysqldump file once, start to end. Reading it fully also proves the gzip data is intact.
/// Rows are counted from the dump itself (one INSERT statement per line, many rows per statement), so the
/// test restore can be checked against what the file holds even while users keep working.
/// </summary>
internal static class DumpReader
{
    private const string Header = "-- MySQL dump";
    private const string EndMarker = "-- Dump completed";
    private const string CreateTable = "CREATE TABLE `";
    private const string InsertInto = "INSERT INTO `";
    private const string Values = " VALUES ";

    public static async Task<DumpSummary> ReadAsync(Stream dump, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(dump, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        string? first = null;
        string? last = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            first ??= line;
            if (line.StartsWith(CreateTable, StringComparison.Ordinal))
            {
                rows.TryAdd(TableName(line, CreateTable.Length - 1), 0);
            }
            else if (line.StartsWith(InsertInto, StringComparison.Ordinal))
            {
                var table = TableName(line, InsertInto.Length - 1);
                var values = line.IndexOf(Values, StringComparison.Ordinal);
                if (values > 0)
                    rows[table] = rows.GetValueOrDefault(table) + CountRows(line, values + Values.Length);
            }
            if (line.Length > 0)
                last = line;
        }

        return new DumpSummary(
            first?.StartsWith(Header, StringComparison.Ordinal) == true,
            last?.StartsWith(EndMarker, StringComparison.Ordinal) == true,
            rows);
    }

    /// <summary>The `quoted` identifier starting at <paramref name="openQuote"/> (a doubled `` is a literal backtick).</summary>
    internal static string TableName(string line, int openQuote)
    {
        var name = new StringBuilder();
        for (var i = openQuote + 1; i < line.Length; i++)
        {
            if (line[i] == '`')
            {
                if (i + 1 < line.Length && line[i + 1] == '`') { name.Append('`'); i++; continue; }
                break;
            }
            name.Append(line[i]);
        }
        return name.ToString();
    }

    /// <summary>Counts the top-level (...) groups of a VALUES list, ignoring brackets inside quoted strings.</summary>
    internal static long CountRows(string line, int start)
    {
        long count = 0;
        var depth = 0;
        var inString = false;
        for (var i = start; i < line.Length; i++)
        {
            var c = line[i];
            if (inString)
            {
                if (c == '\\') i++; // escaped character, e.g. \' or \\
                else if (c == '\'')
                {
                    if (i + 1 < line.Length && line[i + 1] == '\'') i++; // '' inside a string
                    else inString = false;
                }
                continue;
            }
            switch (c)
            {
                case '\'': inString = true; break;
                case '(':
                    if (depth == 0) count++;
                    depth++;
                    break;
                case ')': depth--; break;
            }
        }
        return count;
    }
}
