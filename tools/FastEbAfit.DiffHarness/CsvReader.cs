#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FastEbAfit.DiffHarness;

internal readonly record struct CsvRecord(int StartLine, IReadOnlyList<string> Fields);

/// <summary>
/// Strict RFC 4180 streaming CSV parser supporting escaped quotes, quoted commas,
/// embedded LF/CRLF newlines, and clear line-numbered syntax diagnostics.
/// </summary>
internal static class CsvReader
{
    public const int MaxColumnsPerRecord = 64;

    public static IEnumerable<CsvRecord> ReadRecords(TextReader reader)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        int line = 1;
        int recordStartLine = 1;
        bool inQuotes = false;
        int quoteStartLine = 1;
        bool fieldStartedQuoted = false;
        bool fieldJustClosedQuote = false;
        bool sawAnyCharInRecord = false;

        while (true)
        {
            int chInt = reader.Read();
            if (chInt == -1)
            {
                if (inQuotes)
                {
                    throw new DatasetLoadException($"CSV syntax error: unterminated quoted field starting on line {quoteStartLine}.");
                }

                if (sawAnyCharInRecord)
                {
                    fields.Add(field.ToString());
                    yield return new CsvRecord(recordStartLine, fields.ToArray());
                }
                yield break;
            }

            char ch = (char)chInt;

            if (inQuotes)
            {
                if (ch == '"')
                {
                    int peek = reader.Peek();
                    if (peek == '"')
                    {
                        _ = reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                        fieldJustClosedQuote = true;
                    }
                }
                else
                {
                    if (ch == '\r')
                    {
                        if (reader.Peek() == '\n')
                        {
                            _ = reader.Read();
                            field.Append("\r\n");
                        }
                        else
                        {
                            field.Append('\r');
                        }
                        line++;
                    }
                    else if (ch == '\n')
                    {
                        field.Append('\n');
                        line++;
                    }
                    else
                    {
                        field.Append(ch);
                    }
                }
                continue;
            }

            // Outside quotes
            if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && reader.Peek() == '\n')
                {
                    _ = reader.Read();
                }

                if (sawAnyCharInRecord)
                {
                    fields.Add(field.ToString());
                    yield return new CsvRecord(recordStartLine, fields.ToArray());
                    fields.Clear();
                    field.Clear();
                    sawAnyCharInRecord = false;
                    fieldStartedQuoted = false;
                    fieldJustClosedQuote = false;
                }

                line++;
                recordStartLine = line;
                continue;
            }

            if (!sawAnyCharInRecord)
            {
                recordStartLine = line;
                sawAnyCharInRecord = true;
            }

            if (ch == ',')
            {
                if (fields.Count >= MaxColumnsPerRecord)
                {
                    throw new DatasetLoadException($"CSV syntax error on line {line}: record exceeds maximum column count ({MaxColumnsPerRecord}).");
                }
                fields.Add(field.ToString());
                field.Clear();
                fieldStartedQuoted = false;
                fieldJustClosedQuote = false;
                continue;
            }

            if (fieldJustClosedQuote)
            {
                throw new DatasetLoadException($"CSV syntax error on line {line}: unexpected character '{ch}' after closing quote.");
            }

            if (ch == '"')
            {
                if (field.Length > 0 || fieldStartedQuoted)
                {
                    throw new DatasetLoadException($"CSV syntax error on line {line}: unexpected quote inside unquoted field.");
                }
                inQuotes = true;
                fieldStartedQuoted = true;
                quoteStartLine = line;
                continue;
            }

            field.Append(ch);
        }
    }
}
