using System.Text;
using System.Text.Json;
using Npgsql;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>ADR 0011: what a customer bought, how it was paid, and the receipt for it.</summary>
public sealed class SaleTests(PseSystem system) : IClassFixture<PseSystem>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private async Task<(Guid Id, ApiUser User)> ShopAsync(string name = "Stall", string? promptpay = "0812345678")
    {
        var (id, user) = await system.NewMerchantAsync(name, 300, category: "fruit");
        (await user.SendAsync(HttpMethod.Put, "/v1/shop", new { name, category = "fruit", promptpay_id = promptpay, address = "12 Market Road", phone = (string?)null, tax_id = (string?)null, receipt_note = "Thank you" })).Expect(200);
        return (id, user);
    }
    private static async Task<Guid> ProductAsync(ApiUser user, string name = "Mango", long price = 4_500) => (await user.Post("/v1/shop/products", new { name, price_minor = price, picture = "art:mango" })).Expect(201).Id;
    private static object Line(string name, long unit, int quantity = 1) => new { quantity, name, unit_minor = unit };
    private static Task<ApiResult> Sell(ApiUser user, string method, long total, object line, string? key = null, string? collect = null, string? scenario = null, long discount = 0) =>
        user.Post("/v1/shop/sales", new { lines = new[] { line }, method, total_minor = total, discount_minor = discount, collect, sandbox_scenario = scenario }, key);
    private static string State(ApiResult r) => r.Json.GetProperty("sale").GetProperty("state").GetString()!;
    private static Guid Id(ApiResult r) => r.Json.GetProperty("sale").GetProperty("id").GetGuid();
    private static string Token(ApiResult r) => r.Json.GetProperty("sale").GetProperty("token").GetString()!;

    [Fact]
    public async Task Cash_is_paid_at_once_gets_a_receipt_and_never_enters_our_books()
    {
        var (shop, user) = await ShopAsync();
        var mango = await ProductAsync(user);
        var journals = await system.ScalarAsync("select count(*) from ledger.journal j join ledger.posting p on p.journal_id = j.id join ledger.account a on a.id = p.account_id where a.merchant_id = @shop", new { shop });
        var sale = (await user.Post("/v1/shop/sales", new { lines = new object[] { new { quantity = 3, product_id = mango }, Line("Bag", 500) }, method = "CASH", total_minor = 13_000, discount_minor = 1_000, cash_received_minor = 20_000, note = "Table 4" })).Expect(201);
        Assert.Equal("PAID", State(sale));
        Assert.Equal(journals, await system.ScalarAsync("select count(*) from ledger.journal j join ledger.posting p on p.journal_id = j.id join ledger.account a on a.id = p.account_id where a.merchant_id = @shop", new { shop }));

        // The receipt keeps what was agreed, whatever happens to the product afterwards.
        (await user.SendAsync(HttpMethod.Put, $"/v1/shop/products/{mango}", new { name = "Better mango", price_minor = 9_900 })).Expect(200);
        (await user.SendAsync(HttpMethod.Delete, $"/v1/shop/products/{mango}")).Expect(204);
        var receipt = (await system.Anonymous.Get($"/v1/receipts/{Token(sale)}")).Expect(200).Json;
        Assert.Equal((1, "CASH", "PAID", 13_000, 20_000), (receipt.GetProperty("number").GetInt32(), receipt.GetProperty("method").GetString(), receipt.GetProperty("state").GetString(), receipt.GetProperty("paid_minor").GetInt32(), receipt.GetProperty("cash_received_minor").GetInt32()));
        Assert.Equal(["3 Mango 4500 art:mango", "1 Bag 500 "], receipt.GetProperty("lines").EnumerateArray().Select(l => $"{l.GetProperty("quantity")} {l.GetProperty("name")} {l.GetProperty("unit_minor")} {l.GetProperty("picture")}"));
        Assert.Equal("12 Market Road", receipt.GetProperty("shop").GetProperty("address").GetString());
        Assert.Equal(JsonValueKind.Null, receipt.GetProperty("promptpay").ValueKind);
        (await system.Anonymous.Get("/v1/receipts/AAAAAAAAAAAAAAAAAAAAAA")).Expect(404);
    }

    [Fact]
    public async Task A_transfer_stays_open_until_the_shop_has_seen_it()
    {
        var (_, user) = await ShopAsync();
        var sale = (await Sell(user, "PROMPTPAY", 12_050, Line("Durian", 12_050))).Expect(201);
        Assert.Equal("OPEN", State(sale));
        var code = sale.Text("promptpay");
        // Somebody may scan the code of a demo with a real banking app. It must not send money to anybody. ShopTests has the code of a real shop.
        Assert.Contains("0066000000000", code, StringComparison.Ordinal);
        Assert.DoesNotContain("812345678", code, StringComparison.Ordinal);
        Assert.Contains("5406120.50", code, StringComparison.Ordinal);
        Assert.Equal(code, (await system.Anonymous.Get($"/v1/receipts/{Token(sale)}")).Expect(200).Text("promptpay"));
        Assert.Equal(1, (await user.Get("/v1/shop/summary")).Expect(200).Json.GetProperty("open").GetProperty("transfers").GetInt32());

        (await user.SendAsync(HttpMethod.Put, $"/v1/shop/sales/{Id(sale)}/slip", "<svg onload='alert(1)'/>"u8.ToArray())).Expect(422);
        (await user.SendAsync(HttpMethod.Put, $"/v1/shop/sales/{Id(sale)}/slip", Png)).Expect(204);
        var paid = (await user.Post($"/v1/shop/sales/{Id(sale)}/confirm")).Expect(200);
        Assert.Equal(("PAID", true), (State(paid), paid.Json.GetProperty("sale").GetProperty("has_slip").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, paid.Json.GetProperty("promptpay").ValueKind); // Nobody pays twice from an old code.
        (await user.Post($"/v1/shop/sales/{Id(sale)}/confirm")).Expect(200);
        Assert.Equal("illegal_transition", (await user.Post($"/v1/shop/sales/{Id(sale)}/cancel")).Expect(409).Code);

        // The slip names the customer, so nobody else gets it.
        (await user.Get($"/v1/shop/sales/{Id(sale)}/slip")).Expect(200);
        (await system.OtherMerchant.Get($"/v1/shop/sales/{Id(sale)}/slip")).Expect(404);
        var slip = await system.Db.App.SingleOrDefaultAsync<Guid>("select id from pay.picture where sale_id = @Id", new { Id = Id(sale) });
        (await system.Anonymous.Get($"/v1/photos/{slip}")).Expect(404);

        var (_, other) = await ShopAsync("No account", promptpay: null);
        Assert.Equal("promptpay_not_set", (await Sell(other, "PROMPTPAY", 100, Line("x", 100))).Expect(409).Code);
    }

    [Fact]
    public async Task A_card_is_charged_in_one_go_and_the_ledger_has_it()
    {
        var (shop, user) = await ShopAsync();
        var key = Guid.NewGuid().ToString();
        var sale = (await Sell(user, "CARD", 10_000, Line("Basket", 5_000, 2), key)).Expect(201);
        await PseSystem.WaitAsync("the charge", async () => State(await user.Get($"/v1/shop/sales/{Id(sale)}")) == "PAID");
        Assert.Equal(9_700, await system.PayableAsync(shop));
        // The same press again, for example after the network dropped, changes nothing.
        Assert.Equal(Id(sale), Id((await Sell(user, "CARD", 10_000, Line("Basket", 5_000, 2), key)).Expect(201)));
        Assert.Equal("idempotency_key_reused", (await Sell(user, "CARD", 5_000, Line("Basket", 5_000), key)).Expect(409).Code);
        Assert.Single(await system.ProviderOperationsAsync(Id(sale), "CAPTURE"));
        Assert.Equal("2 × Basket", (await user.PaymentAsync(Id(sale))).GetProperty("payment").GetProperty("reference").GetString());

        var refunded = (await user.Post($"/v1/shop/sales/{Id(sale)}/refunds", new { amount_minor = 4_000, reason = "one was bad" })).Expect(200);
        await PseSystem.WaitAsync("the refund", async () => (await user.Get($"/v1/shop/sales/{Id(sale)}")).Json.GetProperty("sale").GetProperty("refunded_minor").GetInt64() == 4_000);
        Assert.Equal("one was bad", refunded.Json.GetProperty("refunds")[0].GetProperty("reason").GetString());
        Assert.Equal(5_820, await system.PayableAsync(shop));
    }

    [Theory]
    [InlineData("authorize:decline", "FAILED")]
    [InlineData("authorize:timeout", "PAID")]
    [InlineData("capture:timeout", "PAID")]
    [InlineData("capture:pending", "PAID")]
    public async Task Whatever_the_provider_does_a_card_sale_ends_where_its_payment_does(string scenario, string state)
    {
        var (_, user) = await ShopAsync();
        var sale = (await Sell(user, "CARD", 10_000, Line("Basket", 10_000), scenario: scenario)).Expect(201);
        // As the console does: ask again while the provider is thinking, and go on from there.
        await PseSystem.WaitAsync($"{scenario} to end {state}", async () => State(await user.Post($"/v1/shop/sales/{Id(sale)}/charge")) == state);
        Assert.Equal(state == "PAID" ? 1 : 0, (await system.ProviderOperationsAsync(Id(sale), "CAPTURE")).Length);
    }

    [Fact]
    public async Task A_card_that_is_accepted_late_is_still_charged_although_nobody_is_waiting()
    {
        const string late = "authorize:timeout,authorize:no_webhook"; // only the worker's lookup finds out
        var (_, user) = await ShopAsync();
        async Task<string> Seen(Guid id) => State(await user.Get($"/v1/shop/sales/{id}"));
        Task<int> Backdate(Guid id) => system.Db.App.ExecuteAsync("update pay.attempt set created_at = created_at - interval '20 minutes' where intent_id = @id", new { id });

        // These four stay with a person: wanted that way, too long ago, refused by the provider, and a payment that the shop's own server made.
        var held = Id((await Sell(user, "CARD", 1_000, Line("Deposit", 1_000), collect: "HOLD", scenario: late)).Expect(201));
        var old = Id((await Sell(user, "CARD", 2_000, Line("Yesterday", 2_000), scenario: late)).Expect(201));
        Assert.Equal(1, await Backdate(old));
        var refused = Id((await Sell(user, "CARD", 3_000, Line("Refused", 3_000), scenario: "capture:decline")).Expect(201));
        var own = await user.AuthorizedAsync(4_000);
        (await user.Post($"/v1/shop/sales/{own}/receipt")).Expect(200);

        var now = Id((await Sell(user, "CARD", 5_000, Line("Basket", 5_000), scenario: late)).Expect(201));
        var link = (await Sell(user, "CARD", 6_000, Line("Delivery", 6_000), collect: "LINK", scenario: late)).Expect(201);
        await system.Anonymous.Post($"/v1/receipts/{Token(link)}/pay");
        // Nobody presses anything from here on. The page only looks.
        foreach (var id in new[] { now, Id(link) })
        {
            await PseSystem.WaitAsync("the late card to be charged", async () => await Seen(id) == "PAID", 30);
            Assert.Single(await system.ProviderOperationsAsync(id, "CAPTURE"));
        }
        foreach (var id in new[] { held, old, refused, own }) await PseSystem.WaitAsync("a person to be asked", async () => await Seen(id) == "HELD");
        await Task.Delay(4_000); // longer than the worker leaves a sale to whoever asked for it
        foreach (var id in new[] { held, old, own })
        {
            Assert.Equal("HELD", await Seen(id));
            Assert.Empty(await system.ProviderOperationsAsync(id, "CAPTURE"));
        }
        Assert.Equal(("HELD", 1), (await Seen(refused), await system.ScalarAsync("select count(*) from pay.attempt where intent_id = @refused and operation = 'CAPTURE'", new { refused })));
    }

    [Fact]
    public async Task A_card_can_be_held_first_or_paid_by_the_customer_from_a_link()
    {
        var (_, user) = await ShopAsync();
        var held = (await Sell(user, "CARD", 10_000, Line("Deposit", 10_000), collect: "HOLD")).Expect(201);
        await PseSystem.WaitAsync("the hold", async () => State(await user.Get($"/v1/shop/sales/{Id(held)}")) == "HELD");
        Assert.Equal(1, (await user.Get("/v1/shop/summary")).Expect(200).Json.GetProperty("open").GetProperty("held").GetInt32());
        (await user.Post($"/v1/shop/sales/{Id(held)}/cancel")).Expect(200);
        await PseSystem.WaitAsync("the release", async () => State(await user.Get($"/v1/shop/sales/{Id(held)}")) == "CANCELLED");

        var link = (await Sell(user, "CARD", 7_700, Line("Delivery", 7_700), collect: "LINK")).Expect(201);
        Assert.Equal(("OPEN", 0), (State(link), (await system.ProviderOperationsAsync(Id(link), "AUTHORIZE")).Length));
        var bill = (await system.Anonymous.Get($"/v1/receipts/{Token(link)}")).Expect(200).Json;
        Assert.True(bill.GetProperty("can_pay").GetBoolean());
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => system.Anonymous.Post($"/v1/receipts/{Token(link)}/pay")));
        await PseSystem.WaitAsync("the customer's payment", async () => State(await user.Post($"/v1/shop/sales/{Id(link)}/charge")) == "PAID");
        Assert.Single(await system.ProviderOperationsAsync(Id(link), "CAPTURE"));
        // Nobody can charge a sale from outside that the shop did not offer for that.
        var cash = (await Sell(user, "CASH", 100, Line("x", 100))).Expect(201);
        (await system.Anonymous.Post($"/v1/receipts/{Token(cash)}/pay")).Expect(404);
        (await system.Anonymous.Post($"/v1/receipts/{Token(held)}/pay")).Expect(404);
    }

    [Fact]
    public async Task A_sale_that_does_not_add_up_or_is_out_of_date_is_refused()
    {
        var (_, user) = await ShopAsync();
        var mango = await ProductAsync(user);
        var line = new { quantity = 2, product_id = mango };
        Assert.Equal("price_changed", (await Sell(user, "CASH", 8_000, line)).Expect(409).Code);
        Assert.Equal("invalid_lines", (await Sell(user, "CASH", 9_000, new { quantity = 2, product_id = mango, name = "Mango", unit_minor = 1 })).Expect(422).Code);
        Assert.Equal("product_gone", (await Sell(user, "CASH", 9_000, new { quantity = 2, product_id = await ProductAsync(system.OtherMerchant) })).Expect(409).Code);
        Assert.Equal("invalid_amount", (await Sell(user, "CASH", 0, line, discount: 9_000)).Expect(422).Code);
        Assert.Equal("invalid_quantity", (await Sell(user, "CASH", 0, Line("x", 100, 0))).Expect(422).Code);
        Assert.Equal("invalid_collect", (await Sell(user, "CASH", 9_000, line, collect: "HOLD")).Expect(422).Code);
        Assert.Equal("cash_too_little", (await user.Post("/v1/shop/sales", new { lines = new[] { line }, method = "CASH", total_minor = 9_000, cash_received_minor = 8_999 })).Expect(422).Code);
        Assert.Equal("idempotency_key_required", (await user.SendAsync(HttpMethod.Post, "/v1/shop/sales", new { lines = new[] { line }, method = "CASH", total_minor = 9_000 })).Expect(400).Code);
        Assert.Equal(0, (await user.Get("/v1/shop/sales")).Expect(200).Json.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Refunds_of_cash_are_written_down_once_and_never_exceed_the_sale()
    {
        var (_, user) = await ShopAsync();
        var sale = Id((await Sell(user, "CASH", 10_000, Line("Basket", 10_000))).Expect(201));
        var key = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++) (await user.Post($"/v1/shop/sales/{sale}/refunds", new { amount_minor = 6_000 }, key)).Expect(200);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => user.Post($"/v1/shop/sales/{sale}/refunds", new { amount_minor = 2_000 })));
        Assert.Equal((2, 4), (results.Count(r => (int)r.Status == 200), results.Count(r => (int)r.Status == 422)));
        Assert.Equal(10_000, (await user.Get($"/v1/shop/sales/{sale}")).Json.GetProperty("sale").GetProperty("refunded_minor").GetInt64());
        var today = (await user.Get("/v1/shop/summary")).Expect(200).Json.GetProperty("days")[0];
        Assert.Equal((10_000, 10_000), (today.GetProperty("cash_minor").GetInt64(), today.GetProperty("refunded_minor").GetInt64()));
    }

    [Fact]
    public async Task The_drawer_knows_what_should_be_in_it()
    {
        var (_, user) = await ShopAsync();
        Assert.Equal(JsonValueKind.Null, (await user.Get("/v1/shop/drawer")).Expect(200).Json.GetProperty("drawer").ValueKind);
        var before = Id((await Sell(user, "CASH", 10_000, Line("Before", 10_000))).Expect(201));
        (await user.Post("/v1/shop/drawer/open", new { opening_minor = 50_000 })).Expect(200);
        Assert.Equal("drawer_open", (await user.Post("/v1/shop/drawer/open", new { opening_minor = 0 })).Expect(409).Code);
        await Sell(user, "PROMPTPAY", 70_000, Line("Not cash", 70_000));
        (await user.Post($"/v1/shop/sales/{before}/refunds", new { amount_minor = 4_000 })).Expect(200); // Out of this drawer, though it was sold before.
        Assert.Equal("reason_required", (await user.Post("/v1/shop/drawer/moves", new { amount_minor = -6_000, note = " " })).Expect(422).Code);
        // The same press twice, because the first answer got lost.
        var press = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++) (await user.Post("/v1/shop/drawer/moves", new { amount_minor = -6_000, note = "ice" }, press)).Expect(200);
        Assert.Equal("idempotency_key_reused", (await user.Post("/v1/shop/drawer/moves", new { amount_minor = -7_000, note = "ice" }, press)).Expect(409).Code);
        // A transfer that is sent back from the bank leaves the drawer alone. One that is handed back in cash does not.
        var transfer = Id((await Sell(user, "PROMPTPAY", 5_000, Line("Transfer", 5_000))).Expect(201));
        (await user.Post($"/v1/shop/sales/{transfer}/confirm")).Expect(200);
        (await user.Post($"/v1/shop/sales/{transfer}/refunds", new { amount_minor = 1_000 })).Expect(200);
        Assert.Equal(4_000, (await user.Get("/v1/shop/drawer")).Json.GetProperty("drawer").GetProperty("refunds_minor").GetInt64());
        (await user.Post($"/v1/shop/sales/{transfer}/refunds", new { amount_minor = 2_000, from_drawer = true })).Expect(200);
        (await user.Post($"/v1/shop/sales/{before}/refunds", new { amount_minor = 3_000, from_drawer = false })).Expect(200); // Out of the owner's own purse.
        Assert.Equal(6_000, (await user.Get("/v1/shop/drawer")).Json.GetProperty("drawer").GetProperty("refunds_minor").GetInt64());
        // Closing in the middle of a rush: every sale is in this drawer or in none, and what was expected fits exactly those.
        var rush = Enumerable.Range(0, 30).Select(i => Sell(user, "CASH", 100, Line($"rush {i}", 100))).ToArray();
        var closed = (await user.Post("/v1/shop/drawer/close", new { counted_minor = 37_000 })).Expect(200);
        foreach (var r in await Task.WhenAll(rush)) r.Expect(201);
        Assert.Equal(38_000 + closed.Long("sales_minor"), closed.Long("expected_minor"));
        var history = Assert.Single((await user.Get("/v1/shop/drawer/history")).Expect(200).Json.EnumerateArray());
        Assert.Equal((closed.Long("expected_minor"), closed.Long("sales_minor"), 37_000), (history.GetProperty("expected_minor").GetInt64(), history.GetProperty("sales_minor").GetInt64(), history.GetProperty("counted_minor").GetInt64()));
        // The sum may be right although somebody helped themselves. So the owner sees every move, with its reason and who wrote it.
        foreach (var moves in new[] { closed.Json.GetProperty("moves"), history.GetProperty("moves") })
            Assert.Equal((-6_000, "ice", true), Assert.Single(moves.EnumerateArray()) is var m ? (m.GetProperty("amount_minor").GetInt32(), m.GetProperty("note").GetString(), m.GetProperty("created_by").GetString()!.Length > 0) : default);
        Assert.Equal(0, await system.ScalarAsync("select coalesce(sum(violations), 0)::bigint from ops.verify_invariants()"));
    }

    [Fact]
    public async Task The_same_basket_sent_many_times_is_sold_once()
    {
        var (_, user) = await ShopAsync();
        var basket = Guid.NewGuid().ToString();
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Sell(user, "CASH", 4_500, Line("Mango", 4_500), basket)));
        Assert.Single(answers.Select(a => Id(a.Expect(201))).Distinct());
        Assert.Equal(1, (await user.Get("/v1/shop/sales")).Json.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Receipt_numbers_have_no_gap_and_no_double_when_many_tills_sell_at_once()
    {
        var (_, user) = await ShopAsync();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(async i => (await Sell(user, i % 2 == 0 ? "CASH" : "PROMPTPAY", 100, Line($"item {i}", 100))).Expect(201)));
        var numbers = (await user.Get("/v1/shop/sales?limit=200")).Json.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("number").GetInt32()).Order().ToArray();
        Assert.Equal(Enumerable.Range(1, 40), numbers);
    }

    [Fact]
    public async Task The_list_and_the_figures_hold_every_way_to_pay_and_only_this_shop()
    {
        var (_, user) = await ShopAsync();
        await Sell(user, "CASH", 1_000, Line("Mango", 1_000));
        await Sell(user, "CASH", 3_000, Line("mango", 1_000, 3));
        var transfer = Id(await Sell(user, "PROMPTPAY", 2_000, Line("Durian", 2_000)));
        (await user.Post($"/v1/shop/sales/{transfer}/confirm")).Expect(200);
        await Sell(user, "PROMPTPAY", 99_900, Line("Never paid", 99_900));
        var fromServer = await user.CapturedAsync(5_000); // Made by the shop's own server, without a sale.

        var list = (await user.Get("/v1/shop/sales")).Expect(200).Json.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(["order", "Never paid", "Durian", "3 × mango", "Mango"], list.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(2, (await user.Get("/v1/shop/sales?search=MANGO")).Json.GetProperty("items").GetArrayLength());
        Assert.Equal("Durian", (await user.Get("/v1/shop/sales?search=%233")).Json.GetProperty("items")[0].GetProperty("name").GetString());
        Assert.Equal("Never paid", (await user.Get("/v1/shop/sales?state=OPEN")).Json.GetProperty("items")[0].GetProperty("name").GetString());
        var page = (await user.Get("/v1/shop/sales?limit=2")).Json;
        Assert.Equal("Durian", (await user.Get($"/v1/shop/sales?limit=2&before={page.GetProperty("next_before").GetGuid()}")).Json.GetProperty("items")[0].GetProperty("name").GetString());

        var summary = (await user.Get("/v1/shop/summary")).Expect(200).Json;
        var day = Assert.Single(summary.GetProperty("days").EnumerateArray());
        Assert.Equal((4, 4_000, 2_000, 5_000), (day.GetProperty("sales").GetInt32(), day.GetProperty("cash_minor").GetInt64(), day.GetProperty("promptpay_minor").GetInt64(), day.GetProperty("card_minor").GetInt64()));
        Assert.Equal(150, summary.GetProperty("card_fees_minor").GetInt64());
        Assert.Equal((4L, 4_000L), (summary.GetProperty("best_sellers")[0].GetProperty("quantity").GetInt64(), summary.GetProperty("best_sellers")[0].GetProperty("amount_minor").GetInt64()));
        var today = summary.GetProperty("today").GetString()!;
        Assert.Equal(30, (await user.Get($"/v1/shop/summary?from={DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddDays(-29):yyyy-MM-dd}&to={today}")).Expect(200).Json.GetProperty("days").GetArrayLength());
        (await user.Get("/v1/shop/summary?from=2020-01-01")).Expect(422);

        // A payment that has no receipt yet can still get one, once.
        for (var i = 0; i < 2; i++) (await user.Post($"/v1/shop/sales/{fromServer}/receipt")).Expect(200);
        Assert.Equal(5, (await user.Get($"/v1/shop/sales/{fromServer}")).Json.GetProperty("sale").GetProperty("number").GetInt32());
        Assert.Equal(5, (await user.Get("/v1/shop/sales")).Json.GetProperty("items").GetArrayLength());
        (await system.OtherMerchant.Post($"/v1/shop/sales/{transfer}/confirm")).Expect(404);
        (await system.OtherMerchant.Get($"/v1/shop/sales/{transfer}")).Expect(404);
        (await system.OtherMerchant.Post($"/v1/shop/sales/{fromServer}/receipt")).Expect(404);
    }

    [Fact]
    public async Task What_sells_best_is_counted_in_money_that_stayed()
    {
        var (_, user) = await ShopAsync();
        var mango = await ProductAsync(user, "Zebra mango", 10_000);
        // A tenth off a basket of two things, a quarter of what was paid given back, and one sale given back completely.
        var sale = Id((await user.Post("/v1/shop/sales", new { lines = new object[] { new { quantity = 1, product_id = mango }, Line("Tea", 10_000) }, method = "CASH", total_minor = 18_000, discount_minor = 2_000 })).Expect(201));
        (await user.Post($"/v1/shop/sales/{sale}/refunds", new { amount_minor = 4_500 })).Expect(200);
        var gone = Id((await Sell(user, "CASH", 50_000, Line("Durian", 50_000))).Expect(201));
        (await user.Post($"/v1/shop/sales/{gone}/refunds")).Expect(200);
        (await user.SendAsync(HttpMethod.Put, $"/v1/shop/products/{mango}", new { name = "Apple mango", price_minor = 10_000 })).Expect(200);
        (await Sell(user, "CASH", 10_000, new { quantity = 1, product_id = mango })).Expect(201);
        var best = (await user.Get("/v1/shop/summary")).Expect(200).Json.GetProperty("best_sellers").EnumerateArray().Select(b => $"{b.GetProperty("name")} {b.GetProperty("quantity")} {b.GetProperty("amount_minor")}");
        Assert.Equal(["Apple mango 2 16750", "Tea 1 6750"], best); // Under its present name, and together what the shop still has.
    }

    [Fact]
    public async Task Photos_have_a_limit_for_each_shop_and_slips_go_after_three_months()
    {
        await using var small = new SmallDisk();
        await small.InitializeAsync();
        var big = Png.Concat(new byte[590_000]).ToArray();
        (await small.Merchant.SendAsync(HttpMethod.Post, "/v1/shop/photos", big)).Expect(201);
        Assert.Equal("too_many_photos", (await small.Merchant.SendAsync(HttpMethod.Post, "/v1/shop/photos", big)).Expect(409).Code);
        (await small.OtherMerchant.SendAsync(HttpMethod.Post, "/v1/shop/photos", big)).Expect(201);

        (await small.Merchant.SendAsync(HttpMethod.Put, "/v1/shop", new { name = "Stall", category = "fruit", promptpay_id = "0812345678", address = (string?)null, phone = (string?)null, tax_id = (string?)null, receipt_note = (string?)null })).Expect(200);
        var sales = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            sales.Add(Id((await Sell(small.Merchant, "PROMPTPAY", 100, Line("x", 100))).Expect(201)));
            (await small.Merchant.SendAsync(HttpMethod.Put, $"/v1/shop/sales/{sales[i]}/slip", Png)).Expect(204);
        }
        await small.Db.Owner.ExecuteAsync($"update pay.picture set created_at = now() - interval '91 days' where sale_id = '{sales[0]}'");
        await small.Db.Owner.ExecuteAsync("insert into pay.sign_in_failure (login, address, last_at) values ('old', '198.51.100.7', now() - interval '2 days'), ('new', '198.51.100.7', now())");
        await new Pse.Worker.Retention(small.Db.App, new Pse.Worker.WorkerOptions()).PurgeAsync(default);
        Assert.Equal((1, 1, 1), (await small.ScalarAsync("select count(*) from pay.picture where sale_id is not null"), await small.ScalarAsync("select count(*) from pay.sign_in_failure"), await small.ScalarAsync("select count(*) from pay.sign_in_failure where login = 'new'")));
    }
    private sealed class SmallDisk : PseSystem { protected override Dictionary<string, string?> Extra => new() { ["Shop:PhotoMegabytes"] = "1" }; }

    [Fact]
    public async Task The_file_for_the_books_runs_no_formulas()
    {
        var (_, user) = await ShopAsync();
        await user.Post("/v1/shop/sales", new { lines = new[] { Line("ข้าวเหนียว \"พิเศษ\"", 4_050) }, method = "CASH", total_minor = 4_050, note = "=HYPERLINK(\"http://evil.test\")" });
        var csv = (await user.Get("/v1/shop/sales/export")).Expect(200).Raw.TrimStart('\uFEFF').Split("\r\n");
        Assert.Equal("receipt,paid_at,items,method,amount,refunded,fee,sold_by,note", csv[0]);
        Assert.EndsWith(",\"1 x ข้าวเหนียว \"\"พิเศษ\"\"\",CASH,40.50,0.00,0.00,\"Stall\",\"'=HYPERLINK(\"\"http://evil.test\"\")\"", csv[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Photos_are_judged_by_their_content_and_only_for_the_shop_that_sent_them()
    {
        var (_, user) = await ShopAsync();
        (await user.SendAsync(HttpMethod.Post, "/v1/shop/photos", "GIF89a"u8.ToArray())).Expect(422);
        (await user.SendAsync(HttpMethod.Post, "/v1/shop/photos", new byte[600_001])).Expect(413);
        var photo = (await user.SendAsync(HttpMethod.Post, "/v1/shop/photos", Png)).Expect(201);
        (await system.Anonymous.Get($"/v1/photos/{photo.Id}")).Expect(200);
        (await user.Post("/v1/shop/products", new { name = "Mango", price_minor = 1, picture = photo.Text("picture") })).Expect(201);
        Assert.Equal("invalid_picture", (await system.OtherMerchant.Post("/v1/shop/products", new { name = "Mango", price_minor = 1, picture = photo.Text("picture") })).Expect(422).Code);
        foreach (var bad in new[] { "https://evil.test/x.png", "art:../../x", "photo:1", "art:" }) (await user.Post("/v1/shop/products", new { name = "Mango", price_minor = 1, picture = bad })).Expect(422);
    }

    [Fact]
    public async Task The_database_itself_keeps_sales_as_they_were()
    {
        var (_, user) = await ShopAsync();
        var sale = Id((await Sell(user, "CASH", 1_000, Line("Mango", 1_000))).Expect(201));
        async Task<string> Refused(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => system.Db.App.ExecuteAsync(sql, new { sale }))).SqlState;
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Refused("update pay.sale set amount_minor = 1 where id = @sale"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Refused("update pay.sale_line set unit_minor = 1 where sale_id = @sale"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Refused("delete from pay.sale where id = @sale"));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, await Refused("insert into pay.sale_line (sale_id, line_no, name, unit_minor, quantity) values (@sale, 2, 'late', 1, 1)"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await Refused("insert into pay.sale (id, merchant_id, number, token, method, status, amount_minor, sold_by) select gen_random_uuid(), merchant_id, 999, 'aaaaaaaaaaaaaaaaaaaaaa', 'PROMPTPAY', 'OPEN', 5, 'x' from pay.sale where id = @sale"));
        Assert.Equal(0, await system.ScalarAsync("select coalesce(sum(violations), 0)::bigint from ops.verify_invariants()"));
    }
}
