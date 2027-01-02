using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pse.Ledger;
using Pse.Payments;
using Pse.Reconciliation;
using Pse.Settlement;
using Pse.Shared;

namespace Pse.Composition;

public static class PseServices
{
    /// <summary>
    /// Secrets as files, one per setting, named like the environment variable: Provider__ApiKey. That is how Docker, Kubernetes and most vaults
    /// hand them over. Unlike environment variables, they do not show up in process lists, crash reports and child processes.
    /// </summary>
    public static IConfigurationBuilder AddPseSecrets(this IConfigurationBuilder config) =>
        Environment.GetEnvironmentVariable("PSE_SECRETS_DIR") is { Length: > 0 } folder ? config.AddKeyPerFile(folder, optional: false) : config;

    /// <summary>The one place the modules are wired together, shared by Api, Worker and Tools.</summary>
    public static IServiceCollection AddPseCore(this IServiceCollection services, IConfiguration config)
    {
        T Options<T>(string section) where T : class, new() => config.GetSection(section).Get<T>() ?? new T();
        var connection = config["Database:ConnectionString"] ?? throw new InvalidOperationException("Database:ConnectionString is not set.");
        var provider = Options<ProviderOptions>("Provider");
        var notifications = Options<NotificationOptions>("Notifications");
        // Without a provider there is nobody to talk to, and no secret that could make somebody's webhook look like one of theirs.
        if (!provider.Enabled) provider.WebhookSecrets = [];
        if (provider.Enabled && provider.ApiKey.Length < 16) throw new InvalidOperationException("Provider:ApiKey must be at least 16 characters.");
        if (provider.Enabled && (provider.WebhookSecrets.Length == 0 || provider.WebhookSecrets.Any(s => s.Length < 16))) throw new InvalidOperationException("Provider:WebhookSecrets must hold at least one secret of 16 or more characters.");
        if (notifications.MasterSecret.Length < 32) throw new InvalidOperationException("Notifications:MasterSecret must be at least 32 characters.");

        services.AddSingleton(_ => Db.Create(connection));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider);
        services.AddSingleton(notifications);
        services.AddSingleton(Options<RecoveryOptions>("Recovery"));
        // A fresh connection every two minutes keeps DNS changes working; HttpClient itself is safe to share.
        services.AddSingleton<IProviderClient>(_ => new HttpProviderClient(new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2), MaxConnectionsPerServer = 200, AllowAutoRedirect = false,
        }), provider));
        services.AddSingleton<IOutcomeHandler, IntentOutcomes>();
        services.AddSingleton<IOutcomeHandler, PayoutOutcomes>();
        services.AddSingleton<AttemptEngine>();
        services.AddSingleton<SettlementService>();
        services.AddSingleton<IRefundGuard>(s => s.GetRequiredService<SettlementService>());
        services.AddSingleton<PaymentService>();
        services.AddSingleton<WebhookInbox>();
        services.AddSingleton(Options<AccessOptions>("Access"));
        services.AddSingleton<AccessService>();
        services.AddSingleton<StaffSessions>();
        services.AddSingleton(Options<ShopOptions>("Shop"));
        services.AddSingleton<ShopService>();
        services.AddSingleton<ShopAccounts>();
        services.AddSingleton<ShopReport>();
        services.AddSingleton<SaleService>();
        services.AddSingleton<DrawerService>();
        services.AddSingleton(Options<ReconciliationOptions>("Reconciliation"));
        services.AddSingleton<ReconciliationService>();
        services.AddSingleton<ICorrectionRules, CorrectionRules>();
        services.AddSingleton<AdjustmentService>();
        services.AddSingleton<OpsQueries>();
        services.AddSingleton<LedgerCheck>();
        return services;
    }
}
