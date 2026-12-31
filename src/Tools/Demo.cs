namespace Pse.Tools;

public static class Demo
{
    private static readonly string[] Goods = ["mango sticky rice", "khao soi", "green curry", "used atlas", "boat noodles", "coconut ice cream", "paperback", "iced tea"];

    public static async Task<int> RunAsync(Lab lab)
    {
        var random = new Random(lab.Number("seed", 7));
        string[] merchants = ["Mango Stall", "Noodle Bar", "Quiet Bookshop"];
        // One day that reconciles cleanly and is paid out.
        await Payments(lab, merchants, random, 8, [null, null, null, "capture:duplicate_webhook", "authorize:decline", "capture:timeout"]);
        await lab.Quiet();
        var clean = await lab.CutStatement(0, 1);
        Console.WriteLine($"Clean statement: {clean.Lines} lines, {(await lab.Import(clean)).Expect(201).Long("matched")} matched");
        await Settle(lab, "Mango Stall", approve: true);
        await Settle(lab, "Noodle Bar", approve: true);

        // One day with mistakes in the provider's statement, left open for a person to work on.
        await Payments(lab, merchants, random, 6, [null, null, "capture:pending", "refund:decline"]);
        await lab.Quiet();
        var wrong = await lab.CutStatement(6, 7);
        var result = (await lab.Import(wrong)).Expect(201);
        Console.WriteLine($"Statement with {wrong.Truth.Count} planted mistakes: {result.Long("matched")} matched, {result.Long("cases_opened")} cases opened");
        await Settle(lab, "Mango Stall", approve: false);

        await lab.RequireSoundBooks();
        Console.WriteLine($"Done. The books balance. Open http://127.0.0.1:{lab.Config["PSE_PORT"] ?? "18080"}");
        return 0;
    }

    private static async Task Payments(Lab lab, string[] merchants, Random random, int each, string?[] scenarios)
    {
        var plan = merchants.SelectMany(m => Enumerable.Range(0, each).Select(i => (Merchant: m, Amount: random.Next(40, 2500) * 100L + (random.Next(3) == 0 ? 50 : 0), Item: Goods[random.Next(Goods.Length)], Scenario: scenarios[i % scenarios.Length], Refund: random.Next(4)))).ToArray();
        await Parallel.ForEachAsync(plan, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (p, _) =>
        {
            var user = lab.As(p.Merchant);
            var id = await user.CreateAsync(p.Item, p.Amount, p.Scenario);
            if (await user.DoAndWait(id, "authorize") != "AUTHORIZED" || await user.DoAndWait(id, "capture") != "CAPTURED") return;
            if (p.Refund == 0 || p.Scenario == "refund:decline") (await user.Do(id, "refunds", new { amount_minor = p.Amount / 2, reason = "Customer returned part of the order" })).Expect(200, 201, 202);
        });
        Console.WriteLine($"{plan.Length} synthetic payments");
    }

    private static async Task Settle(Lab lab, string merchant, bool approve)
    {
        var (operatorUser, approver) = (lab.As("operator"), lab.As("approver"));
        var id = (await operatorUser.Get("/v1/admin/merchants")).Expect(200).Json.EnumerateArray().First(m => m.GetProperty("name").GetString() == merchant).GetProperty("id").GetGuid();
        var preview = (await operatorUser.Get($"/v1/admin/settlements/eligible?merchantId={id}")).Expect(200);
        if (preview.Long("item_count") == 0) return;
        var batch = (await operatorUser.Post("/v1/admin/settlements", new { merchant_id = id })).Expect(201);
        if (!approve) { Console.WriteLine($"Settlement for {merchant} is waiting for approval"); return; }
        (await approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.Long("amount_minor") })).Expect(200, 202);
        await Lab.Until("the payout", async () => (await approver.Get($"/v1/admin/settlements/{batch.Id}")).Json.GetProperty("batch").GetProperty("status").GetString() == "PAID" ? "paid" : null);
        Console.WriteLine($"Settlement for {merchant} paid: {batch.Long("amount_minor") / 100m:N2} baht");
    }

    /// <summary>The smallest proof that a deployment or a restored database works from end to end.</summary>
    public static async Task<int> SmokeAsync(Lab lab)
    {
        var user = lab.As("Mango Stall");
        // During a restore drill the provider's webhooks would reach the original system, so they are switched off there.
        var id = await user.Captured("smoke test", 12_345, lab.Config["scenario"]);
        (await user.Do(id, "refunds", new { amount_minor = 345 })).Expect(200, 201, 202);
        await lab.Quiet();
        var payment = (await user.Payment(id)).GetProperty("payment");
        if (payment.GetProperty("refunded_minor").GetInt64() != 345) throw new LabException($"unexpected payment state: {payment}");
        await lab.RequireSoundBooks();
        Console.WriteLine($"Smoke test passed: payment {id} captured and partly refunded, books balance");
        return 0;
    }
}
