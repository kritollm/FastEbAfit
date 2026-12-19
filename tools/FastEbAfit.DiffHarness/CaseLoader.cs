#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace FastEbAfit.DiffHarness;

internal static class CaseLoader
{
    public const long MaxInputFileBytes = 100L * 1024L * 1024L;

    private static readonly HashSet<string> AllowedCsvHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "CaseId",
        "ContainerId",
        "ContainerL",
        "ContainerW",
        "ContainerH",
        "ItemId",
        "Dim1",
        "Dim2",
        "Dim3",
        "Quantity",
        "AllowedOrientations"
    };

    private static readonly string[] RequiredCsvHeaders =
    [
        "CaseId",
        "ContainerL",
        "ContainerW",
        "ContainerH",
        "ItemId",
        "Dim1",
        "Dim2",
        "Dim3",
        "Quantity"
    ];

    private static readonly HashSet<string> AllowedJsonRootWrapperProps = new(StringComparer.Ordinal) { "cases" };
    private static readonly HashSet<string> AllowedJsonCaseProps = new(StringComparer.Ordinal) { "name", "container", "items" };
    private static readonly HashSet<string> AllowedJsonContainerProps = new(StringComparer.Ordinal) { "id", "length", "width", "height" };
    private static readonly HashSet<string> AllowedJsonItemProps = new(StringComparer.Ordinal) { "id", "dim1", "dim2", "dim3", "quantity", "allowedOrientations" };

    public static List<OrderCase> LoadFromFile(string path, InputFormat format, int maxUnits)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new DatasetLoadException("Input file path is empty.");
        }

        if (!File.Exists(path))
        {
            throw new DatasetLoadException($"Input file not found: '{path}'.");
        }

        var fileInfo = new FileInfo(path);
        if (fileInfo.Length > MaxInputFileBytes)
        {
            throw new DatasetLoadException($"Input file '{path}' ({fileInfo.Length} bytes) exceeds maximum allowed size ({MaxInputFileBytes} bytes).");
        }

        InputFormat resolved = format;
        if (resolved == InputFormat.Auto)
        {
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                resolved = InputFormat.Json;
            }
            else if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                resolved = InputFormat.Csv;
            }
            else
            {
                throw new DatasetLoadException($"Cannot infer format from extension '{ext}'. Specify '--format json' or '--format csv'.");
            }
        }

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using StreamReader reader = CreateStrictTextReader(fs);

        try
        {
            return resolved switch
            {
                InputFormat.Json => LoadJson(reader.ReadToEnd(), maxUnits),
                InputFormat.Csv => LoadCsv(reader, maxUnits),
                _ => throw new DatasetLoadException($"Unsupported input format '{resolved}'.")
            };
        }
        catch (DecoderFallbackException ex)
        {
            throw new DatasetLoadException($"Invalid text encoding in '{path}': {ex.Message}", ex);
        }
    }

    private static StreamReader CreateStrictTextReader(FileStream fs)
    {
        Span<byte> bom = stackalloc byte[4];
        int read = fs.Read(bom);
        int bomLen = 0;
        Encoding encoding;

        if (read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
        {
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            bomLen = 3;
        }
        else if (read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE)
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
            bomLen = 2;
        }
        else if (read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF)
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
            bomLen = 2;
        }
        else
        {
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            bomLen = 0;
        }

        fs.Seek(bomLen, SeekOrigin.Begin);
        return new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: false);
    }

    public static List<OrderCase> LoadJson(string jsonText, int maxUnits)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            throw new DatasetLoadException("JSON input is empty.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonText, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
        }
        catch (JsonException ex)
        {
            throw new DatasetLoadException($"Invalid JSON syntax: {ex.Message}", ex);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            var cases = new List<OrderCase>();
            var seenNames = new HashSet<string>(StringComparer.Ordinal);

            if (root.ValueKind == JsonValueKind.Array)
            {
                int idx = 1;
                foreach (JsonElement elem in root.EnumerateArray())
                {
                    OrderCase parsed = ParseJsonCase(elem, idx++, maxUnits, $"$[{idx - 2}]");
                    AddUniqueCase(cases, seenNames, parsed);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                var rootProps = ReadUniqueObjectProperties(root, "$");
                bool hasCases = rootProps.ContainsKey("cases");
                bool hasSingleFields = rootProps.ContainsKey("container") || rootProps.ContainsKey("items") || rootProps.ContainsKey("name");

                if (hasCases && hasSingleFields)
                {
                    throw new DatasetLoadException("JSON root object at '$' is ambiguous: cannot mix 'cases' with single-case fields ('name', 'container', 'items').");
                }

                if (hasCases)
                {
                    EnsureAllowedProperties(rootProps, AllowedJsonRootWrapperProps, "$");
                    JsonElement casesElem = rootProps["cases"];
                    if (casesElem.ValueKind != JsonValueKind.Array)
                    {
                        throw new DatasetLoadException("JSON property '$.cases' must be an array.");
                    }

                    int idx = 1;
                    foreach (JsonElement elem in casesElem.EnumerateArray())
                    {
                        OrderCase parsed = ParseJsonCase(elem, idx++, maxUnits, $"$.cases[{idx - 2}]");
                        AddUniqueCase(cases, seenNames, parsed);
                    }
                }
                else
                {
                    OrderCase parsed = ParseJsonCase(root, 1, maxUnits, "$");
                    AddUniqueCase(cases, seenNames, parsed);
                }
            }
            else
            {
                throw new DatasetLoadException($"JSON root must be an object or array, got {root.ValueKind}.");
            }

            if (cases.Count == 0)
            {
                throw new DatasetLoadException("JSON dataset contains zero cases.");
            }

            return cases;
        }
    }

    private static void AddUniqueCase(List<OrderCase> cases, HashSet<string> seenNames, OrderCase orderCase)
    {
        if (!seenNames.Add(orderCase.Name))
        {
            throw new DatasetLoadException($"Duplicate case name '{orderCase.Name}'. Every case must have a unique name.");
        }
        cases.Add(orderCase);
    }

    private static OrderCase ParseJsonCase(JsonElement elem, int defaultContainerId, int maxUnits, string jsonPath)
    {
        if (elem.ValueKind != JsonValueKind.Object)
        {
            throw new DatasetLoadException($"Expected JSON object at '{jsonPath}', got {elem.ValueKind}.");
        }

        var props = ReadUniqueObjectProperties(elem, jsonPath);
        EnsureAllowedProperties(props, AllowedJsonCaseProps, jsonPath);

        string name = ReadRequiredNonEmptyString(props, "name", jsonPath);

        if (!props.TryGetValue("container", out JsonElement containerElem))
        {
            throw new DatasetLoadException($"Missing required property '{jsonPath}.container'.");
        }
        PackingContainerSpec container = ParseJsonContainer(containerElem, defaultContainerId, $"{jsonPath}.container");

        if (!props.TryGetValue("items", out JsonElement itemsElem) || itemsElem.ValueKind != JsonValueKind.Array)
        {
            throw new DatasetLoadException($"Missing or invalid array property '{jsonPath}.items'.");
        }

        var items = new List<PackingItemSpec>();
        int totalUnits = 0;
        bool hasConstraints = false;
        int itemIdx = 0;
        foreach (JsonElement itemElem in itemsElem.EnumerateArray())
        {
            PackingItemSpec spec = ParseJsonItem(itemElem, $"{jsonPath}.items[{itemIdx++}]");
            totalUnits = AddUnitsChecked(totalUnits, spec.Quantity, maxUnits, name);
            if ((spec.AllowedOrientations & ItemOrientations.All) != ItemOrientations.All)
            {
                hasConstraints = true;
            }
            items.Add(spec);
        }

        if (items.Count == 0)
        {
            throw new DatasetLoadException($"Case '{name}' at '{jsonPath}.items' contains zero items.");
        }

        return new OrderCase(name, container, items, totalUnits, hasConstraints);
    }

    private static PackingContainerSpec ParseJsonContainer(JsonElement elem, int defaultId, string jsonPath)
    {
        if (elem.ValueKind != JsonValueKind.Object)
        {
            throw new DatasetLoadException($"Expected JSON object at '{jsonPath}', got {elem.ValueKind}.");
        }

        var props = ReadUniqueObjectProperties(elem, jsonPath);
        EnsureAllowedProperties(props, AllowedJsonContainerProps, jsonPath);

        int id = props.TryGetValue("id", out JsonElement idElem)
            ? ReadInt(idElem, $"{jsonPath}.id")
            : defaultId;
        decimal length = ReadRequiredPositiveExactDecimal(props, "length", jsonPath);
        decimal width = ReadRequiredPositiveExactDecimal(props, "width", jsonPath);
        decimal height = ReadRequiredPositiveExactDecimal(props, "height", jsonPath);

        return new PackingContainerSpec(id, length, width, height);
    }

    private static PackingItemSpec ParseJsonItem(JsonElement elem, string jsonPath)
    {
        if (elem.ValueKind != JsonValueKind.Object)
        {
            throw new DatasetLoadException($"Expected JSON object at '{jsonPath}', got {elem.ValueKind}.");
        }

        var props = ReadUniqueObjectProperties(elem, jsonPath);
        EnsureAllowedProperties(props, AllowedJsonItemProps, jsonPath);

        if (!props.TryGetValue("id", out JsonElement idElem))
        {
            throw new DatasetLoadException($"Missing required property '{jsonPath}.id'.");
        }
        int id = ReadInt(idElem, $"{jsonPath}.id");
        decimal d1 = ReadRequiredPositiveExactDecimal(props, "dim1", jsonPath);
        decimal d2 = ReadRequiredPositiveExactDecimal(props, "dim2", jsonPath);
        decimal d3 = ReadRequiredPositiveExactDecimal(props, "dim3", jsonPath);

        if (!props.TryGetValue("quantity", out JsonElement qtyElem))
        {
            throw new DatasetLoadException($"Missing required property '{jsonPath}.quantity'.");
        }
        int quantity = ReadInt(qtyElem, $"{jsonPath}.quantity");
        if (quantity < 1)
        {
            throw new DatasetLoadException($"Property '{jsonPath}.quantity' must be >= 1, got {quantity}.");
        }

        ItemOrientations orientations = ItemOrientations.All;
        if (props.TryGetValue("allowedOrientations", out JsonElement orientElem))
        {
            if (orientElem.ValueKind == JsonValueKind.Null)
            {
                throw new DatasetLoadException($"Property '{jsonPath}.allowedOrientations' cannot be null.");
            }
            if (orientElem.ValueKind != JsonValueKind.String)
            {
                throw new DatasetLoadException($"Property '{jsonPath}.allowedOrientations' must be a string.");
            }
            string rawOrient;
            try
            {
                rawOrient = orientElem.GetString() ?? string.Empty;
            }
            catch (InvalidOperationException ex)
            {
                throw new DatasetLoadException($"Invalid Unicode string in '{jsonPath}.allowedOrientations': {ex.Message}", ex);
            }
            if (!ExactMath.TryParseStrictOrientations(rawOrient, out orientations, out string? orientErr))
            {
                throw new DatasetLoadException($"Property '{jsonPath}.allowedOrientations': {orientErr}");
            }
        }

        return new PackingItemSpec(id, d1, d2, d3, quantity, orientations);
    }

    private static Dictionary<string, JsonElement> ReadUniqueObjectProperties(JsonElement obj, string jsonPath)
    {
        var exact = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var caseInsensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            string propName;
            try
            {
                propName = prop.Name;
            }
            catch (InvalidOperationException ex)
            {
                throw new DatasetLoadException($"Invalid Unicode property name in '{jsonPath}': {ex.Message}", ex);
            }

            if (!caseInsensitive.Add(propName))
            {
                throw new DatasetLoadException($"Duplicate JSON property '{propName}' in '{jsonPath}'.");
            }
            exact[propName] = prop.Value;
        }

        return exact;
    }

    private static void EnsureAllowedProperties(Dictionary<string, JsonElement> props, HashSet<string> allowed, string jsonPath)
    {
        foreach (string key in props.Keys)
        {
            if (!allowed.Contains(key))
            {
                throw new DatasetLoadException($"Unknown JSON property '{key}' in '{jsonPath}'. Allowed: {string.Join(", ", allowed)}.");
            }
        }
    }

    private static string ReadRequiredNonEmptyString(Dictionary<string, JsonElement> props, string name, string jsonPath)
    {
        if (!props.TryGetValue(name, out JsonElement elem))
        {
            throw new DatasetLoadException($"Missing required property '{jsonPath}.{name}'.");
        }
        if (elem.ValueKind != JsonValueKind.String)
        {
            throw new DatasetLoadException($"Property '{jsonPath}.{name}' must be a string.");
        }
        string? str;
        try
        {
            str = elem.GetString();
        }
        catch (InvalidOperationException ex)
        {
            throw new DatasetLoadException($"Invalid Unicode string in '{jsonPath}.{name}': {ex.Message}", ex);
        }
        if (string.IsNullOrWhiteSpace(str))
        {
            throw new DatasetLoadException($"Property '{jsonPath}.{name}' cannot be empty.");
        }
        return str;
    }

    private static int ReadInt(JsonElement elem, string jsonPath)
    {
        if (elem.ValueKind != JsonValueKind.Number)
        {
            throw new DatasetLoadException($"Property '{jsonPath}' must be an integer.");
        }
        string raw = elem.GetRawText();
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int val))
        {
            throw new DatasetLoadException($"Property '{jsonPath}' must be a 32-bit integer, got '{raw}'.");
        }
        return val;
    }

    private static decimal ReadRequiredPositiveExactDecimal(Dictionary<string, JsonElement> props, string name, string jsonPath)
    {
        if (!props.TryGetValue(name, out JsonElement elem))
        {
            throw new DatasetLoadException($"Missing required property '{jsonPath}.{name}'.");
        }
        if (elem.ValueKind != JsonValueKind.Number)
        {
            throw new DatasetLoadException($"Property '{jsonPath}.{name}' must be a JSON number.");
        }
        string raw = elem.GetRawText();
        if (!ExactMath.TryParseExactDecimal(raw, out decimal val, out string? err))
        {
            throw new DatasetLoadException($"Property '{jsonPath}.{name}': {err}");
        }
        if (val <= 0m)
        {
            throw new DatasetLoadException($"Property '{jsonPath}.{name}' must be > 0, got {raw}.");
        }
        return val;
    }

    public static List<OrderCase> LoadCsv(TextReader reader, int maxUnits)
    {
        using IEnumerator<CsvRecord> enumerator = CsvReader.ReadRecords(reader).GetEnumerator();
        if (!enumerator.MoveNext())
        {
            throw new DatasetLoadException("CSV input is empty.");
        }

        CsvRecord header = enumerator.Current;
        if (header.Fields.Count == 1 && header.Fields[0].Contains(';', StringComparison.Ordinal))
        {
            throw new DatasetLoadException("Detected ';' delimiter in CSV header. Please use ',' as column delimiter and '.' as decimal separator.");
        }

        var colMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int c = 0; c < header.Fields.Count; c++)
        {
            string colName = header.Fields[c].Trim();
            if (colName.Length == 0)
            {
                throw new DatasetLoadException($"CSV header on line {header.StartLine} contains an empty column name at index {c}.");
            }
            if (!AllowedCsvHeaders.Contains(colName))
            {
                throw new DatasetLoadException($"Unknown CSV column '{colName}' on line {header.StartLine}. Allowed: {string.Join(", ", AllowedCsvHeaders)}.");
            }
            if (!colMap.TryAdd(colName, c))
            {
                throw new DatasetLoadException($"Duplicate CSV column '{colName}' on line {header.StartLine}.");
            }
        }

        foreach (string req in RequiredCsvHeaders)
        {
            if (!colMap.ContainsKey(req))
            {
                throw new DatasetLoadException($"Missing required CSV header column '{req}'. Required: {string.Join(", ", RequiredCsvHeaders)}.");
            }
        }

        int iCaseId = colMap["CaseId"];
        int iContainerL = colMap["ContainerL"];
        int iContainerW = colMap["ContainerW"];
        int iContainerH = colMap["ContainerH"];
        int iItemId = colMap["ItemId"];
        int iDim1 = colMap["Dim1"];
        int iDim2 = colMap["Dim2"];
        int iDim3 = colMap["Dim3"];
        int iQuantity = colMap["Quantity"];
        int iContainerId = colMap.TryGetValue("ContainerId", out int cidIdx) ? cidIdx : -1;
        int iOrient = colMap.TryGetValue("AllowedOrientations", out int orientIdx) ? orientIdx : -1;

        var caseBuilders = new Dictionary<string, CsvCaseBuilder>(StringComparer.Ordinal);
        var caseOrder = new List<string>();
        int nextContainerId = 1;

        while (enumerator.MoveNext())
        {
            CsvRecord rec = enumerator.Current;
            if (rec.Fields.Count != header.Fields.Count)
            {
                throw new DatasetLoadException($"CSV line {rec.StartLine}: expected {header.Fields.Count} column(s), got {rec.Fields.Count}.");
            }

            // Preserve exact CaseId content (RFC 4180 treats spaces as significant, e.g. "A" vs "A ").
            string caseId = rec.Fields[iCaseId];
            if (string.IsNullOrWhiteSpace(caseId))
            {
                throw new DatasetLoadException($"CSV line {rec.StartLine}: 'CaseId' cannot be empty.");
            }

            decimal cL = ParseCsvPositiveDecimal(rec.Fields[iContainerL], "ContainerL", rec.StartLine);
            decimal cW = ParseCsvPositiveDecimal(rec.Fields[iContainerW], "ContainerW", rec.StartLine);
            decimal cH = ParseCsvPositiveDecimal(rec.Fields[iContainerH], "ContainerH", rec.StartLine);

            int? explicitContainerId = null;
            if (iContainerId >= 0)
            {
                string rawCid = rec.Fields[iContainerId].Trim();
                if (rawCid.Length > 0)
                {
                    if (!int.TryParse(rawCid, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsedCid))
                    {
                        throw new DatasetLoadException($"CSV line {rec.StartLine}: invalid integer for 'ContainerId': '{rawCid}'.");
                    }
                    explicitContainerId = parsedCid;
                }
            }

            int itemId = ParseCsvInt(rec.Fields[iItemId], "ItemId", rec.StartLine);
            decimal d1 = ParseCsvPositiveDecimal(rec.Fields[iDim1], "Dim1", rec.StartLine);
            decimal d2 = ParseCsvPositiveDecimal(rec.Fields[iDim2], "Dim2", rec.StartLine);
            decimal d3 = ParseCsvPositiveDecimal(rec.Fields[iDim3], "Dim3", rec.StartLine);
            int quantity = ParseCsvInt(rec.Fields[iQuantity], "Quantity", rec.StartLine);
            if (quantity < 1)
            {
                throw new DatasetLoadException($"CSV line {rec.StartLine}: 'Quantity' must be >= 1, got {quantity}.");
            }

            ItemOrientations orientations = ItemOrientations.All;
            if (iOrient >= 0)
            {
                string rawOrient = rec.Fields[iOrient].Trim();
                if (rawOrient.Length > 0)
                {
                    if (!ExactMath.TryParseStrictOrientations(rawOrient, out orientations, out string? orientErr))
                    {
                        throw new DatasetLoadException($"CSV line {rec.StartLine}, column 'AllowedOrientations': {orientErr}");
                    }
                }
            }

            BigInteger exL = ExactMath.ToExact28(cL);
            BigInteger exW = ExactMath.ToExact28(cW);
            BigInteger exH = ExactMath.ToExact28(cH);

            if (!caseBuilders.TryGetValue(caseId, out CsvCaseBuilder? builder))
            {
                int assignedId = explicitContainerId ?? nextContainerId;
                nextContainerId++;
                builder = new CsvCaseBuilder(caseId, assignedId, explicitContainerId, cL, cW, cH, exL, exW, exH, rec.StartLine);
                caseBuilders[caseId] = builder;
                caseOrder.Add(caseId);
            }
            else
            {
                if (builder.ExactL != exL || builder.ExactW != exW || builder.ExactH != exH)
                {
                    throw new DatasetLoadException(string.Create(CultureInfo.InvariantCulture,
                        $"CSV line {rec.StartLine}: inconsistent container dimensions for CaseId '{caseId}' " +
                        $"({cL}x{cW}x{cH} vs. {builder.ContainerL}x{builder.ContainerW}x{builder.ContainerH} from line {builder.FirstLine})."));
                }
                if (explicitContainerId.HasValue)
                {
                    if (builder.ExplicitContainerId.HasValue && builder.ExplicitContainerId.Value != explicitContainerId.Value)
                    {
                        throw new DatasetLoadException(
                            $"CSV line {rec.StartLine}: inconsistent ContainerId for CaseId '{caseId}' " +
                            $"({explicitContainerId.Value} vs. {builder.ExplicitContainerId.Value} from line {builder.FirstLine}).");
                    }
                    if (!builder.ExplicitContainerId.HasValue)
                    {
                        throw new DatasetLoadException(
                            $"CSV line {rec.StartLine}: inconsistent ContainerId for CaseId '{caseId}' " +
                            $"({explicitContainerId.Value} vs. blank on line {builder.FirstLine}).");
                    }
                }
                else if (builder.ExplicitContainerId.HasValue)
                {
                    throw new DatasetLoadException(
                        $"CSV line {rec.StartLine}: inconsistent ContainerId for CaseId '{caseId}' " +
                        $"(blank vs. {builder.ExplicitContainerId.Value} from line {builder.FirstLine}).");
                }
            }

            builder.TotalUnits = AddUnitsChecked(builder.TotalUnits, quantity, maxUnits, caseId);
            if ((orientations & ItemOrientations.All) != ItemOrientations.All)
            {
                builder.HasConstraints = true;
            }
            builder.Items.Add(new PackingItemSpec(itemId, d1, d2, d3, quantity, orientations));
        }

        if (caseOrder.Count == 0)
        {
            throw new DatasetLoadException("CSV input contains a header row but zero data rows.");
        }

        var result = new List<OrderCase>(caseOrder.Count);
        foreach (string caseId in caseOrder)
        {
            CsvCaseBuilder b = caseBuilders[caseId];
            result.Add(new OrderCase(
                b.CaseId,
                new PackingContainerSpec(b.ContainerId, b.ContainerL, b.ContainerW, b.ContainerH),
                b.Items,
                b.TotalUnits,
                b.HasConstraints));
        }

        return result;
    }

    private static decimal ParseCsvPositiveDecimal(string raw, string colName, int line)
    {
        if (!ExactMath.TryParseExactDecimal(raw, out decimal val, out string? err))
        {
            throw new DatasetLoadException($"CSV line {line}, column '{colName}': {err}");
        }
        if (val <= 0m)
        {
            throw new DatasetLoadException($"CSV line {line}, column '{colName}' must be > 0, got '{raw}'.");
        }
        return val;
    }

    private static int ParseCsvInt(string raw, string colName, int line)
    {
        string trimmed = raw.Trim();
        if (!int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int val))
        {
            throw new DatasetLoadException($"CSV line {line}, column '{colName}': invalid 32-bit integer '{raw}'.");
        }
        return val;
    }

    private static int AddUnitsChecked(int current, int quantity, int maxUnits, string caseName)
    {
        long next = (long)current + quantity;
        if (next > maxUnits)
        {
            throw new DatasetLoadException(
                $"Case '{caseName}' exceeds maximum allowed expanded units ({maxUnits}). " +
                $"Use '--max-units <N>' to raise the limit if intentional.");
        }
        return (int)next;
    }

    private sealed class CsvCaseBuilder
    {
        public CsvCaseBuilder(
            string caseId,
            int containerId,
            int? explicitContainerId,
            decimal cL,
            decimal cW,
            decimal cH,
            BigInteger exL,
            BigInteger exW,
            BigInteger exH,
            int firstLine)
        {
            CaseId = caseId;
            ContainerId = containerId;
            ExplicitContainerId = explicitContainerId;
            ContainerL = cL;
            ContainerW = cW;
            ContainerH = cH;
            ExactL = exL;
            ExactW = exW;
            ExactH = exH;
            FirstLine = firstLine;
        }

        public string CaseId { get; }
        public int ContainerId { get; }
        public int? ExplicitContainerId { get; }
        public decimal ContainerL { get; }
        public decimal ContainerW { get; }
        public decimal ContainerH { get; }
        public BigInteger ExactL { get; }
        public BigInteger ExactW { get; }
        public BigInteger ExactH { get; }
        public int FirstLine { get; }
        public List<PackingItemSpec> Items { get; } = new();
        public int TotalUnits { get; set; }
        public bool HasConstraints { get; set; }
    }
}
