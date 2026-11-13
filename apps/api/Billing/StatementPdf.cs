using System.Globalization;
using System.Reflection;
using CspCommerce.Api.Domain;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using Microsoft.Extensions.Options;
using PdfSharp.Fonts;

namespace CspCommerce.Api.Billing;

/// <summary>
/// White-label settings for documents the API renders (Diagnóstico UX-13). Same brand as the portal
/// (<c>PORTAL_BRAND_NAME</c>, <c>PORTAL_BRAND_PRIMARY_COLOR</c>, <c>PORTAL_LOCALE</c>, <c>PORTAL_TIMEZONE</c>).
/// </summary>
public sealed class BrandingOptions
{
    public const string Section = "Branding";
    public const string DefaultPrimaryColor = "#00377B";

    public string Name { get; set; } = "CSP Commerce Hub";

    /// <summary>Brand color as <c>#rrggbb</c>.</summary>
    public string PrimaryColor { get; set; } = DefaultPrimaryColor;

    /// <summary>Optional PNG or JPEG logo on disk (e.g. a mounted volume). Missing or unreadable = text-only header.</summary>
    public string? LogoPath { get; set; }

    /// <summary>Shown in the document footer when set.</summary>
    public string? SupportEmail { get; set; }

    /// <summary>Culture for amounts and dates.</summary>
    public string Culture { get; set; } = "es-GT";

    /// <summary>IANA time zone for the charge dates (Microsoft dates are stored in UTC).</summary>
    public string TimeZone { get; set; } = "America/Guatemala";

    internal static bool IsHexColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    internal static bool IsValidCulture(string? value)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(value) && CultureInfo.GetCultureInfo(value, predefinedOnly: true) is not null;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    internal static bool IsValidTimeZone(string? value) => TimeZoneInfo.TryFindSystemTimeZoneById(value ?? "", out _);
}

/// <summary>One row of the customer-facing invoice: revenue only, never cost, margin or pricing basis.</summary>
public sealed record StatementPdfRow(string Description, string? SubscriptionId, decimal Quantity, decimal Amount,
    DateTimeOffset? PeriodStart, DateTimeOffset? PeriodEnd);

public sealed record StatementPdfSection(StatementLineCategory Category, string Title, string Hint, decimal Subtotal, IReadOnlyList<StatementPdfRow> Rows);

/// <summary>
/// What the PDF shows. It is built from the statement with only customer-visible fields, so cost and margin cannot
/// reach the document by construction. Tax-document data (authorization numbers) is left out on purpose: this is a
/// statement of account, not an invoice (Diagnóstico v2 V2-02).
/// </summary>
public sealed record StatementPdfModel(
    string Number, StatementStatus Status, string CustomerName, DateTimeOffset? PeriodStart, DateTimeOffset? PeriodEnd,
    decimal Licenses, decimal AzureConsumption, decimal Adjustments, decimal Total,
    IReadOnlyList<StatementPdfSection> Sections, decimal ManagedServices = 0)
{
    private static readonly (StatementLineCategory Category, string Title, string Hint)[] SectionInfo =
    [
        (StatementLineCategory.License, "Licencias", "Microsoft 365 y otras suscripciones por licencia, incluidos prorrateos de altas, bajas y cambios."),
        (StatementLineCategory.AzureConsumption, "Consumo de Azure", "Uso del mes por suscripción de Azure (incluye reservas y planes de ahorro)."),
        (StatementLineCategory.ManagedService, "Servicios administrados",
            "Tu plan de servicios administrados: un porcentaje de lo facturado en este estado de cuenta por Microsoft 365 o por Azure."),
        (StatementLineCategory.Adjustment, "Otros cargos y ajustes", "Servicios y ajustes de tu proveedor."),
    ];

    public static StatementPdfModel From(CustomerStatement statement, string customerName)
    {
        var lines = statement.Lines.Where(l => !l.IsDeleted).ToList();
        var charges = lines.Where(l => l.Kind == StatementLineKind.Charge).ToList();
        decimal Sum(StatementLineCategory c) => lines.Where(l => l.Category == c).Sum(l => l.RevenueUsd);
        var sections = SectionInfo
            .Select(s => (s, rows: Rows(lines, s.Category)))
            .Where(x => x.rows.Count > 0)
            .Select(x => new StatementPdfSection(x.s.Category, x.s.Title, x.s.Hint, x.rows.Sum(r => r.Amount), x.rows))
            .ToList();
        return new(statement.Number, statement.Status, customerName, charges.Min(l => l.ChargeStartDate), charges.Max(l => l.ChargeEndDate),
            Sum(StatementLineCategory.License), Sum(StatementLineCategory.AzureConsumption), Sum(StatementLineCategory.Adjustment),
            statement.RevenueUsd, sections, Sum(StatementLineCategory.ManagedService));
    }

    /// <summary>
    /// Same grouping as the portal (<c>lib/invoice.ts</c> <c>sectionRows</c>): licenses merged by product, Azure by
    /// product and subscription, adjustments one per line; empty rows dropped; largest amount first.
    /// </summary>
    internal static List<StatementPdfRow> Rows(IEnumerable<StatementLine> lines, StatementLineCategory category)
    {
        var rows = new Dictionary<string, StatementPdfRow>();
        var order = new List<string>();
        foreach (var l in lines.Where(x => x.Category == category))
        {
            var product = l.Description.Split(" · ")[0];
            var key = category switch
            {
                StatementLineCategory.Adjustment or StatementLineCategory.ManagedService => l.Id.ToString(),
                StatementLineCategory.AzureConsumption => $"{product}|{l.SubscriptionId}",
                _ => product,
            };
            if (!rows.TryGetValue(key, out var row))
            {
                row = new StatementPdfRow(category is StatementLineCategory.Adjustment or StatementLineCategory.ManagedService ? l.Description : product,
                    category == StatementLineCategory.AzureConsumption ? l.SubscriptionId : null, 0, 0, l.ChargeStartDate, l.ChargeEndDate);
                order.Add(key);
            }
            rows[key] = row with
            {
                Quantity = row.Quantity + l.Quantity,
                Amount = Math.Round(row.Amount + l.RevenueUsd, 2, MidpointRounding.AwayFromZero),
                PeriodStart = Min(row.PeriodStart, l.ChargeStartDate),
                PeriodEnd = Max(row.PeriodEnd, l.ChargeEndDate),
            };
        }
        return order.Select(k => rows[k]).Where(r => r.Amount != 0 || r.Quantity != 0).OrderByDescending(r => r.Amount).ToList();
    }

    private static DateTimeOffset? Min(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a < b ? a : b;

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;
}

/// <summary>
/// Renders the monthly statement as PDF with PDFsharp/MigraDoc 6.2 (MIT). QuestPDF was discarded: its Community
/// license excludes companies above USD 1M in annual revenue. Fonts are embedded (Liberation Sans, SIL OFL 1.1) so the
/// output is identical on any host, including the Linux container without system fonts.
/// </summary>
public sealed class StatementPdfRenderer
{
    private const string FontFamily = EmbeddedFontResolver.FamilyName;
    private readonly BrandingOptions _brand;
    private readonly CultureInfo _culture;
    private readonly TimeZoneInfo _timeZone;
    private readonly string? _logo;
    private readonly Color _primary;
    private readonly Color _onPrimary;

    public StatementPdfRenderer(IOptions<BrandingOptions> options, ILogger<StatementPdfRenderer> logger)
    {
        EmbeddedFontResolver.EnsureRegistered();
        _brand = options.Value;
        _culture = CultureInfo.GetCultureInfo(_brand.Culture);
        _timeZone = TimeZoneInfo.FindSystemTimeZoneById(_brand.TimeZone);
        (_primary, _onPrimary) = Colors(_brand.PrimaryColor);
        _logo = LoadLogo(_brand.LogoPath, logger);
    }

    public string BrandName => _brand.Name;

    public byte[] Render(StatementPdfModel model)
    {
        var document = Build(model);
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Info.Title = $"{DocumentTitle} {model.Number}";
        renderer.PdfDocument.Info.Author = _brand.Name;
        renderer.PdfDocument.Info.Creator = _brand.Name;
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>
    /// Always "Estado de cuenta", whatever the status (Diagnóstico v2 V2-02): this PDF is the partner's own statement,
    /// never the legal tax document, so it must not present itself as an invoice even once the statement is issued.
    /// </summary>
    internal const string DocumentTitle = "Estado de cuenta";

    /// <summary>Legend printed on every statement, whatever its status (V2-02).</summary>
    internal const string NotAnInvoiceLegend = "Este documento no es una factura fiscal.";

    /// <summary>"Septiembre 2026" from the billing period (UTC, like the portal), or the number when there are no charges.</summary>
    internal string Month(StatementPdfModel model)
    {
        if (model.PeriodStart is not { } start)
        {
            return model.Number;
        }
        var text = start.UtcDateTime.ToString("MMMM yyyy", _culture);
        return char.ToUpper(text[0], _culture) + text[1..];
    }

    private string Usd(decimal value) =>
        // "-US$7.60" like the portal's Intl format; the currency is always USD (BE-06).
        (value < 0 ? "-" : "") + "US$" + Math.Abs(value).ToString("N2", _culture);

    private string Date(DateTimeOffset? value) =>
        value is { } d ? TimeZoneInfo.ConvertTime(d, _timeZone).ToString("d MMM yyyy", _culture) : "—";

    private string Quantity(decimal value) => value.ToString(value == Math.Truncate(value) ? "N0" : "N2", _culture);

    private Document Build(StatementPdfModel model)
    {
        var doc = new Document();
        doc.Info.Title = $"{DocumentTitle} {model.Number}";
        doc.Info.Author = _brand.Name;

        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontFamily;
        normal.Font.Size = 9;
        normal.Font.Color = new Color(0x22, 0x22, 0x22);
        var muted = doc.Styles.AddStyle("Muted", StyleNames.Normal);
        muted.Font.Size = 8;
        muted.Font.Color = new Color(0x5f, 0x63, 0x68);

        var section = doc.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.Letter;
        PageSetup.GetPageSize(PageFormat.Letter, out var width, out var height);
        setup.PageWidth = width;
        setup.PageHeight = height;
        setup.LeftMargin = setup.RightMargin = Unit.FromCentimeter(1.8);
        setup.TopMargin = Unit.FromCentimeter(1.6);
        setup.BottomMargin = Unit.FromCentimeter(2);
        var contentWidth = width - setup.LeftMargin - setup.RightMargin;

        Header(section, model, contentWidth);
        Totals(section, model, contentWidth);
        foreach (var s in model.Sections)
        {
            Lines(section, s, contentWidth);
        }
        Footer(section, model);
        return doc;
    }

    private void Header(Section section, StatementPdfModel model, Unit width)
    {
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn(width * 0.6);
        table.AddColumn(width * 0.4);
        var row = table.AddRow();

        var left = row.Cells[0];
        if (_logo is not null)
        {
            var image = left.AddParagraph().AddImage(_logo);
            image.Height = Unit.FromCentimeter(1.2);
            image.LockAspectRatio = true;
        }
        var brand = left.AddParagraph(_brand.Name);
        brand.Format.Font.Size = 14;
        brand.Format.Font.Bold = true;
        brand.Format.Font.Color = _primary;
        brand.Format.SpaceAfter = Unit.FromPoint(10);
        var eyebrow = left.AddParagraph("ESTADO DE CUENTA MENSUAL");
        eyebrow.Style = "Muted";
        eyebrow.Format.Font.Bold = true;
        var month = left.AddParagraph(Month(model));
        month.Format.Font.Size = 18;
        month.Format.Font.Bold = true;
        left.AddParagraph($"{model.CustomerName} · Periodo {Date(model.PeriodStart)} – {Date(model.PeriodEnd)}").Style = "Muted";

        var right = row.Cells[1];
        right.Format.Alignment = ParagraphAlignment.Right;
        var badge = right.AddParagraph(DocumentTitle);
        badge.Format.Font.Bold = true;
        badge.Format.Font.Size = 11;
        badge.Format.Font.Color = _primary;
        right.AddParagraph($"N.º {model.Number}").Style = "Muted";
        if (model.Status is StatementStatus.Draft or StatementStatus.Voided)
        {
            // Partner staff can preview drafts (same rule as the detail endpoint); the document says so.
            var warning = right.AddParagraph(model.Status == StatementStatus.Draft ? "BORRADOR · no enviar al cliente" : "ANULADO");
            warning.Format.Font.Bold = true;
            warning.Format.Font.Color = new Color(0xb4, 0x23, 0x18);
        }
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(8);
    }

    private void Totals(Section section, StatementPdfModel model, Unit width)
    {
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn(width * 0.7);
        table.AddColumn(width * 0.3);
        void Add(string label, decimal amount, bool grand = false)
        {
            var row = table.AddRow();
            row.TopPadding = row.BottomPadding = Unit.FromPoint(grand ? 6 : 3);
            row.Cells[0].AddParagraph(label);
            var value = row.Cells[1].AddParagraph(Usd(amount));
            value.Format.Alignment = ParagraphAlignment.Right;
            value.Format.Font.Bold = true;
            if (grand)
            {
                row.Shading.Color = _primary;
                row.Format.Font.Color = _onPrimary;
                row.Format.Font.Bold = true;
                row.Format.Font.Size = 11;
                row.Cells[0].Format.LeftIndent = Unit.FromPoint(4);
                value.Format.RightIndent = Unit.FromPoint(4);
            }
            else
            {
                row.Borders.Bottom.Visible = true;
                row.Borders.Bottom.Color = new Color(0xe0, 0xe0, 0xe0);
            }
        }
        Add("Licencias", model.Licenses);
        Add("Consumo de Azure", model.AzureConsumption);
        if (model.ManagedServices != 0)
        {
            Add("Servicios administrados", model.ManagedServices);
        }
        if (model.Adjustments != 0)
        {
            Add("Otros cargos y ajustes", model.Adjustments);
        }
        Add("Total del mes", model.Total, grand: true);
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(6);
    }

    private void Lines(Section section, StatementPdfSection s, Unit width)
    {
        var head = section.AddTable();
        head.Borders.Visible = false;
        head.AddColumn(width * 0.7);
        head.AddColumn(width * 0.3);
        var headRow = head.AddRow();
        var title = headRow.Cells[0].AddParagraph(s.Title);
        title.Format.Font.Size = 12;
        title.Format.Font.Bold = true;
        var subtotal = headRow.Cells[1].AddParagraph(Usd(s.Subtotal));
        subtotal.Format.Alignment = ParagraphAlignment.Right;
        subtotal.Format.Font.Bold = true;
        subtotal.Format.Font.Size = 12;
        var hint = section.AddParagraph(s.Hint);
        hint.Style = "Muted";
        hint.Format.SpaceAfter = Unit.FromPoint(4);
        hint.Format.KeepWithNext = true;

        var license = s.Category == StatementLineCategory.License;
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn(width * (license ? 0.46 : 0.58));
        table.AddColumn(width * 0.26);
        if (license)
        {
            table.AddColumn(width * 0.12);
        }
        table.AddColumn(width * (license ? 0.16 : 0.16));

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Format.Font.Bold = true;
        header.Shading.Color = new Color(0xf3, 0xf4, 0xf6);
        header.TopPadding = header.BottomPadding = Unit.FromPoint(3);
        var c = 0;
        header.Cells[c++].AddParagraph(s.Category == StatementLineCategory.AzureConsumption ? "Suscripción" : "Concepto");
        header.Cells[c++].AddParagraph("Periodo");
        if (license)
        {
            header.Cells[c++].AddParagraph("Cantidad").Format.Alignment = ParagraphAlignment.Right;
        }
        header.Cells[c].AddParagraph("Importe").Format.Alignment = ParagraphAlignment.Right;

        foreach (var r in s.Rows)
        {
            var row = table.AddRow();
            row.TopPadding = row.BottomPadding = Unit.FromPoint(3);
            row.Borders.Bottom.Visible = true;
            row.Borders.Bottom.Color = new Color(0xe5, 0xe7, 0xeb);
            c = 0;
            var cell = row.Cells[c++];
            cell.AddParagraph(r.Description);
            if (r.SubscriptionId is { Length: > 0 } subscription)
            {
                cell.AddParagraph(subscription).Style = "Muted";
            }
            row.Cells[c++].AddParagraph($"{Date(r.PeriodStart)} – {Date(r.PeriodEnd)}");
            if (license)
            {
                row.Cells[c++].AddParagraph($"{Quantity(r.Quantity)} licencias").Format.Alignment = ParagraphAlignment.Right;
            }
            row.Cells[c].AddParagraph(Usd(r.Amount)).Format.Alignment = ParagraphAlignment.Right;
        }
        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(10);
    }

    private void Footer(Section section, StatementPdfModel model)
    {
        // No reference to tax documents or their authorization numbers (V2-02): only the legend that it is not one.
        var note = section.AddParagraph("Importes en USD. " + NotAnInvoiceLegend);
        note.Style = "Muted";

        var footer = section.Footers.Primary.AddParagraph();
        footer.Style = "Muted";
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.AddText(_brand.Name + (string.IsNullOrWhiteSpace(_brand.SupportEmail) ? "" : $" · {_brand.SupportEmail}") + " · Página ");
        footer.AddPageField();
        footer.AddText(" de ");
        footer.AddNumPagesField();
    }

    internal static (Color Primary, Color OnPrimary) Colors(string hex)
    {
        if (!BrandingOptions.IsHexColor(hex))
        {
            hex = BrandingOptions.DefaultPrimaryColor;
        }
        byte Channel(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var (r, g, b) = (Channel(1), Channel(3), Channel(5));
        // Same rule as the portal (lib/config.ts readableTextOn): white or near-black, whichever contrasts more.
        static double Linear(byte v) => v / 255d is var c && c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        var luminance = 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        var dark = 0.2126 * Linear(0x11) + 0.7152 * Linear(0x11) + 0.0722 * Linear(0x11);
        var onWhite = 1.05 / (luminance + 0.05);
        var onDark = (luminance + 0.05) / (dark + 0.05);
        return (new Color(r, g, b), onWhite >= onDark ? new Color(0xff, 0xff, 0xff) : new Color(0x11, 0x11, 0x11));
    }

    private static string? LoadLogo(string? path, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        try
        {
            var bytes = File.ReadAllBytes(path);
            var isPng = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
            var isJpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
            if (!isPng && !isJpeg)
            {
                logger.LogWarning("Branding:LogoPath {Path} is not a PNG or JPEG; the PDF header shows the brand name only", path);
                return null;
            }
            // MigraDoc accepts in-memory images as "base64:"; no file handle is kept.
            return "base64:" + Convert.ToBase64String(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Branding:LogoPath {Path} could not be read; the PDF header shows the brand name only", path);
            return null;
        }
    }
}

/// <summary>Serves the embedded Liberation Sans faces to PDFsharp; every family resolves to it (no system fonts needed).</summary>
internal sealed class EmbeddedFontResolver : IFontResolver
{
    public const string FamilyName = "Liberation Sans";
    private const string Regular = "LiberationSans-Regular";
    private const string Bold = "LiberationSans-Bold";
    private static readonly Lock Gate = new();

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            // Settable once per process; tests create many hosts.
            if (GlobalFontSettings.FontResolver is not EmbeddedFontResolver)
            {
                GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
            }
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        // Italic is simulated by PDFsharp; only regular and bold are embedded.
        new(isBold ? Bold : Regular, false, isItalic);

    public byte[]? GetFont(string faceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"CspCommerce.Api.Billing.Fonts.{faceName}.ttf");
        if (stream is null)
        {
            return null;
        }
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
