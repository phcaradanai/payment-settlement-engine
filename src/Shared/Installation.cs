namespace Pse.Shared;

/// <summary>What kind of installation this is, from ASPNETCORE_ENVIRONMENT.</summary>
public static class Installation
{
    private static readonly string[] MadeUpMoney = ["Sandbox", "Development", "Testing", "Rehearsal"];

    /// <summary>
    /// One shop, or a few, that take cash and transfers to their own bank. Real money, but none of it is ever in our hands, so there is no provider,
    /// no platform staff and no event bus. Held to rules of its own, see ProductionRules. ADR 0011.
    /// </summary>
    public static bool IsShop(string? environment) => string.Equals(environment, "Shop", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether every name this installation answers to means the computer it runs on.</summary>
    public static bool IsOnlyThisComputer(string? allowedHosts) => allowedHosts is { Length: > 0 } && allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(h => h is "localhost" or "127.0.0.1" or "[::1]");

    /// <summary>Everything that is not on the short list above is held to the rules of Production: also "Staging", also "Prod", also a name with a typo, and also none at all.</summary>
    public static bool IsProduction(string? environment) => !MadeUpMoney.Contains(environment, StringComparer.OrdinalIgnoreCase);
}
