namespace Pse.Shared;

/// <summary>What kind of installation this is, from ASPNETCORE_ENVIRONMENT.</summary>
public static class Installation
{
    private static readonly string[] MadeUpMoney = ["Sandbox", "Development", "Testing", "Rehearsal"];

    /// <summary>Everything that is not on the short list above is held to the rules of Production: also "Staging", also "Prod", also a name with a typo, and also none at all.</summary>
    public static bool IsProduction(string? environment) => !MadeUpMoney.Contains(environment, StringComparer.OrdinalIgnoreCase);
}
