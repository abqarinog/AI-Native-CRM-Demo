using Crm.Application;
using Crm.Domain;

namespace Crm.Api;

/// <summary>
/// DEMO ONLY identity: the X-User-Id header picks a seeded user.
/// Replace with real authentication (OIDC) before any use beyond a local demo.
/// </summary>
public static class CurrentUser
{
    public static async Task<User> RequireUserAsync(this HttpContext http, ICrmStore store) =>
        await store.FindUserAsync(http.Request.Headers["X-User-Id"].ToString())
        ?? throw new AccessDeniedException("Unknown user. Send the X-User-Id header.");
}
