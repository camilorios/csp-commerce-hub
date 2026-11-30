using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>A cell of <see cref="XlsxWriter"/>: text (inline string, never a formula), number or empty.</summary>
public readonly record struct XlsxCell(string? Text, double? Number, bool Bold = false)
{
    public static XlsxCell Of(string? text, bool bold = false) => new(text, null, bold);

    public static XlsxCell Of(double? number) => new(null, number);

    public static implicit operator XlsxCell(string? text) => Of(text);

    public static implicit operator XlsxCell(int number) => Of(number);

    public static implicit operator XlsxCell(double number) => Of(number);
}

/// <summary>One worksheet: rows of cells, column widths, an optional frozen header row and autofilter.</summary>
public sealed class XlsxSheet(string name)
{
    /// <summary>Excel's limit; the name also cannot carry <c>[]:*?/\</c>.</summary>
    public const int MaxNameLength = 31;

    public string Name { get; } = SafeName(name);
    public List<XlsxCell[]> Rows { get; } = [];
    public List<double> ColumnWidths { get; } = [];

    /// <summary>Freezes the first row (the header of a table that starts at row 1).</summary>
    public bool FreezeHeader { get; set; }

    /// <summary>Autofilter over the table that starts at row 1 (header and every row below).</summary>
    public bool AutoFilter { get; set; }

    public XlsxSheet Row(params XlsxCell[] cells)
    {
        Rows.Add(cells);
        return this;
    }

    public XlsxSheet Header(params string[] titles) => Row(titles.Select(t => XlsxCell.Of(t, bold: true)).ToArray());

    public XlsxSheet Blank() => Row();

    private static string SafeName(string name)
    {
        var clean = new string(name.Where(c => c is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray()).Trim();
        clean = clean.Length == 0 ? "Hoja" : clean;
        return clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean;
    }
}

/// <summary>
/// LICENSE-INSIGHT-01 (phase 2): a minimal Office Open XML (.xlsx) writer with no third-party dependency. It writes only
/// what the license report needs: inline strings (so a value that starts with <c>=</c>, <c>+</c>, <c>-</c> or <c>@</c> is
/// text and never a formula), numbers, a bold style, column widths, a frozen header row and an autofilter. Characters that
/// XML 1.0 does not allow are dropped.
/// </summary>
public static class XlsxWriter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static byte[] Write(IReadOnlyList<XlsxSheet> sheets)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sheets.Count);
        if (sheets.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sheets.Count)
        {
            throw new ArgumentException("Sheet names must be unique.", nameof(sheets));
        }
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry(zip, "[Content_Types].xml", w =>
            {
                w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
                Default(w, "rels", "application/vnd.openxmlformats-package.relationships+xml");
                Default(w, "xml", "application/xml");
                Override(w, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                Override(w, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
                for (var i = 1; i <= sheets.Count; i++)
                {
                    Override(w, $"/xl/worksheets/sheet{i}.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                }
                w.WriteEndElement();
            });
            Entry(zip, "_rels/.rels", w =>
            {
                w.WriteStartElement("Relationships", PackageRelNs);
                Relationship(w, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "xl/workbook.xml");
                w.WriteEndElement();
            });
            Entry(zip, "xl/workbook.xml", w =>
            {
                w.WriteStartElement("workbook", MainNs);
                w.WriteAttributeString("xmlns", "r", null, RelNs);
                w.WriteStartElement("sheets", MainNs);
                for (var i = 0; i < sheets.Count; i++)
                {
                    w.WriteStartElement("sheet", MainNs);
                    w.WriteAttributeString("name", Clean(sheets[i].Name));
                    w.WriteAttributeString("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteAttributeString("id", RelNs, $"rId{i + 1}");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                if (sheets.Select((s, i) => (s, i)).Where(x => x.s.AutoFilter && x.s.Rows.Count > 0).ToList() is { Count: > 0 } filtered)
                {
                    // Excel expects the hidden _FilterDatabase name for every autofilter.
                    w.WriteStartElement("definedNames", MainNs);
                    foreach (var (s, i) in filtered)
                    {
                        w.WriteStartElement("definedName", MainNs);
                        w.WriteAttributeString("name", "_xlnm._FilterDatabase");
                        w.WriteAttributeString("localSheetId", i.ToString(CultureInfo.InvariantCulture));
                        w.WriteAttributeString("hidden", "1");
                        w.WriteString($"'{Clean(s.Name).Replace("'", "''", StringComparison.Ordinal)}'!{FilterRange(s, absolute: true)}");
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            });
            Entry(zip, "xl/_rels/workbook.xml.rels", w =>
            {
                w.WriteStartElement("Relationships", PackageRelNs);
                for (var i = 1; i <= sheets.Count; i++)
                {
                    Relationship(w, $"rId{i}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet", $"worksheets/sheet{i}.xml");
                }
                Relationship(w, $"rId{sheets.Count + 1}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
                w.WriteEndElement();
            });
            Entry(zip, "xl/styles.xml", WriteStyles);
            for (var i = 0; i < sheets.Count; i++)
            {
                var sheet = sheets[i];
                Entry(zip, $"xl/worksheets/sheet{i + 1}.xml", w => WriteSheet(w, sheet));
            }
        }
        return buffer.ToArray();
    }

    /// <summary>"A", "B", … "Z", "AA"… for a 0-based column index.</summary>
    public static string ColumnName(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var name = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26)
        {
            name = (char)('A' + ((n - 1) % 26)) + name;
        }
        return name;
    }

    private static string FilterRange(XlsxSheet sheet, bool absolute = false)
    {
        var columns = Math.Max(1, sheet.Rows.Max(r => r.Length));
        var d = absolute ? "$" : "";
        return $"{d}A{d}1:{d}{ColumnName(columns - 1)}{d}{sheet.Rows.Count}";
    }

    private static void WriteStyles(XmlWriter w)
    {
        w.WriteStartElement("styleSheet", MainNs);
        w.WriteStartElement("fonts", MainNs);
        w.WriteAttributeString("count", "2");
        w.WriteStartElement("font", MainNs);
        w.WriteStartElement("sz", MainNs); w.WriteAttributeString("val", "11"); w.WriteEndElement();
        w.WriteStartElement("name", MainNs); w.WriteAttributeString("val", "Calibri"); w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("font", MainNs);
        w.WriteStartElement("b", MainNs); w.WriteEndElement();
        w.WriteStartElement("sz", MainNs); w.WriteAttributeString("val", "11"); w.WriteEndElement();
        w.WriteStartElement("name", MainNs); w.WriteAttributeString("val", "Calibri"); w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("fills", MainNs);
        w.WriteAttributeString("count", "2");
        foreach (var pattern in new[] { "none", "gray125" })
        {
            w.WriteStartElement("fill", MainNs);
            w.WriteStartElement("patternFill", MainNs); w.WriteAttributeString("patternType", pattern); w.WriteEndElement();
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteStartElement("borders", MainNs);
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("border", MainNs);
        foreach (var side in new[] { "left", "right", "top", "bottom", "diagonal" })
        {
            w.WriteStartElement(side, MainNs); w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("cellStyleXfs", MainNs);
        w.WriteAttributeString("count", "1");
        Xf(w, "0", null);
        w.WriteEndElement();
        w.WriteStartElement("cellXfs", MainNs);
        w.WriteAttributeString("count", "2");
        Xf(w, "0", "0");
        Xf(w, "1", "0");
        w.WriteEndElement();
        w.WriteStartElement("cellStyles", MainNs);
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("cellStyle", MainNs);
        w.WriteAttributeString("name", "Normal");
        w.WriteAttributeString("xfId", "0");
        w.WriteAttributeString("builtinId", "0");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void Xf(XmlWriter w, string fontId, string? xfId)
    {
        w.WriteStartElement("xf", MainNs);
        w.WriteAttributeString("numFmtId", "0");
        w.WriteAttributeString("fontId", fontId);
        w.WriteAttributeString("fillId", "0");
        w.WriteAttributeString("borderId", "0");
        if (xfId is not null)
        {
            w.WriteAttributeString("xfId", xfId);
            if (fontId != "0")
            {
                w.WriteAttributeString("applyFont", "1");
            }
        }
        w.WriteEndElement();
    }

    private static void WriteSheet(XmlWriter w, XlsxSheet sheet)
    {
        w.WriteStartElement("worksheet", MainNs);
        w.WriteAttributeString("xmlns", "r", null, RelNs);
        if (sheet.FreezeHeader && sheet.Rows.Count > 1)
        {
            w.WriteStartElement("sheetViews", MainNs);
            w.WriteStartElement("sheetView", MainNs);
            w.WriteAttributeString("workbookViewId", "0");
            w.WriteStartElement("pane", MainNs);
            w.WriteAttributeString("ySplit", "1");
            w.WriteAttributeString("topLeftCell", "A2");
            w.WriteAttributeString("activePane", "bottomLeft");
            w.WriteAttributeString("state", "frozen");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }
        if (sheet.ColumnWidths.Count > 0)
        {
            w.WriteStartElement("cols", MainNs);
            for (var c = 0; c < sheet.ColumnWidths.Count; c++)
            {
                w.WriteStartElement("col", MainNs);
                var index = (c + 1).ToString(CultureInfo.InvariantCulture);
                w.WriteAttributeString("min", index);
                w.WriteAttributeString("max", index);
                w.WriteAttributeString("width", sheet.ColumnWidths[c].ToString("0.##", CultureInfo.InvariantCulture));
                w.WriteAttributeString("customWidth", "1");
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteStartElement("sheetData", MainNs);
        for (var r = 0; r < sheet.Rows.Count; r++)
        {
            var rowNumber = (r + 1).ToString(CultureInfo.InvariantCulture);
            w.WriteStartElement("row", MainNs);
            w.WriteAttributeString("r", rowNumber);
            var cells = sheet.Rows[r];
            for (var c = 0; c < cells.Length; c++)
            {
                var cell = cells[c];
                if (cell.Text is null && cell.Number is null)
                {
                    continue;
                }
                w.WriteStartElement("c", MainNs);
                w.WriteAttributeString("r", ColumnName(c) + rowNumber);
                if (cell.Bold)
                {
                    w.WriteAttributeString("s", "1");
                }
                if (cell.Number is { } n && double.IsFinite(n))
                {
                    w.WriteElementString("v", MainNs, n.ToString("R", CultureInfo.InvariantCulture));
                }
                else
                {
                    w.WriteAttributeString("t", "inlineStr");
                    w.WriteStartElement("is", MainNs);
                    w.WriteStartElement("t", MainNs);
                    var text = Clean(cell.Text ?? "");
                    if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
                    {
                        w.WriteAttributeString("xml", "space", null, "preserve");
                    }
                    w.WriteString(text);
                    w.WriteEndElement();
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
        if (sheet.AutoFilter && sheet.Rows.Count > 0)
        {
            w.WriteStartElement("autoFilter", MainNs);
            w.WriteAttributeString("ref", FilterRange(sheet));
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    /// <summary>Drops characters XML 1.0 does not allow (control characters a directory field could carry); 32 767 max per cell.</summary>
    internal static string Clean(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(ch).Append(value[++i]);
            }
            else if (XmlConvert.IsXmlChar(ch))
            {
                builder.Append(ch);
            }
        }
        return builder.Length > 32767 ? builder.ToString(0, 32767) : builder.ToString();
    }

    private static void Entry(ZipArchive zip, string name, Action<XmlWriter> write)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
        writer.WriteStartDocument(standalone: true);
        write(writer);
        writer.WriteEndDocument();
    }

    private static void Default(XmlWriter w, string extension, string contentType)
    {
        w.WriteStartElement("Default", "http://schemas.openxmlformats.org/package/2006/content-types");
        w.WriteAttributeString("Extension", extension);
        w.WriteAttributeString("ContentType", contentType);
        w.WriteEndElement();
    }

    private static void Override(XmlWriter w, string part, string contentType)
    {
        w.WriteStartElement("Override", "http://schemas.openxmlformats.org/package/2006/content-types");
        w.WriteAttributeString("PartName", part);
        w.WriteAttributeString("ContentType", contentType);
        w.WriteEndElement();
    }

    private static void Relationship(XmlWriter w, string id, string type, string target)
    {
        w.WriteStartElement("Relationship", PackageRelNs);
        w.WriteAttributeString("Id", id);
        w.WriteAttributeString("Type", type);
        w.WriteAttributeString("Target", target);
        w.WriteEndElement();
    }
}
