using System.Diagnostics;
using Pse.Tests.TestKit;

namespace Pse.Tests.Fault;

/// <summary>
/// The same system as in the integration tests, but every part is a real operating system process.
/// A crash here is SIGKILL: no finally block, no graceful shutdown, no transaction clean-up by the application.
/// </summary>
public sealed class ProcessSystem : PseSystem
{
    private readonly Dictionary<string, Process> running = [];

    protected override async Task StartHostsAsync(Dictionary<string, string?> simulatorSettings)
    {
        await StartAsync("ProviderSimulator", simulatorSettings);
        await StartApiAsync();
        await StartWorkerAsync();
    }

    protected override Task StopHostsAsync()
    {
        foreach (var name in running.Keys.ToList()) Kill(name);
        return Task.CompletedTask;
    }

    public Task StartApiAsync(string? crashPoint = null) => StartAsync("Api", Settings(ApiUrl), crashPoint);
    public Task StartWorkerAsync(string? crashPoint = null) => StartAsync("Worker", Settings($"http://127.0.0.1:{FreePort()}"), crashPoint);

    public void Kill(string name)
    {
        if (!running.Remove(name, out var process)) return;
        if (!process.HasExited) process.Kill();
        process.WaitForExit(5000);
        process.Dispose();
    }

    /// <summary>Waits until the armed crash point has killed the process, and fails the test if it never fires.</summary>
    public async Task WaitForCrashAsync(string name)
    {
        await WaitAsync($"{name} to be killed by its crash point", () => Task.FromResult(running[name].HasExited));
        Assert.Equal(137, running[name].ExitCode); // 128 + SIGKILL
        running.Remove(name);
    }

    private async Task StartAsync(string name, Dictionary<string, string?> settings, string? crashPoint = null)
    {
        // Artifacts layout: .../bin/{project}/{configuration}/
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        var dll = Path.Combine(here.Parent!.Parent!.FullName, name, here.Name, $"Pse.{name}.dll");
        var info = new ProcessStartInfo("dotnet", [dll]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(dll)! };
        foreach (var (key, value) in settings) info.Environment[key == "urls" ? "ASPNETCORE_URLS" : key.Replace(":", "__", StringComparison.Ordinal)] = value;
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        info.Environment["PSE_ALLOW_CRASH_POINTS"] = "true";
        if (crashPoint is not null) info.Environment["PSE_CRASH_POINT"] = crashPoint;
        var process = Process.Start(info)!;
        var log = new List<string>();
        void Keep(object _, DataReceivedEventArgs e) { if (e.Data is not null) lock (log) log.Add(e.Data); }
        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        running[name] = process;

        using var http = new HttpClient();
        var health = settings["urls"] + (name == "Api" ? "/health/live" : "/health");
        await WaitAsync($"{name} to start", async () =>
        {
            if (process.HasExited) lock (log) Assert.Fail($"{name} exited with {process.ExitCode}:\n{string.Join('\n', log)}");
            try { return (await http.GetAsync(health)).IsSuccessStatusCode; } catch (HttpRequestException) { return false; }
        }, 30);
    }
}
