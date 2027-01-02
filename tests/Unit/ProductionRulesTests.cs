using Microsoft.Extensions.Configuration;
using Pse.Composition;
using Part = Pse.Composition.ProductionRules.Part;

namespace Pse.Tests.Unit;

public class ProductionRulesTests
{
    private static Dictionary<string, string?> Good() => new()
    {
        ["Database:ConnectionString"] = "Host=db.pse.test;Username=pse_app;Password=x;SSL Mode=VerifyFull", ["Tools:OwnerConnection"] = "Host=db.pse.test;Username=pse_owner;Password=x;SSL Mode=VerifyFull",
        ["Provider:BaseUrl"] = "https://provider.test", ["Provider:Sandbox"] = "false", ["Provider:ApiKey"] = "k3y-aaaa-bbbb-cccc-dddd-01", ["Provider:WebhookSecrets:0"] = "s3cret-aaaa-bbbb-cccc-dddd-02",
        ["Notifications:MasterSecret"] = "m4ster-aaaa-bbbb-cccc-dddd-eeee-03", ["Http:TrustedProxies:0"] = "10.0.4.0/24", ["AllowedHosts"] = "pay.test",
        ["Sso:Authority"] = "https://login.test/realms/pse", ["Sso:ClientId"] = "pse-console", ["Sso:ClientSecret"] = "cl1ent-aaaa-bbbb-cccc-dddd-04", ["Sso:RequiredAmr:0"] = "mfa", ["Access:StaffKeys"] = "false",
        ["Worker:Brokers"] = "kafka.test:9093", ["Worker:Kafka:security.protocol"] = "SASL_SSL", ["Worker:TopicReplicas"] = "3",
    };
    private static IConfiguration Config(Dictionary<string, string?> settings) => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    private static string[] Problems(Dictionary<string, string?> settings, Part part) => [.. ProductionRules.Problems(Config(settings), part)];

    [Fact]
    public void A_sound_installation_has_no_problems()
    {
        foreach (var part in Enum.GetValues<Part>()) Assert.Empty(Problems(Good(), part));
    }

    [Theory]
    [InlineData(Part.Api, "Database:ConnectionString", "Host=db;Username=u;Password=x")]
    [InlineData(Part.Worker, "Database:ConnectionString", "Host=db;Username=u;Password=x;SSL Mode=Require")]
    [InlineData(Part.Tools, "Tools:OwnerConnection", "Host=db;Username=u;Password=x;SSL Mode=Prefer")]
    [InlineData(Part.Api, "Sandbox:Enabled", "true")]
    [InlineData(Part.Tools, "Sandbox:Personas:0:Name", "Olivia")]
    [InlineData(Part.Api, "Provider:BaseUrl", "http://provider.test")]
    [InlineData(Part.Worker, "Provider:Sandbox", null)]
    [InlineData(Part.Worker, "Provider:ApiKey", "short")]
    [InlineData(Part.Api, "Provider:WebhookSecrets:0", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(Part.Api, "Notifications:MasterSecret", "generate-a-random-value-of-32-characters")]
    [InlineData(Part.Api, "Notifications:MasterSecret", "s3cret-aaaa-bbbb-cccc-dddd-02")]
    [InlineData(Part.Api, "Http:TrustedProxies:0", null)]
    [InlineData(Part.Api, "Http:TrustedProxies:0", "0.0.0.0/0")]
    [InlineData(Part.Api, "Http:TrustedProxies:0", "proxy.test")]
    [InlineData(Part.Api, "AllowedHosts", "*")]
    [InlineData(Part.Api, "AllowedHosts", null)]
    [InlineData(Part.Api, "Sso:Authority", null)]
    [InlineData(Part.Api, "Sso:Authority", "http://login.test")]
    [InlineData(Part.Api, "Sso:ClientId", null)]
    [InlineData(Part.Api, "Sso:ClientSecret", "")]
    [InlineData(Part.Api, "Sso:RequiredAmr:0", null)]
    [InlineData(Part.Api, "Access:StaffKeys", null)]
    [InlineData(Part.Worker, "Worker:Kafka:security.protocol", null)]
    [InlineData(Part.Worker, "Worker:Kafka:security.protocol", "sasl_plaintext")]
    [InlineData(Part.Worker, "Worker:TopicReplicas", "1")]
    public void Each_unfit_setting_is_named_and_its_value_is_not(Part part, string setting, string? value)
    {
        var settings = Good();
        if (value is null) settings.Remove(setting); else settings[setting] = value;
        var problem = Assert.Single(Problems(settings, part));
        Assert.Contains(string.Join(':', setting.Split(':').Take(2)).Replace("Sandbox:Enabled", "Sandbox", StringComparison.Ordinal).Replace("Sandbox:Personas", "Sandbox", StringComparison.Ordinal), problem, StringComparison.Ordinal);
        if (value is { Length: > 5 }) Assert.DoesNotContain(value, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_production_is_held_to_it_and_everything_is_reported_at_once()
    {
        ProductionRules.Require(Config([]), "Sandbox", Part.Api);
        // Olivia's API key from before the company accounts and olivia's company account are one person for the four-eyes rules.
        Assert.True(new Shared.Actor("olivia", "approver").Is("Olivia"));
        // A name nobody thought of must not switch the rules off.
        foreach (var name in new[] { "Prod", "Staging", "sandbox2", "" }) Assert.Throws<InvalidOperationException>(() => ProductionRules.Require(Config([]), name, Part.Api));
        var e = Assert.Throws<InvalidOperationException>(() => ProductionRules.Require(Config(new() { ["Database:ConnectionString"] = "Host=db" }), "production", Part.Api));
        Assert.True(e.Message.Split('\n').Length > 10);
    }

    // ---- A shop on its own computer ----
    private static Dictionary<string, string?> GoodShop() => new()
    {
        ["Database:ConnectionString"] = "Host=db;Username=pse_app;Password=x", ["Tools:OwnerConnection"] = "Host=db;Username=pse_owner;Password=x", ["Provider:Enabled"] = "false", ["Provider:Sandbox"] = "false",
        ["Notifications:MasterSecret"] = "m4ster-aaaa-bbbb-cccc-dddd-eeee-03", ["Access:StaffKeys"] = "false", ["AllowedHosts"] = "localhost;127.0.0.1", ["Shop:Setup"] = "true", ["Shop:Accounts"] = "true",
    };

    [Fact]
    public void A_shop_needs_no_company_accounts_and_no_https_while_only_its_own_computer_can_reach_it()
    {
        foreach (var part in Enum.GetValues<Part>()) ProductionRules.Require(Config(GoodShop()), "Shop", part);
        // Everything it leaves out is still missing from a real installation.
        Assert.Throws<InvalidOperationException>(() => ProductionRules.Require(Config(GoodShop()), "Production", Part.Api));
    }

    [Theory]
    [InlineData(Part.Api, "Provider:Enabled", null)]
    [InlineData(Part.Api, "Sandbox:Enabled", "true")]
    [InlineData(Part.Api, "Access:StaffKeys", null)]
    [InlineData(Part.Worker, "Notifications:MasterSecret", "short")]
    [InlineData(Part.Api, "AllowedHosts", null)]
    [InlineData(Part.Api, "AllowedHosts", "*")]
    [InlineData(Part.Tools, "Tools:OwnerConnection", "Host=db.elsewhere.test;Username=u;Password=x")]
    public void Each_setting_that_is_unfit_for_a_shop_is_named(Part part, string setting, string? value)
    {
        var settings = GoodShop();
        if (value is null) settings.Remove(setting); else settings[setting] = value;
        Assert.StartsWith(setting.Split(':')[0], Assert.Single(ProductionRules.ShopProblems(Config(settings), part)), StringComparison.Ordinal);
    }

    [Fact]
    public void Once_others_can_reach_the_shop_it_needs_a_proxy_with_TLS_and_no_open_setup()
    {
        var settings = GoodShop();
        settings["AllowedHosts"] = "localhost;shop.test";
        Assert.Equal(2, ProductionRules.ShopProblems(Config(settings), Part.Api).Count());
        settings["Http:TrustedProxies:0"] = "172.30.0.0/24";
        Assert.StartsWith("Shop:SetupCode", Assert.Single(ProductionRules.ShopProblems(Config(settings), Part.Api)), StringComparison.Ordinal);
        settings["Shop:SetupCode"] = "s3tup-aaaa-bbbb-cccc-dddd-06";
        Assert.Empty(ProductionRules.ShopProblems(Config(settings), Part.Api));
        settings.Remove("Shop:SetupCode");
        settings["Shop:Setup"] = "false";
        Assert.Empty(ProductionRules.ShopProblems(Config(settings), Part.Api));
    }
}
