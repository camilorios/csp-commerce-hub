using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;

namespace CspCommerce.Api.Notifications;

/// <summary>
/// NOTIFY-EMAIL-01: the email of one license action for the customer's Global Administrators, in formal Spanish with the
/// portal's brand (<c>Branding</c>: name, primary color, culture and time zone, the same values as <c>PORTAL_BRAND_NAME</c>,
/// <c>PORTAL_BRAND_PRIMARY_COLOR</c>, <c>PORTAL_LOCALE</c> and <c>PORTAL_TIMEZONE</c>). HTML and plain text with the same
/// facts. Only what the customer needs: no internal IDs except the order number and its link, no prices, no secrets.
/// </summary>
public static class LicenseActionEmail
{
    /// <summary>Secondary color of the Tigo Business palette (cyan), used as the accent line.</summary>
    public const string AccentColor = "#44C8F5";

    public sealed record Fact(string Label, string Value);

    public sealed record Rendered(string Subject, string Title, string Intro, IReadOnlyList<Fact> Facts, string? OrderUrl, string Html, string PlainText);

    public static string ActionLabel(ChangeAction action) => action switch
    {
        ChangeAction.Purchase => "Compra nueva",
        ChangeAction.Increase => "Aumento de licencias",
        ChangeAction.Decrease => "Reducción de licencias",
        ChangeAction.Cancellation => "Cancelación de la suscripción",
        _ => action.ToString(),
    };

    public static string OriginLabel(ProvisioningTrigger trigger) => trigger switch
    {
        ProvisioningTrigger.SelfService => "Portal de autoservicio (ejecución directa)",
        ProvisioningTrigger.AutoOnApproval => "Aprovisionamiento automático tras la aprobación del proveedor",
        _ => "Aprobación del proveedor",
    };

    /// <summary>A customer is shown by name and account; partner staff and background work as the partner itself.</summary>
    public static string ActorLabel(LicenseActionNotification n, string brand) => n.ActorRole switch
    {
        ChangeActorRole.Customer when !string.IsNullOrWhiteSpace(n.ActorName) && !string.IsNullOrWhiteSpace(n.ActorUpn) && n.ActorName != n.ActorUpn =>
            $"{n.ActorName} ({n.ActorUpn})",
        ChangeActorRole.Customer => n.ActorName ?? n.ActorUpn ?? "Un usuario de su organización",
        ChangeActorRole.System => $"{brand} (proceso automático)",
        _ => $"{brand} (su proveedor)",
    };

    private static string Quantity(int? n) => n switch
    {
        null => "No disponible",
        1 => "1 licencia",
        _ => $"{n.Value.ToString(CultureInfo.InvariantCulture)} licencias",
    };

    public static Rendered Render(LicenseActionNotification n, string organizationName, NotificationOptions notifications, BrandingOptions branding)
    {
        var brand = string.IsNullOrWhiteSpace(branding.Name) ? notifications.BrandName : branding.Name;
        var culture = CultureInfo.GetCultureInfo(BrandingOptions.IsValidCulture(branding.Culture) ? branding.Culture : "es-GT");
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(branding.TimeZone ?? "", out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(n.OccurredAt, zone);
        var offset = local.Offset;
        var utc = offset == TimeSpan.Zero ? "UTC" : $"UTC{(offset < TimeSpan.Zero ? "−" : "+")}{offset.Duration():hh\\:mm}";
        var when = $"{local.ToString("dd/MM/yyyy HH:mm", culture)} ({utc}, {zone.Id})";
        var action = ActionLabel(n.Action);
        var product = string.IsNullOrWhiteSpace(n.ProductName) ? "Producto sin nombre" : n.ProductName;
        var order = n.OrderNumber ?? "Sin número";
        string? url = string.IsNullOrWhiteSpace(notifications.PortalBaseUrl) ? null : $"{notifications.PortalBaseUrl.TrimEnd('/')}/portal/orders/{n.OrderId}";

        var subject = $"[{brand}] {action}: {product} (orden {order})";
        var title = n.Action switch
        {
            ChangeAction.Purchase => "Se completó una compra de licencias",
            ChangeAction.Increase => "Se aumentó la cantidad de licencias",
            ChangeAction.Decrease => "Se redujo la cantidad de licencias",
            _ => "Se canceló una suscripción",
        };
        var intro = $"Le informamos que Microsoft aplicó el siguiente cambio en las licencias de {organizationName}. " +
                    "Recibe este aviso como Administrador global de la organización, para su trazabilidad; no requiere ninguna acción.";
        List<Fact> facts =
        [
            new("Acción", action),
            new("Producto o plan", product),
            new("Cantidad anterior", Quantity(n.QuantityBefore)),
            new("Cantidad nueva", n.Action == ChangeAction.Cancellation ? "0 licencias (suscripción cancelada)" : Quantity(n.QuantityAfter)),
            new("Realizada por", ActorLabel(n, brand)),
            new("Origen", OriginLabel(n.Trigger)),
            new("Fecha y hora", when),
            new("Número de orden", order),
        ];
        var footer = $"Este es un mensaje automático de {brand}; por favor no responda a este correo. " +
                     "Si no reconoce este cambio, comuníquese con su proveedor.";
        return new Rendered(subject, title, intro, facts, url, Html(brand, branding.PrimaryColor, title, intro, facts, url, footer),
            PlainText(brand, title, intro, facts, url, footer));
    }

    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    private static string Html(string brand, string? primary, string title, string intro, IReadOnlyList<Fact> facts, string? url, string footer)
    {
        // The document is UTF-8: escape only what HTML needs (<, >, &, quotes) and keep accents literal, so the HTML body reads
        // like the plain-text one ("Aprovisionamiento automático…", "UTC−05:00") instead of "&#xE1;" entities.
        var e = Encoder;
        var color = BrandingOptions.IsHexColor(primary) ? primary! : BrandingOptions.DefaultPrimaryColor;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"es\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">")
          .Append("<title>").Append(e.Encode(title)).Append("</title></head>")
          .Append("<body style=\"margin:0;padding:0;background:#F4F6FA;font-family:'Segoe UI',Arial,sans-serif;color:#1B1B1B\">")
          .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#F4F6FA;padding:24px 0\"><tr><td align=\"center\">")
          .Append("<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:600px;width:100%;background:#FFFFFF;border-radius:12px;overflow:hidden\">")
          .Append("<tr><td style=\"background:").Append(color).Append(";padding:20px 28px;border-bottom:4px solid ").Append(AccentColor).Append("\">")
          .Append("<span style=\"color:#FFFFFF;font-size:20px;font-weight:700;letter-spacing:-0.01em\">").Append(e.Encode(brand)).Append("</span></td></tr>")
          .Append("<tr><td style=\"padding:28px\">")
          .Append("<h1 style=\"margin:0 0 12px;font-size:22px;line-height:1.3;color:").Append(color).Append("\">").Append(e.Encode(title)).Append("</h1>")
          .Append("<p style=\"margin:0 0 20px;font-size:15px;line-height:1.5\">").Append(e.Encode(intro)).Append("</p>")
          .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-collapse:collapse;font-size:14px\">");
        foreach (var f in facts)
        {
            sb.Append("<tr><th scope=\"row\" style=\"text-align:left;padding:8px 12px 8px 0;border-bottom:1px solid #E3E8F0;color:#4A5568;font-weight:600;width:40%\">")
              .Append(e.Encode(f.Label)).Append("</th><td style=\"padding:8px 0;border-bottom:1px solid #E3E8F0\">").Append(e.Encode(f.Value)).Append("</td></tr>");
        }
        sb.Append("</table>");
        if (url is not null)
        {
            sb.Append("<p style=\"margin:24px 0 0\"><a href=\"").Append(e.Encode(url)).Append("\" style=\"display:inline-block;background:").Append(color)
              .Append(";color:#FFFFFF;text-decoration:none;font-weight:600;padding:10px 20px;border-radius:8px\">Ver la orden en el portal</a></p>");
        }
        sb.Append("</td></tr><tr><td style=\"padding:16px 28px;background:#F8FAFC;color:#616161;font-size:12px;line-height:1.5\">")
          .Append(e.Encode(footer)).Append("</td></tr></table></td></tr></table></body></html>");
        return sb.ToString();
    }

    private static string PlainText(string brand, string title, string intro, IReadOnlyList<Fact> facts, string? url, string footer)
    {
        var sb = new StringBuilder();
        sb.Append(brand).Append('\n').Append(new string('=', brand.Length)).Append("\n\n")
          .Append(title).Append("\n\n").Append(intro).Append("\n\n");
        foreach (var f in facts)
        {
            sb.Append(f.Label).Append(": ").Append(f.Value).Append('\n');
        }
        if (url is not null)
        {
            sb.Append("\nVer la orden en el portal: ").Append(url).Append('\n');
        }
        sb.Append('\n').Append(footer).Append('\n');
        return sb.ToString();
    }
}
