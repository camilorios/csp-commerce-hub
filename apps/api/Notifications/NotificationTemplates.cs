using System.Globalization;

namespace CspCommerce.Api.Notifications;

public sealed record NotificationFact(string Label, string Value);

/// <summary>Channel-neutral content of one notification, in Spanish; each sender renders it (HTML email, Adaptive Card, log).</summary>
public sealed record NotificationContent(
    NotificationAudience Audience, string EventType, string Subject, string Title, string Summary,
    IReadOnlyList<NotificationFact> Facts, string? ActionLabel, string? ActionUrl);

/// <summary>Spanish templates for every notification event.</summary>
public static class NotificationTemplates
{
    public static NotificationContent Render(INotificationEvent evt, string organizationName, NotificationOptions options)
    {
        var culture = CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(options.Culture) ? "es-GT" : options.Culture);
        string Usd(decimal amount) => "US$ " + amount.ToString("N2", culture);
        string? Link(string path) => string.IsNullOrWhiteSpace(options.PortalBaseUrl) ? null : options.PortalBaseUrl.TrimEnd('/') + path;
        var brand = options.BrandName;
        var org = new NotificationFact("Organización", organizationName);

        return evt switch
        {
            OrderNeedsCustomerApproval e => new(NotificationAudience.Customer, nameof(OrderNeedsCustomerApproval),
                $"[{brand}] El pedido {e.OrderNumber} espera tu aprobación",
                "Pedido pendiente de aprobación",
                $"Un usuario de {organizationName} envió el pedido {e.OrderNumber}. Como administrador, revísalo y apruébalo o recházalo para que continúe.",
                [org, new("Pedido", e.OrderNumber), new("Total por periodo", Usd(e.TotalUsd))],
                "Revisar pedido", Link($"/portal/orders/{e.OrderId}")),

            OrderSubmitted e => new(NotificationAudience.Partner, nameof(OrderSubmitted),
                $"[{brand}] Nuevo pedido {e.OrderNumber} de {organizationName} para revisar",
                "Nuevo pedido para revisar",
                $"{organizationName} envió el pedido {e.OrderNumber}, aprobado por su empresa. Revísalo en la cola de aprobaciones.",
                [org, new("Pedido", e.OrderNumber), new("Total por periodo", Usd(e.TotalUsd))],
                "Abrir aprobaciones", Link("/portal/admin/approvals")),

            OrderApproved e => new(NotificationAudience.Customer, nameof(OrderApproved),
                $"[{brand}] Tu pedido {e.OrderNumber} fue aprobado",
                "Pedido aprobado",
                $"Tu proveedor aprobó el pedido {e.OrderNumber}. Te avisaremos cuando las licencias queden aprovisionadas.",
                [org, new("Pedido", e.OrderNumber)],
                "Ver pedido", Link($"/portal/orders/{e.OrderId}")),

            OrderRejected e => new(NotificationAudience.Customer, nameof(OrderRejected),
                $"[{brand}] El pedido {e.OrderNumber} fue rechazado",
                "Pedido rechazado",
                $"{(e.ByPartner ? "Tu proveedor" : "Un administrador de tu empresa")} rechazó el pedido {e.OrderNumber}.",
                [org, new("Pedido", e.OrderNumber), new("Motivo", string.IsNullOrWhiteSpace(e.Reason) ? "Sin motivo" : e.Reason)],
                "Ver pedido", Link($"/portal/orders/{e.OrderId}")),

            OrderProvisioningFinished { Succeeded: true } e => new(NotificationAudience.Customer, nameof(OrderProvisioningFinished),
                $"[{brand}] Las licencias del pedido {e.OrderNumber} están listas",
                "Pedido aprovisionado",
                $"Las suscripciones del pedido {e.OrderNumber} quedaron activas en Microsoft.",
                [org, new("Pedido", e.OrderNumber)],
                "Ver suscripciones", Link("/portal/subscriptions")),

            OrderProvisioningFinished e => new(NotificationAudience.Partner, nameof(OrderProvisioningFinished),
                $"[{brand}] Falló el aprovisionamiento del pedido {e.OrderNumber}",
                "Aprovisionamiento con errores",
                $"Una o más líneas del pedido {e.OrderNumber} de {organizationName} no se aplicaron en Partner Center. Revisa las operaciones y reintenta.",
                [org, new("Pedido", e.OrderNumber)],
                "Abrir aprobaciones", Link("/portal/admin/approvals")),

            AccessRequested e => new(NotificationAudience.Partner, nameof(AccessRequested),
                $"[{brand}] Solicitud de acceso de {organizationName}",
                "Nueva solicitud de acceso",
                $"{e.DisplayName ?? "Un usuario"} pidió acceso al portal para {organizationName}. Apruébala o recházala desde la consola.",
                [org, new("Usuario", e.DisplayName ?? "Sin nombre"), new("Cuenta", e.UserPrincipalName ?? "Sin cuenta")],
                "Revisar solicitudes", Link("/portal/admin/organizations")),

            StatementIssued e => new(NotificationAudience.Customer, nameof(StatementIssued),
                $"[{brand}] Tu estado de cuenta {e.StatementNumber} está disponible",
                "Nuevo estado de cuenta",
                $"Emitimos el estado de cuenta {e.StatementNumber} de {organizationName}.",
                [org, new("Estado de cuenta", e.StatementNumber), new("Total", Usd(e.TotalUsd))],
                "Ver estados de cuenta", Link("/portal/statements")),

            _ => throw new ArgumentOutOfRangeException(nameof(evt), evt.GetType().Name, "No template for this event."),
        };
    }
}
