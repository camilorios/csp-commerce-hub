using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>
/// LICENSE-INSIGHT-01 (phase 2): a user of a customer tenant (never the partner's own tenant) whose token carries the Entra
/// role Global Administrator in <c>wids</c> (<see cref="CustomerAccessRule.GlobalAdministratorRoleTemplateId"/>), the same
/// check as the automatic access of ACCESS-AUTO-01. The endpoint still checks the caller's membership (CustomerAdmin) in the
/// organization of the route, and the query filters and Row-Level Security keep every read inside that organization.
/// </summary>
public sealed class CustomerGlobalAdminRequirement : IAuthorizationRequirement;

public sealed class CustomerGlobalAdminHandler(IOptions<EntraIdOptions> entra) : AuthorizationHandler<CustomerGlobalAdminRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, CustomerGlobalAdminRequirement requirement)
    {
        var principal = context.User;
        if (principal.Identity?.IsAuthenticated == true
            && Guid.TryParse(principal.FindFirst(HttpCurrentUser.TenantIdClaim)?.Value, out var tid)
            && !string.Equals(tid.ToString(), entra.Value.TenantId, StringComparison.OrdinalIgnoreCase)
            && CustomerAccessRule.IsGlobalAdmin(principal))
        {
            context.Succeed(requirement);
        }
        return Task.CompletedTask;
    }
}
