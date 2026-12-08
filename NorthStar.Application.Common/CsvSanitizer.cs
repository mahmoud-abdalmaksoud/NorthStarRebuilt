using System.Text;

namespace NorthStar.Application.Common;

public static class CsvSanitizer
{
    public static string EscapeCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var safe = value;
        if (safe[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            safe = "'" + safe;
        }

        if (safe.IndexOfAny([',', '"', '\n', '\r']) >= 0)
        {
            return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return safe;
    }

    public static string BuildCsv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(EscapeCell)));
        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(",", row.Select(EscapeCell)));
        }

        return sb.ToString();
    }

    public static string JoinRow(params object?[] cells) =>
        string.Join(",", cells.Select(c => EscapeCell(Convert.ToString(c, System.Globalization.CultureInfo.InvariantCulture))));
}
