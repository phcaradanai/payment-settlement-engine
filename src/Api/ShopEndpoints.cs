using System.Text;
using Microsoft.AspNetCore.Mvc;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

/// <param name="Promptpay">The text of the QR code that the customer scans. Only while the transfer is still expected.</param>
/// <param name="Payment">For a card: the payment behind the sale, with every step at the provider.</param>
public sealed record SaleDetail(Sale Sale, IReadOnlyList<SaleLine> Lines, IReadOnlyList<SaleRefund> Refunds, string? Promptpay, PaymentDetail? Payment);
public sealed record ReceiptShop(string Name, string Category, string? Address, string? Phone, string? TaxId, string? Note);
public sealed record ReceiptRefund(long AmountMinor, string Status, DateTime CreatedAt);
/// <param name="CanPay">The customer can pay by card on this very page.</param>
/// <param name="Simulated">No real money: the provider behind this installation is a simulator.</param>
public sealed record Receipt(ReceiptShop Shop, int Number, string Method, string State, long AmountMinor, long DiscountMinor, long PaidMinor, long RefundedMinor, long? CashReceivedMinor, string? Note,
    DateTime CreatedAt, DateTime? PaidAt, IReadOnlyList<SaleLine> Lines, IReadOnlyList<ReceiptRefund> Refunds, string? Promptpay, bool CanPay, bool Simulated);
public sealed record DrawerNow(Drawer? Drawer);
public sealed record PhotoAdded(Guid Id, string Picture);
public sealed class ShopPayout
{
    public Guid Id { get; init; } public string Status { get; init; } = ""; public int ItemCount { get; init; } public long AmountMinor { get; init; } public long RecoveredMinor { get; init; }
    public string? ProviderRef { get; init; } public DateTime CreatedAt { get; init; } public DateTime? CompletedAt { get; init; }
}
/// <param name="PayableMinor">What the platform still owes the shop for card payments.</param>
/// <param name="OwedMinor">What the shop owes the platform, for refunds of money it already had.</param>
public sealed record ShopMoney(long PayableMinor, long OwedMinor, IReadOnlyList<ShopPayout> Payouts);

public static class ShopEndpoints
{
    /// <summary>Beside the one for staff. Without the __Host- prefix, because a shop on its own computer has no https and browsers would refuse it.</summary>
    public const string Cookie = "pse-shop";
    private const int MaxPhoto = 600_000;
    private static readonly string[] Shop = [Roles.Merchant, Roles.Cashier];

    public static void Map(WebApplication app)
    {
        MapAccess(app);
        var shop = app.MapGroup("/v1/shop");

        // ---- The shop and what it sells ----
        var self = shop.MapGroup("").WithTags("Shop");
        self.MapGet("/", (HttpContext h, ShopService s, CancellationToken ct) => s.ReadAsync(Mine(h), ct)).Roles(Shop).WithSummary("Read what the shop says about itself");
        self.MapPut("/", async (ShopRequest body, HttpContext h, ShopService s, ShopAccounts a) => await s.ChangeAsync(h.Actor(), body, await a.ConfirmAsync(OwnToken(h), body.YourPassword, From(h)))).Roles(Roles.Merchant).ProducesProblem(403).ProducesProblem(422).ProducesProblem(429).WithSummary("Change it").WithDescription("Also where transfers go: promptpay_id is the shop's own account. To change that once it is set, a session needs your_password.");
        self.MapGet("/products", (HttpContext h, ShopService s, CancellationToken ct) => s.ProductsAsync(Mine(h), ct)).Roles(Shop).WithSummary("List what the shop sells");
        self.MapPost("/products", async (ProductRequest body, HttpContext h, ShopService s) => Results.Json(await s.SaveProductAsync(h.Actor(), null, body), statusCode: 201)).Roles(Roles.Merchant).Produces<Product>(201).ProducesProblem(422).WithSummary("Add a product");
        self.MapPut("/products/{id:guid}", (Guid id, ProductRequest body, HttpContext h, ShopService s) => s.SaveProductAsync(h.Actor(), id, body)).Roles(Roles.Merchant).ProducesProblem(404).ProducesProblem(422).WithSummary("Change a product").WithDescription("Receipts keep the name and the price of the day they were written.");
        self.MapDelete("/products/{id:guid}", async (Guid id, HttpContext h, ShopService s) => { await s.RemoveProductAsync(h.Actor(), id); return Results.NoContent(); }).Roles(Roles.Merchant).Produces(204).ProducesProblem(404).WithSummary("Stop selling a product");
        self.MapPut("/products/order", async (ProductOrderRequest body, HttpContext h, ShopService s) => { await s.OrderProductsAsync(h.Actor(), body.Ids); return Results.NoContent(); }).Roles(Roles.Merchant).Produces(204).WithSummary("Put the products in this order");
        self.MapPost("/photos", async (HttpContext h, ShopService s) => { var id = await s.AddPhotoAsync(h.Actor(), await BodyAsync(h.Request, MaxPhoto)); return Results.Json(new PhotoAdded(id, $"photo:{id}"), statusCode: 201); })
            .Roles(Roles.Merchant).Accepts<IFormFile>("image/jpeg", "image/png", "image/webp").Produces<PhotoAdded>(201).ProducesProblem(422).WithSummary("Upload a photo of a product").WithDescription("The file itself is the body: JPEG, PNG or WebP, at most 600 KB. Anybody who knows its address can see it.");
        app.MapGet("/v1/photos/{id:guid}", async (Guid id, HttpContext h, ShopService s, CancellationToken ct) =>
        {
            var photo = await s.PhotoAsync(id, ct) ?? throw DomainException.NotFound("Photo");
            h.Response.Headers.CacheControl = "public, max-age=31536000, immutable"; // A new photo gets a new address.
            return Results.Bytes(photo.Content, photo.ContentType);
        }).Open().WithTags("Shop").Produces(200).ProducesProblem(404).WithSummary("Read a photo of a product");

        // ---- Selling ----
        var sales = shop.MapGroup("/sales").WithTags("Sales");
        sales.MapGet("/", async (string? state, string? search, Guid? before, int? limit, HttpContext h, SaleService s, CancellationToken ct) =>
        {
            var size = Math.Clamp(limit ?? 50, 1, 200);
            var rows = await s.ListAsync(Mine(h), state, search, before, size, ct);
            return new Page<Sale>(rows, rows.Count == size ? rows[^1].Id : null);
        }).Roles(Shop).WithSummary("List sales, newest first").WithDescription("search finds part of what was sold, or a receipt number. Payments that the shop's own server made are in the list as well.");
        sales.MapPost("/", async (CreateSaleRequest body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, SaleService s, Db db, CancellationToken ct) =>
        {
            var (id, replayed) = await s.CreateAsync(h.Actor(), MerchantEndpoints.Key(key), body);
            if (replayed) h.Response.Headers["Idempotent-Replayed"] = "true";
            return Results.Json(await ReadAsync(h, id, ct), statusCode: 201);
        }).Roles(Shop).Produces<SaleDetail>(201).ProducesProblem(409).ProducesProblem(422).WithSummary("Sell something")
          .WithDescription("Cash is paid at once. A PromptPay transfer stays OPEN until the shop has seen it in its bank. A card is charged, held, or paid by the customer from a link (collect). A sale whose card was refused is there too, with state FAILED.");
        sales.MapGet("/{id:guid}", (Guid id, HttpContext h, CancellationToken ct) => ReadAsync(h, id, ct)).Roles(Shop).ProducesProblem(404).WithSummary("Read a sale with its lines, refunds and payment");
        sales.MapPost("/{id:guid}/confirm", async (Guid id, HttpContext h, SaleService s, CancellationToken ct) => { await s.ConfirmAsync(h.Actor(), id); return await ReadAsync(h, id, ct); }).Roles(Shop).ProducesProblem(404).ProducesProblem(409).WithSummary("The transfer has arrived").WithDescription("The money went to the shop's own bank. Only the shop can see that.");
        sales.MapPost("/{id:guid}/charge", async (Guid id, HttpContext h, SaleService s, CancellationToken ct) => { await s.ChargeAsync(h.Actor(), id, capture: true); return await ReadAsync(h, id, ct); }).Roles(Shop).ProducesProblem(404).ProducesProblem(409).WithSummary("Take the money of a card sale").WithDescription("Charges what is held, or goes on where a charge stopped. Repeating it never charges twice.");
        sales.MapPost("/{id:guid}/cancel", async (Guid id, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, SaleService s, CancellationToken ct) => { await s.CancelAsync(h.Actor(), id, MerchantEndpoints.Key(key)); return await ReadAsync(h, id, ct); }).Roles(Shop).ProducesProblem(404).ProducesProblem(409).WithSummary("Cancel a sale that is not paid");
        sales.MapPost("/{id:guid}/refunds", async (Guid id, SaleRefundRequest? body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, SaleService s, CancellationToken ct) => { await s.RefundAsync(h.Actor(), id, MerchantEndpoints.Key(key), body ?? new()); return await ReadAsync(h, id, ct); })
            .Roles(Roles.Merchant).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422).WithSummary("Give money back").WithDescription("A card is refunded by the provider. For cash and transfers the shop hands the money back itself, and this writes it down. from_drawer says whether it came out of the cash drawer.");
        sales.MapPost("/{id:guid}/receipt", async (Guid id, HttpContext h, SaleService s, CancellationToken ct) => { await s.WriteReceiptAsync(h.Actor(), id); return await ReadAsync(h, id, ct); }).Roles(Shop).ProducesProblem(404).WithSummary("Write a receipt for a payment that the shop's own server made");
        sales.MapPut("/{id:guid}/slip", async (Guid id, HttpContext h, SaleService s) => { await s.AttachSlipAsync(h.Actor(), id, await BodyAsync(h.Request, MaxPhoto)); return Results.NoContent(); })
            .Roles(Shop).Accepts<IFormFile>("image/jpeg", "image/png", "image/webp").Produces(204).ProducesProblem(409).ProducesProblem(422).WithSummary("Keep a photo of the transfer slip with the sale").WithDescription("Only the shop can see it.");
        sales.MapGet("/{id:guid}/slip", async (Guid id, HttpContext h, SaleService s, CancellationToken ct) => await s.SlipAsync(Mine(h), id, ct) is { } slip ? Results.Bytes(slip.Content, slip.ContentType) : throw DomainException.NotFound("Slip")).Roles(Shop).Produces(200).ProducesProblem(404).WithSummary("Read the slip");

        // ---- The cash drawer ----
        var drawer = shop.MapGroup("/drawer").WithTags("Cash drawer").Roles(Shop);
        drawer.MapGet("/", async (HttpContext h, DrawerService d, CancellationToken ct) => new DrawerNow(await d.CurrentAsync(h.Actor(), ct))).WithSummary("Read the drawer that is open now").WithDescription("A cashier does not see what should be in it before it is counted.");
        drawer.MapPost("/open", (OpenDrawerRequest body, HttpContext h, DrawerService d) => d.OpenAsync(h.Actor(), body)).ProducesProblem(409).ProducesProblem(422).WithSummary("Start a shift with this much change");
        drawer.MapPost("/moves", (DrawerMoveRequest body, [FromHeader(Name = "Idempotency-Key")] string? key, HttpContext h, DrawerService d) => d.MoveAsync(h.Actor(), MerchantEndpoints.Key(key), body)).ProducesProblem(409).ProducesProblem(422).WithSummary("Put cash in or take it out for something that is not a sale").WithDescription("The owner sees each of them with its note and who wrote it, also after the shift is closed.");
        drawer.MapPost("/close", (CloseDrawerRequest body, HttpContext h, DrawerService d) => d.CloseAsync(h.Actor(), body)).ProducesProblem(409).ProducesProblem(422).WithSummary("Close the shift with what was counted");
        shop.MapGet("/drawer/history", (HttpContext h, DrawerService d, CancellationToken ct) => d.HistoryAsync(Mine(h), ct)).Roles(Roles.Merchant).WithTags("Cash drawer").WithSummary("List closed shifts with their differences");

        // ---- Money ----
        shop.MapGet("/summary", (DateOnly? from, DateOnly? to, HttpContext h, ShopReport r, CancellationToken ct) => r.ReadAsync(Mine(h), from, to, ct)).Roles(Roles.Merchant).WithTags("Sales").ProducesProblem(422).WithSummary("What the shop took in, day by day").WithDescription("Days begin and end in the time zone of the shop. Without from and to: today.");
        shop.MapGet("/sales/export", async (DateOnly? from, DateOnly? to, HttpContext h, ShopReport r, CancellationToken ct) => Results.File(Encoding.UTF8.GetBytes(await r.CsvAsync(Mine(h), from, to, ct)), "text/csv; charset=utf-8", "sales.csv")).Roles(Roles.Merchant).WithTags("Sales").Produces(200).ProducesProblem(422).WithSummary("The paid sales of these days as a CSV file");
        shop.MapGet("/money", async (HttpContext h, Db db, CancellationToken ct) =>
        {
            var (payable, owed) = await db.SingleOrDefaultAsync<(long, long)>("""
                select coalesce(sum(b.balance_minor) filter (where a.type = 'MERCHANT_PAYABLE'), 0)::bigint, coalesce(sum(b.balance_minor) filter (where a.type = 'MERCHANT_RECEIVABLE'), 0)::bigint
                from ledger.account a join ledger.account_balance b on b.account_id = a.id where a.merchant_id = @Id
                """, new { Id = Mine(h) }, ct);
            return new ShopMoney(payable, owed, await db.QueryAsync<ShopPayout>("select id, status, item_count, amount_minor, recovered_minor, provider_ref, created_at, completed_at from settle.batch where merchant_id = @Id and status <> 'CANCELLED' order by created_at desc limit 50", new { Id = Mine(h) }, ct));
        }).Roles(Roles.Merchant).WithTags("Sales").WithSummary("What the platform owes the shop for card payments, and its payouts");

        // ---- The customer's side ----
        var receipts = app.MapGroup("/v1/receipts").WithTags("Receipts");
        receipts.MapGet("/{token}", async (string token, SaleService s, ShopService shops, ProviderOptions provider, CancellationToken ct) => await ReceiptAsync(token, s, shops, provider, ct)).Open().ProducesProblem(404).WithSummary("Read a receipt, or the bill before it is paid").WithDescription("Whoever has the address may read it. It holds nothing about the customer.");
        receipts.MapPost("/{token}/pay", async (string token, HttpContext h, SaleService s, ShopService shops, ProviderOptions provider, CancellationToken ct) => { await s.PayByLinkAsync(token, h.TraceIdentifier); return await ReceiptAsync(token, s, shops, provider, ct); }).Open().ProducesProblem(404).ProducesProblem(409).WithSummary("Pay a bill with the simulated card");
    }

    private static void MapAccess(WebApplication app)
    {
        app.MapPost("/v1/setup", async (SetupRequest body, HttpContext h, ShopAccounts accounts) => { RequireOwnPage(h); SignIn(h, await accounts.SetUpAsync(body, h.TraceIdentifier)); return Results.NoContent(); })
            .Open().WithTags("Access").Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422).ProducesProblem(429).ForStrangers().WithSummary("Open a shop").WithDescription("The first one where Shop:Setup is on, with the code if there is a Shop:SetupCode, and any number where Shop:SignUp is. Signs its owner in.");
        app.MapPost("/v1/session/shop", async (SignInRequest body, HttpContext h, ShopAccounts accounts) => { RequireOwnPage(h); SignIn(h, await accounts.SignInAsync(body, From(h), h.TraceIdentifier)); return Results.NoContent(); })
            .Open().WithTags("Access").Produces(204).ProducesProblem(401).ProducesProblem(404).ProducesProblem(429).ForStrangers().WithSummary("Sign in with a name and a password").WithDescription("For people of a shop, where Shop:Accounts is on. Sets a session cookie.");
        // Somebody who only found a till open must not leave with an account of their own. So whatever touches a merchant needs your_password.
        var people = app.MapGroup("/v1/shop/people").WithTags("Access").Roles(Roles.Merchant);
        people.MapGet("/", (HttpContext h, ShopAccounts a, CancellationToken ct) => a.ListAsync(Mine(h), h.Request.Cookies[Cookie], ct)).WithSummary("List who may sign in to this shop");
        people.MapPost("/", async (PersonRequest body, HttpContext h, ShopAccounts a) => Results.Json(await a.AddAsync(h.Actor(), body, await a.ConfirmAsync(OwnToken(h), body.YourPassword, From(h))), statusCode: 201)).Produces<ShopPerson>(201).ProducesProblem(403).ProducesProblem(409).ProducesProblem(422).ProducesProblem(429).WithSummary("Let somebody sign in").WithDescription("A cashier sells and sees sales. A merchant does everything, and to add one, a session needs your_password.");
        people.MapPost("/{id:guid}/password", async (Guid id, PasswordRequest body, HttpContext h, ShopAccounts a) => { await a.SetPasswordAsync(h.Actor(), id, body.Password, OwnToken(h), await a.ConfirmAsync(OwnToken(h), body.YourPassword, From(h))); return Results.NoContent(); }).Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(422).ProducesProblem(429).WithSummary("Give somebody a new password").WithDescription("Signs them out everywhere. For yourself and for any other merchant, a session needs your_password.");
        people.MapPost("/{id:guid}/disable", async (Guid id, HttpContext h, ShopAccounts a) => { await a.SetDisabledAsync(h.Actor(), id, true, confirmed: true); return Results.NoContent(); }).Produces(204).ProducesProblem(404).ProducesProblem(409).WithSummary("Lock somebody out at once");
        people.MapPost("/{id:guid}/enable", async (Guid id, EnableRequest? body, HttpContext h, ShopAccounts a) => { await a.SetDisabledAsync(h.Actor(), id, false, await a.ConfirmAsync(OwnToken(h), body?.YourPassword, From(h))); return Results.NoContent(); }).Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(429).WithSummary("Let somebody sign in again").WithDescription("For a merchant, a session needs your_password.");
    }

    public static CookieOptions CookieFor(HttpContext h) => new() { HttpOnly = true, Secure = h.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true };
    private static void SignIn(HttpContext h, string token)
    {
        var options = CookieFor(h);
        options.MaxAge = TimeSpan.FromDays(h.RequestServices.GetRequiredService<ShopOptions>().SessionDays); // A till is switched off every night and must not ask every morning.
        h.Response.Cookies.Append(Cookie, token, options);
    }
    /// <summary>Otherwise another site could sign a visitor in to an account of its own, and the visitor would type sales into it.</summary>
    private static void RequireOwnPage(HttpContext h)
    {
        if (!StaffSignIn.IsFromOwnPage(h.Request)) throw new DomainException(403, "cross_site_request", "Sign in from a page of this console.");
    }

    /// <summary>The session that asks, or null if it was a key. A request with a key is judged by the key alone.</summary>
    internal static string? OwnToken(HttpContext h) => h.Request.Headers.Authorization.Count == 0 ? h.Request.Cookies[Cookie] : null;
    internal static string From(HttpContext h) => RateLimits.NameOf(h.Connection.RemoteIpAddress);
    /// <summary>Anybody may ask, and each answer costs us a slow password check. So: few times a minute, and nothing large.</summary>
    private static RouteHandlerBuilder ForStrangers(this RouteHandlerBuilder b) => b.RequireRateLimiting(RateLimits.SignIn).WithMetadata(new RequestSizeLimitAttribute(16 * 1024)).ProducesProblem(413);

    private static Guid Mine(HttpContext h) => h.Actor().MerchantId!.Value;

    private static async Task<SaleDetail> ReadAsync(HttpContext h, Guid id, CancellationToken ct)
    {
        var (sales, shops, db) = (h.RequestServices.GetRequiredService<SaleService>(), h.RequestServices.GetRequiredService<ShopService>(), h.RequestServices.GetRequiredService<Db>());
        if (await sales.ReadAsync(Mine(h), id, ct) is not { } sale)
        {
            if (await db.SingleOrDefaultAsync<bool>("select exists (select 1 from pay.sale where id = @id) or exists (select 1 from pay.payment_intent where id = @id)", new { id }, ct))
                await h.RequestServices.GetRequiredService<AccessService>().DenyAsync(h.Actor(), "auth.cross_tenant", $"sale:{id}", "belongs to another merchant");
            throw DomainException.NotFound("Sale");
        }
        return new SaleDetail(sale, await sales.LinesOfAsync(sale, ct), await sales.RefundsOfAsync(id, ct), await QrAsync(sale, shops, ct), sale.Method == SaleMethod.Card ? await MerchantEndpoints.ReadAsync(db, id, ct) : null);
    }

    private static async Task<string?> QrAsync(Sale sale, ShopService shops, CancellationToken ct) => sale is { Method: SaleMethod.PromptPay, State: SaleState.Open } ? shops.CodeFor((await shops.ReadAsync(sale.MerchantId, ct)).PromptpayId, sale.AmountMinor) : null;

    private static async Task<Receipt> ReceiptAsync(string token, SaleService sales, ShopService shops, ProviderOptions provider, CancellationToken ct)
    {
        var (id, merchantId) = await sales.FindAsync(token, ct);
        var sale = (id == Guid.Empty ? null : await sales.ReadAsync(merchantId, id, ct)) ?? throw DomainException.NotFound("Receipt");
        var shop = await shops.ReadAsync(merchantId, ct);
        return new Receipt(new ReceiptShop(shop.Name, shop.Category, shop.Address, shop.Phone, shop.TaxId, shop.ReceiptNote), sale.Number!.Value, sale.Method, sale.State, sale.AmountMinor, sale.DiscountMinor, sale.PaidMinor, sale.RefundedMinor, sale.CashReceivedMinor, sale.Note,
            sale.CreatedAt, sale.PaidAt, await sales.LinesOfAsync(sale, ct), [.. (await sales.RefundsOfAsync(id, ct)).Where(r => r.Status != "FAILED").Select(r => new ReceiptRefund(r.AmountMinor, r.Status, r.CreatedAt))],
            await QrAsync(sale, shops, ct), provider is { Enabled: true, Sandbox: true } && sale is { Method: SaleMethod.Card, Collect: Collect.Link, State: SaleState.Open }, provider is { Enabled: true, Sandbox: true });
    }

    internal static async Task<byte[]> BodyAsync(HttpRequest request, int limit)
    {
        var tooLarge = new DomainException(413, "too_large", $"At most {limit / 1000} KB.");
        if (request.ContentLength > limit) throw tooLarge;
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        for (int n; (n = await request.Body.ReadAsync(chunk, request.HttpContext.RequestAborted)) > 0;)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > limit) throw tooLarge;
        }
        return buffer.ToArray();
    }
}
