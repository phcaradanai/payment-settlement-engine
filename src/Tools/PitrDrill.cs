using System.Collections.Concurrent;
using System.Diagnostics;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>What merchants were told before the database died, held against what a restored copy knows.</summary>
public static class PitrDrill
{
    /// <summary>Takes payments until the time is up. Notes an ID only after the API confirmed the capture.</summary>
    public static async Task<int> LoadAsync(Lab lab)
    {
        var watch = Stopwatch.StartNew();
        var seconds = lab.Number("seconds", 15);
        var confirmed = new ConcurrentQueue<Guid>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            var shop = lab.As("Mango Stall");
            while (watch.Elapsed.TotalSeconds < seconds)
                try
                {
                    var id = await shop.Captured("pitr", 10_000);
                    confirmed.Enqueue(id);
                }
                catch (Exception e) when (e is LabException or TaskCanceledException or HttpRequestException) { await Task.Delay(200); }
        }));
        foreach (var id in confirmed) Console.WriteLine($"confirmed {id}");
        return 0;
    }

    public static async Task<int> CompareAsync(Lab lab)
    {
        List<Guid> confirmed = [];
        while (await Console.In.ReadLineAsync() is { } line) if (line.StartsWith("confirmed ", StringComparison.Ordinal)) confirmed.Add(Guid.Parse(line[10..]));
        await using var db = Db.Create(lab.Need("Database:ConnectionString"));
        var found = await db.QueryAsync<Guid>("""
            select i.id from pay.payment_intent i where i.id = any(@Confirmed) and i.status = 'CAPTURED' and exists (select 1 from ledger.journal j where j.payment_intent_id = i.id)
            """, new { Confirmed = confirmed.ToArray() });
        Console.WriteLine($"{found.Count} of {confirmed.Count} payments that had been confirmed are on the restored server with their journal, {confirmed.Count - found.Count} lost.");
        return found.Count == confirmed.Count ? 0 : 1;
    }
}
