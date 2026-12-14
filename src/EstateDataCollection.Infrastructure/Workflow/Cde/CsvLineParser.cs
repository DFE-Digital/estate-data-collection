using System.Text;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Streaming RFC-4180 compliant CSV record reader supporting quoted fields, embedded commas,
/// escaped double quotes (<c>""</c>), and embedded newlines without external dependencies.
/// </summary>
internal static class CsvLineParser
{
    internal const int MaxRecordLength = 1_048_576;

    public static async Task<IReadOnlyList<string>?> ReadRecordAsync(
        TextReader reader,
        CancellationToken cancellationToken = default)
    {
        var firstLine = await reader.ReadLineAsync(cancellationToken);
        if (firstLine is null)
        {
            return null;
        }

        // Skip completely blank trailing lines
        while (firstLine.Length == 0)
        {
            firstLine = await reader.ReadLineAsync(cancellationToken);
            if (firstLine is null)
            {
                return null;
            }
        }

        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var line = firstLine;
        var recordLength = firstLine.Length;

        if (recordLength > MaxRecordLength)
        {
            throw new IOException("CSV record exceeds maximum allowed length (possible unclosed quote).");
        }

        while (true)
        {
            for (var i = 0; i < line.Length; i++)
            {
                var ch = line[i];

                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            current.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(ch);
                    }
                }
                else
                {
                    if (ch == ',' )
                    {
                        fields.Add(current.ToString());
                        current.Clear();
                    }
                    else if (ch == '"' && current.Length == 0)
                    {
                        inQuotes = true;
                    }
                    else
                    {
                        current.Append(ch);
                    }
                }
            }

            if (!inQuotes)
            {
                fields.Add(current.ToString());
                return fields;
            }

            // Record spans multiple lines inside a quoted field
            var nextLine = await reader.ReadLineAsync(cancellationToken);
            if (nextLine is null)
            {
                fields.Add(current.ToString());
                return fields;
            }

            recordLength += 1 + nextLine.Length;
            if (recordLength > MaxRecordLength)
            {
                throw new IOException("CSV record exceeds maximum allowed length (possible unclosed quote).");
            }

            current.Append('\n');
            line = nextLine;
        }
    }

    public static string TrimBomAndWhitespace(string header)
    {
        return header.TrimStart('\uFEFF').Trim();
    }
}
