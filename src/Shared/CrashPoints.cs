using System.Diagnostics;

namespace Pse.Shared;

/// <summary>
/// Named places where a fault test can kill the whole process, the way a power cut would: no finally blocks,
/// no graceful shutdown. Does nothing unless BOTH variables are set, and is refused in Production.
/// </summary>
public static class CrashPoints
{
    public const string AfterAttemptCommit = "after_attempt_commit";
    public const string AfterProviderAccept = "after_provider_accept";
    public const string AfterJournalCommit = "after_journal_commit";
    public const string AfterPayoutAccept = "after_payout_accept";
    public const string AfterOutboxPublish = "after_outbox_publish";

    private static readonly string? Armed =
        Environment.GetEnvironmentVariable("PSE_ALLOW_CRASH_POINTS") == "true" &&
        !string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Production", StringComparison.OrdinalIgnoreCase)
            ? Environment.GetEnvironmentVariable("PSE_CRASH_POINT") : null;

    public static void Hit(string name)
    {
        if (Armed != name) return;
        Console.Error.WriteLine($"CRASH POINT {name}: killing process {Environment.ProcessId}");
        Console.Error.Flush();
        Process.GetCurrentProcess().Kill();
        Thread.Sleep(Timeout.Infinite);
    }
}
