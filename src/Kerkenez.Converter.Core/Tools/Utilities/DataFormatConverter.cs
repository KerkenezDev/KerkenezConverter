using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsvHelper;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace Kerkenez.Converter.Core.Tools.Utilities;

internal sealed record TabularData(List<string> Headers, List<Dictionary<string, object?>> Rows);

internal static class DataFormatConverter
{
    public static int ConvertFile(
        string inputPath,
        string outputPath,
        string targetFormat,
        string delimiter,
        string? sheetSelector,
        bool prettyJson,
        bool hasHeader)
    {
        var srcExt = Path.GetExtension(inputPath).ToLowerInvariant();
        if (srcExt == ".xls")
        {
            throw new NotSupportedException("Legacy binary .xls is not supported; please re-save as .xlsx first.");
        }

        var tgt = targetFormat.Trim().ToLowerInvariant();
        var src = srcExt switch
        {
            ".csv" => "csv",
            ".tsv" => "tsv",
            ".json" => "json",
            ".xlsx" => "xlsx",
            ".yaml" or ".yml" => "yaml",
            _ => throw new NotSupportedException($"Unsupported input data format '{srcExt}'.")
        };

        var effectiveDelimiter = src == "tsv" && delimiter == ","
            ? "\t"
            : (delimiter == "\\t" ? "\t" : delimiter);

        // Lossless tree path for structured JSON <-> YAML conversions (preserves nested objects/arrays).
        if ((src is "json" or "yaml") && (tgt is "json" or "yaml"))
        {
            var node = src == "json"
                ? ReadJsonNode(inputPath)
                : ReadYamlAsJsonNode(inputPath);

            if (tgt == "json")
            {
                WriteJsonNode(outputPath, node, prettyJson);
            }
            else
            {
                WriteJsonNodeAsYaml(outputPath, node);
            }

            return node switch
            {
                JsonArray arr => arr.Count,
                JsonObject => 1,
                null => 0,
                _ => 1
            };
        }

        // Tabular path: read into headers + rows, write to target.
        var table = src switch
        {
            "csv" or "tsv" => ReadCsv(inputPath, effectiveDelimiter, hasHeader),
            "xlsx" => ReadXlsx(inputPath, sheetSelector, hasHeader),
            "json" => JsonNodeToTable(ReadJsonNode(inputPath)),
            "yaml" => JsonNodeToTable(ReadYamlAsJsonNode(inputPath)),
            _ => throw new NotSupportedException($"Unsupported source format '{src}'.")
        };

        switch (tgt)
        {
            case "csv":
                WriteCsv(outputPath, table, delimiter == "\\t" ? "\t" : delimiter, hasHeader);
                break;
            case "xlsx":
                WriteXlsx(outputPath, table, string.IsNullOrWhiteSpace(sheetSelector) ? "Sheet1" : sheetSelector!, hasHeader);
                break;
            case "json":
                WriteJsonNode(outputPath, TableToJsonArray(table), prettyJson);
                break;
            case "yaml":
                WriteJsonNodeAsYaml(outputPath, TableToJsonArray(table));
                break;
            default:
                throw new NotSupportedException($"Unsupported target format '{tgt}'.");
        }

        return table.Rows.Count;
    }

    private static TabularData ReadCsv(string path, string delimiter, bool hasHeader)
    {
        var sep = string.IsNullOrEmpty(delimiter) ? ',' : delimiter[0];
        var options = new CsvReaderOptions
        {
            Separator = sep,
            HasHeader = hasHeader,
            SkipEmptyLines = true,
            FormatProvider = CultureInfo.InvariantCulture,
            MalformedData = CsvMalformedDataHandling.Recover,
            MissingField = CsvMissingFieldHandling.ReturnEmpty,
            Encoding = Encoding.UTF8
        };

        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var csv = CsvReader.Create(reader, options);

        var headers = new List<string>();
        var rows = new List<Dictionary<string, object?>>();

        if (hasHeader)
        {
            csv.ReadHeader();
            if (csv.Headers.Count == 0)
            {
                return new TabularData(headers, rows);
            }

            headers = MakeUniqueHeaders(csv.Headers.ToArray());

            while (csv.Read())
            {
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < headers.Count; i++)
                {
                    var text = i < csv.FieldCount ? csv.GetStringOrNull(i) : null;
                    row[headers[i]] = ParseScalar(text);
                }
                rows.Add(row);
            }
        }
        else
        {
            while (csv.Read())
            {
                var count = csv.FieldCount;
                while (headers.Count < count)
                {
                    headers.Add($"Column{headers.Count + 1}");
                }

                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    var text = csv.GetStringOrNull(i);
                    row[headers[i]] = ParseScalar(text);
                }
                rows.Add(row);
            }
        }

        return new TabularData(headers, rows);
    }

    private static void WriteCsv(string path, TabularData table, string delimiter, bool hasHeader)
    {
        var sep = string.IsNullOrEmpty(delimiter) ? ',' : delimiter[0];
        var options = new CsvWriterOptions
        {
            Separator = sep,
            HasHeader = hasHeader,
            FormatProvider = CultureInfo.InvariantCulture
        };

        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
        using var csv = CsvWriter.Create(writer, options);

        if (hasHeader)
        {
            csv.WriteHeader(table.Headers.ToArray());
        }

        var buffer = new string[table.Headers.Count];
        foreach (var row in table.Rows)
        {
            for (var i = 0; i < table.Headers.Count; i++)
            {
                row.TryGetValue(table.Headers[i], out var val);
                buffer[i] = FormatCellForText(val);
            }
            csv.WriteRecord(buffer);
        }

        csv.Flush();
    }

    private static TabularData ReadXlsx(string path, string? sheetSelector, bool hasHeader)
    {
        using var document = SpreadsheetDocument.Open(path, isEditable: false);
        var wbPart = document.WorkbookPart ?? throw new InvalidDataException("Invalid .xlsx workbook: missing WorkbookPart.");
        var sheets = wbPart.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];
        if (sheets.Count == 0)
        {
            return new TabularData([], []);
        }

        Sheet? selected = null;
        if (!string.IsNullOrWhiteSpace(sheetSelector))
        {
            var trimmed = sheetSelector.Trim();
            selected = sheets.FirstOrDefault(s => string.Equals(s.Name?.Value, trimmed, StringComparison.OrdinalIgnoreCase));
            if (selected is null && int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx1Based) &&
                idx1Based >= 1 && idx1Based <= sheets.Count)
            {
                selected = sheets[idx1Based - 1];
            }
            if (selected is null)
            {
                throw new InvalidDataException($"Worksheet '{sheetSelector}' was not found. Available: {string.Join(", ", sheets.Select(s => s.Name?.Value))}.");
            }
        }
        else
        {
            selected = sheets[0];
        }

        var relId = selected.Id?.Value ?? throw new InvalidDataException("Selected worksheet has no relationship id.");
        var wsPart = (WorksheetPart)wbPart.GetPartById(relId);
        var sheetData = wsPart.Worksheet?.GetFirstChild<SheetData>();
        if (sheetData is null)
        {
            return new TabularData([], []);
        }

        var sharedStrings = wbPart.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
            .Select(item => item.InnerText)
            .ToArray() ?? [];

        var allRows = new List<List<string?>>();
        var maxCols = 0;

        foreach (var row in sheetData.Elements<Row>())
        {
            var values = new List<string?>();
            var nextCol = 0;

            foreach (var cell in row.Elements<Cell>())
            {
                var colIndex = GetColumnIndex(cell.CellReference?.Value) ?? nextCol;
                while (values.Count < colIndex)
                {
                    values.Add(null);
                }

                values.Add(ReadCellValue(cell, sharedStrings));
                nextCol = colIndex + 1;
            }

            if (values.Count > maxCols) maxCols = values.Count;
            allRows.Add(values);
        }

        if (allRows.Count == 0 || maxCols == 0)
        {
            return new TabularData([], []);
        }

        List<string> headers;
        int startRow;
        if (hasHeader)
        {
            var rawHeader = new string?[maxCols];
            for (var c = 0; c < Math.Min(maxCols, allRows[0].Count); c++)
            {
                rawHeader[c] = allRows[0][c];
            }
            headers = MakeUniqueHeaders(rawHeader);
            startRow = 1;
        }
        else
        {
            headers = Enumerable.Range(1, maxCols).Select(i => $"Column{i}").ToList();
            startRow = 0;
        }

        var rows = new List<Dictionary<string, object?>>(Math.Max(0, allRows.Count - startRow));
        for (var r = startRow; r < allRows.Count; r++)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            var srcRow = allRows[r];
            for (var c = 0; c < headers.Count; c++)
            {
                var raw = c < srcRow.Count ? srcRow[c] : null;
                dict[headers[c]] = ParseScalar(raw);
            }
            rows.Add(dict);
        }

        return new TabularData(headers, rows);
    }

    private static void WriteXlsx(string path, TabularData table, string sheetName, bool hasHeader)
    {
        var safeName = SanitizeSheetName(sheetName);
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wbPart = document.AddWorkbookPart();
        wbPart.Workbook = new Workbook();

        var wsPart = wbPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData();
        wsPart.Worksheet = new Worksheet(sheetData);

        var sheets = wbPart.Workbook.AppendChild(new Sheets());
        sheets.AppendChild(new Sheet
        {
            Id = wbPart.GetIdOfPart(wsPart),
            SheetId = 1,
            Name = safeName
        });

        uint rowIndex = 1;
        if (hasHeader)
        {
            var headerRow = new Row { RowIndex = rowIndex };
            for (var c = 0; c < table.Headers.Count; c++)
            {
                headerRow.AppendChild(CreateStringCell(GetColumnLetter(c) + rowIndex, table.Headers[c]));
            }
            sheetData.AppendChild(headerRow);
            rowIndex++;
        }

        foreach (var dataRow in table.Rows)
        {
            var row = new Row { RowIndex = rowIndex };
            for (var c = 0; c < table.Headers.Count; c++)
            {
                var cellRef = GetColumnLetter(c) + rowIndex;
                dataRow.TryGetValue(table.Headers[c], out var val);
                row.AppendChild(CreateTypedCell(cellRef, val));
            }
            sheetData.AppendChild(row);
            rowIndex++;
        }

        wbPart.Workbook.Save();
    }

    private static Cell CreateTypedCell(string cellRef, object? value)
    {
        if (value is null)
        {
            return CreateStringCell(cellRef, string.Empty);
        }

        if (value is bool b)
        {
            return new Cell
            {
                CellReference = cellRef,
                DataType = CellValues.Boolean,
                CellValue = new CellValue(b ? "1" : "0")
            };
        }

        if (value is int or long or double or float or decimal)
        {
            var numStr = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
            return new Cell
            {
                CellReference = cellRef,
                DataType = CellValues.Number,
                CellValue = new CellValue(numStr)
            };
        }

        if (value is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var jb))
            {
                return CreateTypedCell(cellRef, jb);
            }
            if (jv.TryGetValue<long>(out var jl))
            {
                return CreateTypedCell(cellRef, jl);
            }
            if (jv.TryGetValue<double>(out var jd))
            {
                return CreateTypedCell(cellRef, jd);
            }
            if (jv.TryGetValue<string>(out var js))
            {
                return CreateStringCell(cellRef, js);
            }
        }

        return CreateStringCell(cellRef, FormatCellForText(value));
    }

    private static Cell CreateStringCell(string cellRef, string text) =>
        new()
        {
            CellReference = cellRef,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve })
        };

    private static string? ReadCellValue(Cell cell, string[] sharedStrings)
    {
        var raw = cell.CellValue?.Text;
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) &&
                idx >= 0 && idx < sharedStrings.Length)
            {
                return sharedStrings[idx];
            }
            return raw;
        }

        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText;
        }

        if (cell.DataType?.Value == CellValues.Boolean)
        {
            return raw == "1" ? "true" : raw == "0" ? "false" : raw;
        }

        return raw;
    }

    private static int? GetColumnIndex(string? cellReference)
    {
        if (string.IsNullOrWhiteSpace(cellReference)) return null;
        var index = 0;
        var hasLetter = false;
        foreach (var ch in cellReference)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                index = index * 26 + (ch - 'A' + 1);
                hasLetter = true;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                index = index * 26 + (ch - 'a' + 1);
                hasLetter = true;
            }
            else
            {
                break;
            }
        }
        return hasLetter ? index - 1 : null;
    }

    private static string GetColumnLetter(int zeroBasedIndex)
    {
        var n = zeroBasedIndex + 1;
        var sb = new StringBuilder();
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    private static string SanitizeSheetName(string name)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var cleaned = new string(name.Where(ch => !invalid.Contains(ch)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned)) return "Sheet1";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private static JsonNode? ReadJsonNode(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        return string.IsNullOrWhiteSpace(text) ? new JsonArray() : JsonNode.Parse(text);
    }

    private static void WriteJsonNode(string path, JsonNode? node, bool pretty)
    {
        var opts = new JsonSerializerOptions { WriteIndented = pretty };
        var json = (node ?? new JsonArray()).ToJsonString(opts);
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    private static JsonNode? ReadYamlAsJsonNode(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) return new JsonArray();

        using var reader = new StringReader(text);
        var stream = new YamlStream();
        stream.Load(reader);
        if (stream.Documents.Count == 0) return new JsonArray();

        return YamlNodeToJsonNode(stream.Documents[0].RootNode);
    }

    private static JsonNode? YamlNodeToJsonNode(YamlNode node) =>
        node switch
        {
            YamlMappingNode map => ConvertYamlMap(map),
            YamlSequenceNode seq => ConvertYamlSeq(seq),
            YamlScalarNode scalar => ConvertYamlScalar(scalar),
            _ => null
        };

    private static JsonObject ConvertYamlMap(YamlMappingNode map)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in map.Children)
        {
            var key = k is YamlScalarNode ks ? ks.Value ?? string.Empty : k.ToString();
            obj[key] = YamlNodeToJsonNode(v);
        }
        return obj;
    }

    private static JsonArray ConvertYamlSeq(YamlSequenceNode seq)
    {
        var arr = new JsonArray();
        foreach (var item in seq.Children)
        {
            arr.Add(YamlNodeToJsonNode(item));
        }
        return arr;
    }

    private static JsonNode? ConvertYamlScalar(YamlScalarNode scalar)
    {
        var val = scalar.Value;
        if (val is null) return null;

        // Preserve explicitly quoted YAML strings as strings.
        if (scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
        {
            return JsonValue.Create(val);
        }

        if (string.Equals(val, "null", StringComparison.OrdinalIgnoreCase) || val == "~")
        {
            return null;
        }
        if (bool.TryParse(val, out var b)) return JsonValue.Create(b);
        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) &&
            !double.IsNaN(d) && !double.IsInfinity(d))
        {
            return JsonValue.Create(d);
        }

        return JsonValue.Create(val);
    }

    private static void WriteJsonNodeAsYaml(string path, JsonNode? node)
    {
        var obj = JsonNodeToPlainObject(node);
        var serializer = new SerializerBuilder().Build();
        var yaml = serializer.Serialize(obj);
        File.WriteAllText(path, yaml, new UTF8Encoding(false));
    }

    private static object? JsonNodeToPlainObject(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in obj)
                {
                    dict[kv.Key] = JsonNodeToPlainObject(kv.Value);
                }
                return dict;
            case JsonArray arr:
                var list = new List<object?>(arr.Count);
                foreach (var item in arr)
                {
                    list.Add(JsonNodeToPlainObject(item));
                }
                return list;
            case JsonValue jv:
                if (jv.TryGetValue<bool>(out var b)) return b;
                if (jv.TryGetValue<long>(out var l)) return l;
                if (jv.TryGetValue<double>(out var d)) return d;
                if (jv.TryGetValue<string>(out var s)) return s;
                return jv.ToJsonString();
            default:
                return node.ToJsonString();
        }
    }

    private static JsonArray TableToJsonArray(TabularData table)
    {
        var arr = new JsonArray();
        foreach (var row in table.Rows)
        {
            var obj = new JsonObject();
            foreach (var h in table.Headers)
            {
                row.TryGetValue(h, out var val);
                obj[h] = val switch
                {
                    null => null,
                    JsonNode jn => jn.DeepClone(),
                    bool b => JsonValue.Create(b),
                    long l => JsonValue.Create(l),
                    int i => JsonValue.Create(i),
                    double d => JsonValue.Create(d),
                    _ => JsonValue.Create(val.ToString())
                };
            }
            arr.Add(obj);
        }
        return arr;
    }

    private static TabularData JsonNodeToTable(JsonNode? node)
    {
        var items = node switch
        {
            JsonArray arr => arr.ToList(),
            JsonObject obj => [obj],
            null => [],
            _ => [node]
        };

        var headers = new List<string>();
        var headerSet = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Dictionary<string, object?>>(items.Count);

        foreach (var item in items)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (item is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (headerSet.Add(kv.Key))
                    {
                        headers.Add(kv.Key);
                    }
                    row[kv.Key] = kv.Value switch
                    {
                        null => null,
                        JsonValue jv => JsonNodeToPlainObject(jv),
                        _ => kv.Value.ToJsonString()
                    };
                }
            }
            else
            {
                if (headerSet.Add("value")) headers.Add("value");
                row["value"] = item is JsonValue jv ? JsonNodeToPlainObject(jv) : item?.ToJsonString();
            }
            rows.Add(row);
        }

        return new TabularData(headers, rows);
    }

    private static List<string> MakeUniqueHeaders(IReadOnlyList<string?> rawHeaders)
    {
        var result = new List<string>(rawHeaders.Count);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < rawHeaders.Count; i++)
        {
            var candidate = string.IsNullOrWhiteSpace(rawHeaders[i]) ? $"Column{i + 1}" : rawHeaders[i]!.Trim();
            if (seen.TryGetValue(candidate, out var count))
            {
                seen[candidate] = count + 1;
                result.Add($"{candidate}_{count + 1}");
            }
            else
            {
                seen[candidate] = 1;
                result.Add(candidate);
            }
        }

        return result;
    }

    private static object? ParseScalar(string? text)
    {
        if (text is null) return null;
        if (text.Length == 0) return string.Empty;
        if (bool.TryParse(text, out var b)) return b;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) &&
            !double.IsNaN(d) && !double.IsInfinity(d) &&
            !text.StartsWith("0", StringComparison.Ordinal))
        {
            return d;
        }
        return text;
    }

    private static string FormatCellForText(object? value) =>
        value switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            JsonNode jn => jn.ToJsonString(),
            _ => value.ToString() ?? string.Empty
        };
}
