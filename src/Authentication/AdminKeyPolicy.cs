using Microsoft.AspNetCore.Authorization;

namespace NexoSferaApi.Authentication;

/// <summary>
/// The bridge-admin API key: an <c>ApiKeys:Keys</c> entry with <c>IsAdmin: true</c>. Only such a key changes the bridge's
/// configuration through the API. Integration keys (WolfFire, the migrator) are never admins.
/// </summary>
public static class AdminKeyPolicy
{
    public const string Name = "AdminApiKey";

    /// <summary>The claim <see cref="ApiKeyAuthenticationHandler"/> adds for an admin key.</summary>
    public const string ClaimType = "NexoAdmin";

    public static void Add(AuthorizationOptions options) =>
        options.AddPolicy(Name, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, "true"));
}
