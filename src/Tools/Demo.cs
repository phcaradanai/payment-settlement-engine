using Pse.Payments;

namespace Pse.Tools;

public static class Demo
{
    public static async Task<int> RunAsync(Lab lab)
    {
        var random = new Random(lab.Number("seed", 7));
        Console.WriteLine($"{await History.WriteAsync(lab.Need("Database:ConnectionString"), random)} synthetic sales of the past four weeks, for cash and by transfer");
        // The three shops with a demo sign-in use it. The others get a key that is worth nothing once this is done.
        var staff = lab.As("operator");
        var tills = new Dictionary<DemoShop, User>();
        foreach (var shop in Catalog.Shops)
            tills[shop] = lab.Personas.Any(p => p.Name == shop.Name) ? lab.As(shop.Name) : lab.WithToken((await staff.Post($"/v1/admin/merchants/{shop.Id}/api-keys")).Expect(200, 201).Text("token"));
        var products = new Dictionary<DemoShop, (Guid Id, long Price)[]>();
        foreach (var (shop, till) in tills) products[shop] = [.. (await till.Get("/v1/shop/products")).Expect(200).Json.EnumerateArray().Select(p => (p.GetProperty("id").GetGuid(), p.GetProperty("price_minor").GetInt64()))];

        // One day that reconciles cleanly and is paid out.
        await Sales(tills, products, random, 6, [null, null, null, "capture:duplicate_webhook", "authorize:decline", "capture:timeout"]);
        await lab.Quiet();
        var clean = await lab.CutStatement(0, 1);
        Console.WriteLine($"Clean statement: {clean.Lines} lines, {(await lab.Import(clean)).Expect(201).Long("matched")} matched");
        foreach (var shop in Catalog.Shops.Take(5)) await Settle(lab, shop.Name, approve: true);

        // One day with mistakes in the provider's statement, left open for a person to work on.
        await Sales(tills, products, random, 5, [null, null, "capture:pending", "refund:decline"]);
        await lab.Quiet();
        var wrong = await lab.CutStatement(6, 7);
        var result = (await lab.Import(wrong)).Expect(201);
        Console.WriteLine($"Statement with {wrong.Truth.Count} planted mistakes: {result.Long("matched")} matched, {result.Long("cases_opened")} cases opened");
        await Settle(lab, "Mango Stall", approve: false);

        foreach (var shop in Catalog.Shops.Where(s => lab.Personas.All(p => p.Name != s.Name)))
            foreach (var key in (await staff.Get($"/v1/admin/merchants/{shop.Id}/api-keys")).Expect(200).Json.EnumerateArray().Where(k => k.GetProperty("revoked_at").ValueKind == System.Text.Json.JsonValueKind.Null))
                (await staff.Post($"/v1/admin/api-keys/{key.GetProperty("id").GetGuid()}/revoke", new { reason = "Only for writing the demo" })).Expect(204);
        await lab.RequireSoundBooks();
        Console.WriteLine($"Done. The books balance. Open http://127.0.0.1:{lab.Config["PSE_PORT"] ?? "18080"}");
        return 0;
    }

    /// <summary>What people buy today: mostly by card here, because only that moves money through the ledger, and some in cash and by transfer.</summary>
    private static async Task Sales(Dictionary<DemoShop, User> tills, Dictionary<DemoShop, (Guid Id, long Price)[]> products, Random random, int each, string?[] scenarios)
    {
        var plan = tills.SelectMany(t => Enumerable.Range(0, each + t.Key.Busy / 6).Select(i =>
        {
            var lines = Enumerable.Range(0, random.Next(1, 4)).Select(_ => products[t.Key][random.Next(products[t.Key].Length)]).DistinctBy(p => p.Id).Select(p => (p.Id, p.Price, Quantity: p.Price > 20_000 ? 1 : random.Next(1, 4))).ToArray();
            var method = i < each ? SaleMethod.Card : random.Next(2) == 0 ? SaleMethod.Cash : SaleMethod.PromptPay;
            return (Till: t.Value, Lines: lines, Total: lines.Sum(l => l.Price * l.Quantity), Method: method, Scenario: method == SaleMethod.Card ? scenarios[i % scenarios.Length] : null, Refund: random.Next(5));
        })).ToArray();
        await Parallel.ForEachAsync(plan, new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (p, _) =>
        {
            var sale = (await p.Till.Post("/v1/shop/sales", new
            {
                lines = p.Lines.Select(l => new { quantity = l.Quantity, product_id = l.Id }), method = p.Method, total_minor = p.Total, sandbox_scenario = p.Scenario,
                cash_received_minor = p.Method == SaleMethod.Cash ? (p.Total + 9_999) / 10_000 * 10_000 : (long?)null,
            })).Expect(201).Json.GetProperty("sale");
            var id = sale.GetProperty("id").GetGuid();
            if (p.Method == SaleMethod.PromptPay && p.Refund > 0) (await p.Till.Post($"/v1/shop/sales/{id}/confirm")).Expect(200); // The others are still waiting for their transfer.
            if (p.Method != SaleMethod.Card) return;
            var state = await Lab.Until("the card", async () => (await p.Till.Get($"/v1/shop/sales/{id}")).Expect(200).Json.GetProperty("sale").GetProperty("state").GetString() is { } s and not SaleState.Checking ? s : null);
            if (state == SaleState.Paid && (p.Refund == 0 || p.Scenario == "refund:decline")) (await p.Till.Post($"/v1/shop/sales/{id}/refunds", new { amount_minor = p.Total / 2, reason = "Customer returned part of the order" })).Expect(200);
        });
        Console.WriteLine($"{plan.Length} synthetic sales of today");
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
