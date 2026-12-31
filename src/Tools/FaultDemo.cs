using System.Text;
using System.Text.Json;

namespace Pse.Tools;

/// <summary>
/// Provokes the failures a payment system must survive, against the running stack, and compares our records with the provider's own log.
/// Crash windows inside the processes are covered by tests/Fault, which kills real processes at chosen points.
/// </summary>
public static class FaultDemo
{
    public static async Task<int> RunAsync(Lab lab)
    {
        var checks = new List<(string Name, Func<Lab, Task<string>> Run)>
        {
            ("100 simultaneous captures with one key", SameKey), ("Same key, different amount", ReusedKey), ("Two refunds racing past the captured amount", RefundRace),
            ("Provider captures, reply times out", lab => Uncertain(lab, "capture:timeout,capture:no_webhook")), ("Provider captures, connection drops", lab => Uncertain(lab, "capture:lost,capture:no_webhook")),
            ("Provider answers 503 once", lab => Uncertain(lab, "capture:unavailable")), ("Provider finishes the capture later", lab => Uncertain(lab, "capture:pending")),
            ("Every webhook arrives three times", DuplicateWebhook), ("Provider declines the capture", Declined), ("Same statement imported twice", DuplicateStatement),
            ("Two approvals of one settlement", DoubleApproval), ("One merchant asks for another's payment", CrossTenant),
        };
        await lab.Quiet();
        var results = await Task.WhenAll(checks.Take(9).Select(c => Try(lab, c.Name, c.Run)));
        // These share the statement and the settlement queue, so they run one after another.
        var rest = new List<(string Name, bool Ok, string Evidence)>();
        foreach (var c in checks.Skip(9)) rest.Add(await Try(lab, c.Name, c.Run));
        await lab.Quiet();
        rest.Add(await Try(lab, "Every ledger invariant afterwards", async l => { await l.RequireSoundBooks(); return "all checks passed"; }));

        var report = new StringBuilder("| Fault | Result | Evidence |\n|---|---|---|\n");
        foreach (var r in results.Concat(rest)) report.Append($"| {r.Name} | {(r.Ok ? "held" : "BROKEN")} | {r.Evidence} |\n");
        await File.WriteAllTextAsync(Path.Combine(lab.OutDirectory("faults"), "report.md"), report.ToString());
        Console.WriteLine(report);
        return results.Concat(rest).All(r => r.Ok) ? 0 : 1;
    }

    private static async Task<(string Name, bool Ok, string Evidence)> Try(Lab lab, string name, Func<Lab, Task<string>> run)
    {
        try { return (name, true, await run(lab)); }
        catch (Exception e) when (e is LabException or HttpRequestException or JsonException) { return (name, false, e.Message.ReplaceLineEndings(" ")); }
    }

    private static void Require(bool ok, string otherwise) { if (!ok) throw new LabException(otherwise); }

    private static async Task<Guid> Authorized(User user, long amount, string? scenario = null)
    {
        var id = await user.CreateAsync("fault demo", amount, scenario);
        Require(await user.DoAndWait(id, "authorize") == "AUTHORIZED", "could not be authorized");
        return id;
    }

    private static async Task<string> SameKey(Lab lab)
    {
        var user = lab.As("Mango Stall");
        var id = await Authorized(user, 10_000);
        var key = Guid.NewGuid().ToString();
        var replies = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => user.Do(id, "capture", key: key)));
        await Lab.Until("the capture", async () => await user.Status(id) == "CAPTURED" ? "" : null);
        var (operations, journals) = ((await lab.ProviderDid(id, "CAPTURE")).Length, await Journals(lab, id, "CAPTURE"));
        Require(operations == 1 && journals == 1, $"{operations} provider captures, {journals} journals");
        return $"{replies.Length} requests ({Group(replies)}), 1 provider capture, 1 journal";
    }

    private static async Task<string> ReusedKey(Lab lab)
    {
        var user = lab.As("Noodle Bar");
        var id = await user.Captured("fault demo", 10_000);
        var key = Guid.NewGuid().ToString();
        (await user.Do(id, "refunds", new { amount_minor = 1_000 }, key)).Expect(200, 201, 202);
        var second = await user.Do(id, "refunds", new { amount_minor = 2_000 }, key);
        Require(second.Status is 409 or 422, $"accepted with HTTP {second.Status}");
        await Lab.Until("the refund", async () => (await user.Payment(id)).GetProperty("payment").GetProperty("refunded_minor").GetInt64() == 1_000 ? "" : null);
        return $"second request refused with {second.Status} {second.Text("code")}, refunded stays 10.00";
    }

    private static async Task<string> RefundRace(Lab lab)
    {
        var user = lab.As("Noodle Bar");
        var id = await user.Captured("fault demo", 10_000);
        var replies = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => user.Do(id, "refunds", new { amount_minor = 7_000 })));
        await Lab.Until("the refund", async () => (await user.Payment(id)).GetProperty("payment").GetProperty("refund_pending_minor").GetInt64() == 0 ? "" : null);
        var refunded = (await user.Payment(id)).GetProperty("payment").GetProperty("refunded_minor").GetInt64();
        Require(refunded == 7_000, $"refunded {refunded}");
        return $"{Group(replies)}, refunded 70.00 of 100.00";
    }

    private static async Task<string> Uncertain(Lab lab, string scenario)
    {
        var user = lab.As("Mango Stall");
        var id = await Authorized(user, 10_000, scenario);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var first = await user.Do(id, "capture");
        await Lab.Until("the lookup", async () => await user.Status(id) == "CAPTURED" ? "" : null);
        var (operations, journals) = ((await lab.ProviderDid(id, "CAPTURE")).Length, await Journals(lab, id, "CAPTURE"));
        Require(operations == 1 && journals == 1, $"{operations} provider captures, {journals} journals");
        return $"first answer {first.Status} {first.Text("status")}, final after {watch.Elapsed.TotalSeconds:0.0} s, 1 provider capture, 1 journal";
    }

    private static async Task<string> DuplicateWebhook(Lab lab)
    {
        var user = lab.As("Mango Stall");
        var id = await Authorized(user, 10_000, "capture:duplicate_webhook");
        await user.DoAndWait(id, "capture");
        var external = (await lab.ProviderDid(id, "CAPTURE"))[0].GetProperty("external_id").GetString();
        var row = await Lab.Until("three deliveries", async () =>
        {
            var e = (await lab.As("auditor").Get("/v1/admin/ops/webhooks")).Expect(200).Json.EnumerateArray().FirstOrDefault(w => w.GetProperty("external_id").GetString() == external && w.GetProperty("deliveries").GetInt32() == 3);
            return e.ValueKind == JsonValueKind.Object ? e.ToString() : null;
        });
        var journals = await Journals(lab, id, "CAPTURE");
        Require(journals == 1, $"{journals} journals");
        return "one event received 3 times, 1 journal";
    }

    private static async Task<string> Declined(Lab lab)
    {
        var user = lab.As("Mango Stall");
        var id = await Authorized(user, 10_000, "capture:decline");
        var status = await user.DoAndWait(id, "capture");
        var journals = await Journals(lab, id, "CAPTURE");
        Require(status == "AUTHORIZED" && journals == 0, $"{status}, {journals} journals");
        return "back to AUTHORIZED, nothing booked";
    }

    private static async Task<string> DuplicateStatement(Lab lab)
    {
        await lab.Quiet();
        var statement = await lab.CutStatement(0, 1);
        var first = (await lab.Import(statement)).Expect(201);
        var second = (await lab.Import(statement)).Expect(200, 201);
        Require(second.Text("duplicate") == "True", $"not recognized: {second.Raw}");
        return $"{statement.Lines} lines, first import matched {first.Long("matched")}, the second changed nothing";
    }

    private static async Task<string> DoubleApproval(Lab lab)
    {
        var (operatorUser, approver) = (lab.As("operator"), lab.As("approver"));
        var merchant = (await operatorUser.Get("/v1/admin/merchants")).Expect(200).Json.EnumerateArray().First(m => m.GetProperty("name").GetString() == "Noodle Bar").GetProperty("id").GetGuid();
        var batch = (await operatorUser.Post("/v1/admin/settlements", new { merchant_id = merchant })).Expect(201);
        var approvals = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.Long("amount_minor") })));
        await Lab.Until("the payout", async () => (await approver.Get($"/v1/admin/settlements/{batch.Id}")).Json.GetProperty("batch").GetProperty("status").GetString() == "PAID" ? "" : null);
        var payouts = (await lab.ProviderDid(batch.Id, "PAYOUT")).Length;
        var journals = (await approver.Get($"/v1/admin/ledger/journals?batchId={batch.Id}")).Expect(200).Json.GetArrayLength();
        Require(payouts == 1 && journals == 1, $"{payouts} payouts, {journals} journals");
        return $"{Group(approvals)}, 1 payout at the bank, 1 journal";
    }

    private static async Task<string> CrossTenant(Lab lab)
    {
        var id = await lab.As("Mango Stall").CreateAsync("fault demo", 5_000);
        var stranger = await lab.As("Noodle Bar").Get($"/v1/payment-intents/{id}");
        var staff = await lab.As("Noodle Bar").Get("/v1/admin/ledger/accounts");
        var forged = await lab.WithToken("pse_mango_0000000000000000").Get("/v1/payment-intents");
        Require((stranger.Status, staff.Status, forged.Status) == (404, 403, 401), $"{stranger.Status}, {staff.Status}, {forged.Status}");
        return "other merchant 404, staff page 403, forged key 401";
    }

    // ---- Broker outage: the script stops Kafka between these two ----

    public static async Task<int> BrokerDownAsync(Lab lab)
    {
        var user = lab.As("Mango Stall");
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(await user.Captured("broker outage", 5_000 + i));
        await Task.Delay(3000);
        var backlog = (await lab.As("auditor").Get("/v1/admin/ops/summary")).Expect(200).Long("outbox_backlog");
        Require(backlog > 0, "events were published although the broker should be down");
        foreach (var id in ids) Require(await Journals(lab, id, "CAPTURE") == 1, $"payment {id} was not booked");
        await File.WriteAllLinesAsync(Path.Combine(lab.OutDirectory("faults"), "broker.txt"), ids.Select(i => i.ToString()));
        Console.WriteLine($"Broker down: 5 payments captured and booked, {backlog} events waiting in the outbox");
        return 0;
    }

    public static async Task<int> BrokerBackAsync(Lab lab)
    {
        var ids = await File.ReadAllLinesAsync(Path.Combine(lab.OutDirectory("faults"), "broker.txt"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await lab.Quiet(120);
        await Lab.Until("the merchant to hear about every capture", async () =>
        {
            var sent = (await lab.SinkEvents("mango")).Where(e => e.Type == "payment.captured").Select(e => e.PaymentId).ToHashSet();
            return ids.All(sent.Contains) ? "" : null;
        });
        await lab.RequireSoundBooks();
        Console.WriteLine($"Broker back: outbox empty and all 5 notifications received after {watch.Elapsed.TotalSeconds:0.0} s, books balance");
        return 0;
    }

    private static async Task<int> Journals(Lab lab, Guid payment, string purpose) =>
        (await lab.As("auditor").Get($"/v1/admin/ledger/journals?paymentId={payment}&purpose={purpose}")).Expect(200).Json.GetArrayLength();
    private static string Group(IEnumerable<Reply> replies) => string.Join(", ", replies.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()}x {g.Key}"));
}
