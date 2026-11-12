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
    /// <summary>Organization label of an access request that does not match any organization yet.</summary>
    public const string NoOrganization = "Sin organización";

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

            AccessRequested e => AccessRequestedContent(e, organizationName, org, brand, Link("/portal/admin/organizations")),

            StatementIssued e => new(NotificationAudience.Customer, nameof(StatementIssued),
                $"[{brand}] Tu estado de cuenta {e.StatementNumber} está disponible",
                "Nuevo estado de cuenta",
                $"Emitimos el estado de cuenta {e.StatementNumber} de {organizationName}.",
                [org, new("Estado de cuenta", e.StatementNumber), new("Total", Usd(e.TotalUsd))],
                "Ver estados de cuenta", Link("/portal/statements")),

            SupportCaseOpened e => new(NotificationAudience.Partner, nameof(SupportCaseOpened),
                $"[{brand}] Nuevo caso de soporte {e.CaseNumber} de {organizationName}",
                "Nuevo caso de soporte (L1)",
                $"El chat de soporte no resolvió una solicitud de {organizationName} y abrió el caso {e.CaseNumber}: {e.Subject}",
                [org, new("Caso", e.CaseNumber), new("Producto", e.Product ?? "Sin clasificar"), new("Severidad", e.Severity), new("Solicitante", e.RequestedByName ?? "Sin nombre")],
                "Abrir caso", Link($"/portal/admin/support?case={e.CaseId}")),

            SupportCaseUpdated e => SupportCaseUpdatedContent(e, org, brand, Link("/portal")),

            _ => throw new ArgumentOutOfRangeException(nameof(evt), evt.GetType().Name, "No template for this event."),
        };
    }

    /// <summary>Says what changed and where to read it; the agent's message itself stays in the portal.</summary>
    private static NotificationContent SupportCaseUpdatedContent(SupportCaseUpdated e, NotificationFact org, string brand, string? link)
    {
        var (subject, title, summary) = e.Kind switch
        {
            SupportCaseUpdateKind.Resolved => (
                $"[{brand}] Marcamos como resuelto tu caso de soporte {e.CaseNumber}",
                "Caso de soporte resuelto",
                $"El equipo de soporte marcó como resuelto tu caso {e.CaseNumber}. Si el problema sigue, escribe en el chat de soporte del portal y lo retomamos."),
            SupportCaseUpdateKind.Escalated => (
                $"[{brand}] Tu caso de soporte {e.CaseNumber} pasó al equipo especializado",
                "Caso de soporte escalado",
                $"Pasamos tu caso {e.CaseNumber} a nuestro equipo especializado (nivel {e.Level.TrimStart('L')}). Te seguimos informando por el chat de soporte del portal."),
            _ => (
                $"[{brand}] Tienes una respuesta en tu caso de soporte {e.CaseNumber}",
                "Nueva respuesta de soporte",
                $"Un agente de soporte respondió en tu caso {e.CaseNumber}. Abre el chat de soporte del portal para leer la respuesta y continuar."),
        };
        return new(NotificationAudience.Customer, nameof(SupportCaseUpdated), subject, title, summary,
            [org, new("Caso", e.CaseNumber), new("Asunto", e.Subject)], "Abrir el portal", link);
    }

    private static NotificationContent AccessRequestedContent(AccessRequested e, string organizationName, NotificationFact org, string brand, string? link)
    {
        var company = string.IsNullOrWhiteSpace(e.RequestedCompanyName) ? null : e.RequestedCompanyName;
        var unassigned = e.OrganizationId is null;
        // Without organization the partner must find the customer: the company the user typed is the subject.
        var who = unassigned ? company ?? NoOrganization : organizationName;
        List<NotificationFact> facts = [org, new("Usuario", e.DisplayName ?? "Sin nombre"), new("Cuenta", e.UserPrincipalName ?? "Sin cuenta")];
        if (company is not null)
        {
            facts.Add(new("Empresa indicada", company));
        }
        if (!string.IsNullOrWhiteSpace(e.Message))
        {
            facts.Add(new("Mensaje", e.Message));
        }
        return new(NotificationAudience.Partner, nameof(AccessRequested),
            $"[{brand}] Solicitud de acceso de {who}",
            "Nueva solicitud de acceso",
            unassigned
                ? $"{e.DisplayName ?? "Un usuario"} pidió acceso al portal para {who}, que no coincide con ninguna organización. Asígnale una al aprobarla desde la consola, o recházala."
                : $"{e.DisplayName ?? "Un usuario"} pidió acceso al portal para {organizationName}. Apruébala o recházala desde la consola.",
            facts, "Revisar solicitudes", link);
    }
}
