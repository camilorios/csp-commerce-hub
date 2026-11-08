using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace CspCommerce.Api.Billing;

/// <summary>Which file Finance uploaded, as recognized from its header.</summary>
public enum ReconciliationFileKind
{
    /// <summary>New commerce billed invoice reconciliation ("invoice reconciliation" of a G invoice): the supported file.</summary>
    InvoiceReconciliation,

    /// <summary>Billed or unbilled daily rated usage (Azure meters per day). Not a substitute for the invoice reconciliation.</summary>
    DailyRatedUsage,

    /// <summary>The license-based price list (it belongs in Catalog → Price list).</summary>
    PriceList,

    /// <summary>Legacy (D invoice) license or usage reconciliation.</summary>
    Legacy,

    Unknown,
}

public sealed record ReconciliationFileInfo(ReconciliationFileKind Kind, string Format, string? Delimiter, string Encoding,
    IReadOnlyList<string> Columns, IReadOnlyList<string> MissingColumns, string? FirstInvoiceNumber);

/// <summary>The uploaded file is not a usable reconciliation file; the message is shown to Finance as is.</summary>
public sealed class ReconciliationFileException(string message) : Exception(message);

/// <summary>
/// Reads Microsoft's new commerce billed invoice reconciliation as Finance downloads it from Partner Center
/// (Billing → Billing overview (NCE) → invoice → Reconciliation file → Download report): CSV with a UTF-8 BOM, numbers
/// written as text with a leading apostrophe (<c>'60.00000000000000000000</c>) or in scientific notation
/// (<c>'0E-20</c>), ISO 8601 dates and quoted fields holding commas and JSON (<c>ReferenceId</c>,
/// <c>PriceAdjustmentDescription</c>). It also accepts the same file re-saved by Excel in a Spanish locale (semicolons,
/// decimal comma, d/M/yyyy dates, Windows-1252), a .zip or .gz around it, and the JSON lines that the Graph export
/// (billed reconciliation API v2) produces. Columns are matched ignoring case, spaces, underscores and hyphens.
/// Sources: learn.microsoft.com/partner-center/billing/modern-invoice-reconciliation-file and
/// learn.microsoft.com/partner-center/developer/billed-invoice-reconciliation.
/// </summary>
public static class ReconciliationFile
{
    /// <summary>Upload limit (compressed or not). Partner Center zips large files; a zip is recommended above ~100 MB.</summary>
    public const long MaxUploadBytes = 512L * 1024 * 1024;

    /// <summary>Guard against zip bombs: the decompressed reconciliation may not exceed this.</summary>
    public const long MaxUncompressedBytes = 4L * 1024 * 1024 * 1024;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new LenientStringConverter(), new LenientDecimalConverter() },
    };

    /// <summary>Columns the re-billing needs. InvoiceNumber may come from the form instead.</summary>
    private static readonly string[] Required = ["CustomerId", "ProductId", "Subtotal", "Currency"];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["customertenantid"] = "CustomerId",
        ["invoiceid"] = "InvoiceNumber",
        ["invoiceno"] = "InvoiceNumber",
        ["pretaxtotal"] = "Subtotal",
        ["subtotalamount"] = "Subtotal",
        ["billingcurrency"] = "Currency",
        ["skuid"] = "SkuId",
        ["sku"] = "SkuId",
    };

    private static readonly string[] Fields =
    [
        "CustomerId", "CustomerName", "InvoiceNumber", "OrderId", "ProductId", "SkuId", "AvailabilityId", "ProductName",
        "SubscriptionId", "ChargeType", "TermAndBillingCycle", "UnitPrice", "EffectiveUnitPrice", "BillableQuantity",
        "Quantity", "Subtotal", "TaxTotal", "Total", "Currency", "ChargeStartDate", "ChargeEndDate", "CreditReasonCode",
        "ReferenceId",
    ];

    internal static string NormalizeHeader(string header)
    {
        var key = new string(header.Trim().Trim('\uFEFF', '"').Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (Aliases.TryGetValue(key, out var alias))
        {
            return alias;
        }
        return Fields.FirstOrDefault(f => f.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? key;
    }

    /// <summary>Reads only the header and the first row: fast feedback before the upload is accepted.</summary>
    public static async Task<ReconciliationFileInfo> InspectAsync(string path, CancellationToken ct)
    {
        await using var opened = await OpenAsync(path, ct);
        if (opened.Format.StartsWith("jsonl", StringComparison.Ordinal))
        {
            var first = await ReadJsonLinesAsync(opened.Reader, ct).FirstOrDefaultAsync(ct);
            return new ReconciliationFileInfo(ReconciliationFileKind.InvoiceReconciliation, opened.Format, null, opened.EncodingName,
                [], first?.CustomerId is null ? ["CustomerId"] : [], first?.InvoiceNumber);
        }
        var csv = new CsvReader(opened.Reader);
        var header = await csv.ReadHeaderAsync(ct) ?? throw new ReconciliationFileException("El archivo está vacío.");
        var columns = header.Select(NormalizeHeader).ToList();
        var kind = Classify(columns);
        var missing = Required.Where(r => !columns.Contains(r)).ToList();
        string? invoice = null;
        if (await csv.ReadRowAsync(ct) is { } row && columns.IndexOf("InvoiceNumber") is >= 0 and var i && i < row.Count)
        {
            invoice = Clean(row[i]);
        }
        return new ReconciliationFileInfo(kind, opened.Format, csv.Delimiter.ToString(), opened.EncodingName, header, missing, invoice);
    }

    /// <summary>Explains, in Finance's terms, why a file cannot be used; null when it is a usable reconciliation.</summary>
    public static string? Problem(ReconciliationFileInfo info) => info.Kind switch
    {
        ReconciliationFileKind.DailyRatedUsage =>
            "Este archivo es el de uso diario calificado (daily rated usage). Sube la conciliación de la factura: Partner Center → Facturación → Información general de facturación (NCE) → número de factura → Archivo de conciliación → Descargar informe.",
        ReconciliationFileKind.PriceList => "Este archivo es una lista de precios; se carga en Catálogo y precios → Lista de precios, no en Facturación.",
        ReconciliationFileKind.Legacy => "Este archivo es de una factura heredada (D…). Solo se admiten facturas de comercio nuevo (G…).",
        _ when info.MissingColumns.Count > 0 =>
            $"No es una conciliación de factura de comercio nuevo: faltan las columnas {string.Join(", ", info.MissingColumns)}. Columnas encontradas: {Preview(info.Columns)}.",
        _ => null,
    };

    private static string Preview(IReadOnlyList<string> columns) =>
        columns.Count == 0 ? "(ninguna)" : string.Join(", ", columns.Take(12)) + (columns.Count > 12 ? $" … ({columns.Count} en total)" : "");

    private static ReconciliationFileKind Classify(List<string> c)
    {
        if (c.Contains("usagedate") || c.Contains("meterid") || c.Contains("billingpretaxtotal"))
        {
            return ReconciliationFileKind.DailyRatedUsage;
        }
        if (c.Contains("syndicationpartnersubscriptionnumber") || c.Contains("durablesofferid"))
        {
            return ReconciliationFileKind.Legacy;
        }
        if ((c.Contains("producttitle") || c.Contains("erpprice")) && !c.Contains("CustomerId"))
        {
            return ReconciliationFileKind.PriceList;
        }
        return c.Contains("CustomerId") && c.Contains("Subtotal") ? ReconciliationFileKind.InvoiceReconciliation : ReconciliationFileKind.Unknown;
    }

    /// <summary>Streams every line of the file. Row numbers in errors count the header as row 1, as Excel does.</summary>
    public static async IAsyncEnumerable<ReconciliationRecord> ReadAsync(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var opened = await OpenAsync(path, ct);
        if (opened.Format.StartsWith("jsonl", StringComparison.Ordinal))
        {
            await foreach (var r in ReadJsonLinesAsync(opened.Reader, ct))
            {
                yield return r;
            }
            yield break;
        }
        var csv = new CsvReader(opened.Reader);
        var header = await csv.ReadHeaderAsync(ct) ?? throw new ReconciliationFileException("El archivo está vacío.");
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < header.Count; i++)
        {
            index.TryAdd(NormalizeHeader(header[i]), i);
        }
        var commaDecimals = csv.Delimiter == ';';
        while (await csv.ReadRowAsync(ct) is { } row)
        {
            if (row.Count == 1 && string.IsNullOrWhiteSpace(row[0]))
            {
                continue;
            }
            var rowNumber = csv.RowNumber;
            string? S(string name) => index.TryGetValue(name, out var i) && i < row.Count ? Clean(row[i]) : null;
            decimal? D(string name)
            {
                var text = S(name);
                if (text is null)
                {
                    return null;
                }
                return ParseDecimal(text, commaDecimals)
                    ?? throw new ReconciliationFileException($"Fila {rowNumber}, columna {name}: «{Truncate(text)}» no es un número válido.");
            }
            DateTimeOffset? T(string name)
            {
                var text = S(name);
                if (text is null)
                {
                    return null;
                }
                return ParseDate(text, dayFirst: commaDecimals)
                    ?? throw new ReconciliationFileException($"Fila {rowNumber}, columna {name}: «{Truncate(text)}» no es una fecha válida.");
            }
            yield return new ReconciliationRecord(
                S("CustomerId"), S("CustomerName"), S("InvoiceNumber"), S("OrderId"), S("ProductId"), S("SkuId"),
                S("AvailabilityId"), S("ProductName"), S("SubscriptionId"), S("ChargeType"), S("TermAndBillingCycle"),
                D("UnitPrice"), D("EffectiveUnitPrice"), D("BillableQuantity"), D("Quantity"), D("Subtotal"),
                D("TaxTotal"), D("Total"), S("Currency"), T("ChargeStartDate"), T("ChargeEndDate"),
                S("CreditReasonCode"), S("ReferenceId"));
        }
    }

    private static string Truncate(string text) => text.Length > 40 ? text[..40] + "…" : text;

    /// <summary>Empty cells become null; Excel's text guard (a leading apostrophe) is dropped.</summary>
    internal static string? Clean(string? value)
    {
        var v = value?.Trim();
        if (v is { Length: > 0 } && v[0] == '\'')
        {
            v = v[1..].Trim();
        }
        return string.IsNullOrEmpty(v) ? null : v;
    }

    /// <summary>
    /// Invariant first (<c>60.000000000000000000000</c>, <c>0E-20</c>); then the decimal comma Excel writes in Spanish
    /// locales (<c>60,5</c>, <c>1.234,56</c>). With both separators the last one is the decimal separator.
    /// </summary>
    internal static decimal? ParseDecimal(string text, bool commaDecimals = false)
    {
        var t = text.Trim().TrimStart('\'').Replace("\u00A0", "").Replace(" ", "");
        if (t.StartsWith('(') && t.EndsWith(')'))
        {
            t = "-" + t[1..^1];
        }
        if (!commaDecimals && decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }
        var comma = t.LastIndexOf(',');
        var dot = t.LastIndexOf('.');
        string normalized = comma >= 0 && dot >= 0
            ? comma > dot ? t.Replace(".", "").Replace(',', '.') : t.Replace(",", "")
            : comma >= 0 ? t.Replace(',', '.') : t;
        if (decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return value;
        }
        // Values beyond decimal's range or precision (Microsoft writes up to 33 decimals): round through double.
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) && Math.Abs(d) < 7.9e27
            ? (decimal)d
            : null;
    }

    private static readonly string[] DayFirst = ["d/M/yyyy H:mm:ss", "d/M/yyyy H:mm", "d/M/yyyy h:mm:ss tt", "d/M/yyyy", "d-M-yyyy", "d.M.yyyy"];
    private static readonly string[] MonthFirst = ["M/d/yyyy h:mm:ss tt", "M/d/yyyy H:mm:ss", "M/d/yyyy H:mm", "M/d/yyyy"];

    /// <summary>
    /// ISO 8601 as Microsoft writes it, always taken as UTC when it has no offset. Slash dates are month-first (en-US
    /// Partner Center) unless the file came from a Spanish-locale Excel (semicolons), where they are day-first.
    /// </summary>
    internal static DateTimeOffset? ParseDate(string text, bool dayFirst)
    {
        var t = text.Trim();
        const DateTimeStyles Utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces;
        if (t.Length >= 10 && char.IsDigit(t[0]) && t[4] == '-' &&
            DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, Utc, out var iso))
        {
            return iso;
        }
        var formats = dayFirst ? DayFirst.Concat(MonthFirst) : MonthFirst.Concat(DayFirst);
        foreach (var format in formats)
        {
            if (DateTimeOffset.TryParseExact(t, format, CultureInfo.InvariantCulture, Utc, out var parsed))
            {
                return parsed;
            }
        }
        return DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, Utc, out var any) ? any : null;
    }

    private static async IAsyncEnumerable<ReconciliationRecord> ReadJsonLinesAsync(TextReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        var lineNumber = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            ReconciliationRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<ReconciliationRecord>(line, Json);
            }
            catch (JsonException ex)
            {
                throw new ReconciliationFileException($"Línea {lineNumber}: JSON no válido ({ex.Message}).");
            }
            if (record is not null)
            {
                yield return record;
            }
        }
    }

    private sealed class OpenedFile(Stream file, Stream content, TextReader reader, string format, string encodingName) : IAsyncDisposable
    {
        public TextReader Reader { get; } = reader;
        public string Format { get; } = format;
        public string EncodingName { get; } = encodingName;

        public async ValueTask DisposeAsync()
        {
            Reader.Dispose();
            await content.DisposeAsync();
            await file.DisposeAsync();
        }
    }

    /// <summary>Unwraps zip/gzip, picks the encoding (BOM, else strict UTF-8, else Windows-1252) and the format.</summary>
    private static async Task<OpenedFile> OpenAsync(string path, CancellationToken ct)
    {
        var encoding = await DetectEncodingAsync(path, ct);
        var (content, owner, wrapper) = await OpenContentAsync(path, ct);
        var reader = new StreamReader(content, encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16);
        var first = reader.Peek();
        while (first is ' ' or '\r' or '\n' or '\t' or '\uFEFF')
        {
            reader.Read();
            first = reader.Peek();
        }
        var format = (first == '{' ? "jsonl" : "csv") + wrapper;
        return new OpenedFile(owner, content, reader, format, reader.CurrentEncoding.WebName);
    }

    private static async Task<(Stream Content, Stream Owner, string Wrapper)> OpenContentAsync(string path, CancellationToken ct)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var magic = new byte[4];
        var read = await file.ReadAtLeastAsync(magic, 4, throwOnEndOfStream: false, ct);
        file.Position = 0;
        if (read >= 4 && magic[0] == 0x50 && magic[1] == 0x4B && magic[2] == 0x03 && magic[3] == 0x04)
        {
            var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            var entry = zip.Entries
                .Where(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || e.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.Length).FirstOrDefault();
            if (entry is null)
            {
                zip.Dispose();
                throw new ReconciliationFileException("El .zip no contiene un archivo .csv de conciliación.");
            }
            if (entry.Length > MaxUncompressedBytes)
            {
                zip.Dispose();
                throw new ReconciliationFileException("El archivo descomprimido es demasiado grande.");
            }
            return (new LimitedReadStream(entry.Open(), MaxUncompressedBytes), new ZipOwner(zip), ".zip");
        }
        if (read >= 2 && magic[0] == 0x1F && magic[1] == 0x8B)
        {
            return (new LimitedReadStream(new GZipStream(file, CompressionMode.Decompress, leaveOpen: true), MaxUncompressedBytes), file, ".gz");
        }
        return (new LimitedReadStream(file, MaxUncompressedBytes, ownsInner: false), file, "");
    }

    /// <summary>
    /// A BOM wins. Without one, UTF-8 is used when the content is valid UTF-8; otherwise the file came from Excel's
    /// "CSV (delimitado por comas)" in Windows-1252, which would otherwise turn "Compañía" into "Compa�ía".
    /// </summary>
    private static async Task<Encoding> DetectEncodingAsync(string path, CancellationToken ct)
    {
        var (content, owner, _) = await OpenContentAsync(path, ct);
        await using (owner)
        await using (content)
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
            var buffer = new byte[1 << 16];
            var chars = new char[(1 << 16) + 8];
            var first = true;
            int n;
            while ((n = await content.ReadAsync(buffer, ct)) > 0)
            {
                if (first)
                {
                    first = false;
                    if (n >= 2 && (buffer[0] == 0xFF && buffer[1] == 0xFE || buffer[0] == 0xFE && buffer[1] == 0xFF) || n >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                    {
                        return new UTF8Encoding(false); // the BOM decides inside StreamReader
                    }
                }
                try
                {
                    strict.GetChars(buffer, 0, n, chars, 0, flush: false);
                }
                catch (DecoderFallbackException)
                {
                    return Windows1252;
                }
            }
            return new UTF8Encoding(false);
        }
    }

    private static readonly Encoding Windows1252 = CreateWindows1252();

    private static Encoding CreateWindows1252()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    private sealed class ZipOwner(ZipArchive zip) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                zip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class LimitedReadStream(Stream inner, long limit, bool ownsInner = true) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int n)
        {
            _read += n;
            return _read > limit ? throw new ReconciliationFileException("El archivo descomprimido es demasiado grande.") : n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ownsInner)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>RFC 4180 reader: quoted fields with delimiters, doubled quotes and line breaks; delimiter sniffed from the header.</summary>
internal sealed class CsvReader(TextReader reader)
{
    private readonly StringBuilder _field = new();

    public char Delimiter { get; private set; } = ',';

    /// <summary>Physical row (header = 1) where the last returned record starts.</summary>
    public int RowNumber { get; private set; }

    private int _line = 1;

    public async Task<List<string>?> ReadHeaderAsync(CancellationToken ct)
    {
        var first = await reader.ReadLineAsync(ct);
        if (first is null)
        {
            return null;
        }
        first = first.TrimStart('\uFEFF');
        Delimiter = Sniff(first);
        RowNumber = 1;
        _line = 2;
        return Split(first);
    }

    private static char Sniff(string header)
    {
        int Count(char c)
        {
            var quoted = false;
            var n = 0;
            foreach (var ch in header)
            {
                if (ch == '"')
                {
                    quoted = !quoted;
                }
                else if (ch == c && !quoted)
                {
                    n++;
                }
            }
            return n;
        }
        return new[] { ',', ';', '\t', '|' }.OrderByDescending(Count).First();
    }

    private List<string> Split(string line)
    {
        var fields = new List<string>();
        _field.Clear();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    _field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    _field.Append(c);
                }
            }
            else if (c == '"' && _field.Length == 0)
            {
                quoted = true;
            }
            else if (c == Delimiter)
            {
                fields.Add(_field.ToString());
                _field.Clear();
            }
            else
            {
                _field.Append(c);
            }
        }
        fields.Add(_field.ToString());
        return fields;
    }

    /// <summary>Reads one record, joining physical lines while a quoted field is open.</summary>
    public async Task<List<string>?> ReadRowAsync(CancellationToken ct)
    {
        var line = await reader.ReadLineAsync(ct);
        if (line is null)
        {
            return null;
        }
        RowNumber = _line;
        _line++;
        while (OpenQuotes(line))
        {
            var next = await reader.ReadLineAsync(ct);
            if (next is null)
            {
                throw new ReconciliationFileException($"Fila {RowNumber}: hay comillas sin cerrar.");
            }
            _line++;
            line += "\n" + next;
        }
        return Split(line);
    }

    private static bool OpenQuotes(string line)
    {
        var quotes = 0;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quotes++;
            }
        }
        return quotes % 2 == 1;
    }
}

/// <summary>
/// Microsoft changed some text attributes to JSON (from June 15, 2026 <c>ReferenceId</c> is
/// <c>{"osId":…,"id":…,"v":2}</c>). A string property receives the raw JSON instead of failing the whole import.
/// </summary>
internal sealed class LenientStringConverter : System.Text.Json.Serialization.JsonConverter<string>
{
    public override bool HandleNull => false;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Null => null,
        JsonTokenType.StartObject or JsonTokenType.StartArray => JsonDocument.ParseValue(ref reader).RootElement.GetRawText(),
        _ => Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan),
    };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>Numbers in the JSON lines may be numbers or text (also with Excel's apostrophe or more than 28 decimals).</summary>
internal sealed class LenientDecimalConverter : System.Text.Json.Serialization.JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDecimal(out var value))
        {
            return value;
        }
        var text = reader.TokenType == JsonTokenType.String
            ? reader.GetString()
            : Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan);
        return ReconciliationFile.ParseDecimal(text ?? "") ?? throw new JsonException($"'{text}' is not a number.");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
