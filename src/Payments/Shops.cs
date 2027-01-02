using Dapper;
using Pse.Ledger;
using Pse.Shared;

namespace Pse.Payments;

public sealed class ShopOptions
{
    /// <summary>People of a shop sign in with a name and a password. Off where merchants only use API keys.</summary>
    public bool Accounts { get; set; }
    /// <summary>Whoever opens an installation without any shop may open the first one.</summary>
    public bool Setup { get; set; }
    /// <summary>What that person has to know. Without it, the first stranger to come by would own the shop, so only a computer that nobody else can reach may leave it out.</summary>
    public string? SetupCode { get; set; }
    /// <summary>Anybody may open a shop here, as often as the next setting allows. For an installation that many shops share.</summary>
    public bool SignUp { get; set; }
    public int SignUpsPerHour { get; set; } = 20;
    /// <summary>What the photos and slips of one shop may take up. By default 2000, or 100 where anybody may open a shop: the disk belongs to all of them, and every backup holds it again.</summary>
    public int? PhotoMegabytes { get; set; }
    /// <summary>When a day of selling begins and ends.</summary>
    public string TimeZone { get; set; } = "Asia/Bangkok";
    /// <summary>A till that nobody touches for this long asks again who is there.</summary>
    public int IdleHours { get; set; } = 12;
    public int SessionDays { get; set; } = 30;
}

public static class ShopCategory
{
    // The same list is in migration 0013 and in web/src/api.ts.
    public static readonly string[] All = ["fruit", "noodles", "restaurant", "cafe", "bakery", "grocery", "books", "clothes", "flowers", "pharmacy", "beauty", "repair", "other"];
}

/// <param name="PromptpayQr">The text of a QR code for the counter, without an amount.</param>
/// <param name="Cards">Whether this installation can charge a card. Without a payment provider a shop takes cash and transfers.</param>
public sealed record ShopProfile(Guid Id, string Name, string Category, string? PromptpayId, string? PromptpayQr, string? Address, string? Phone, string? TaxId, string? ReceiptNote, int FeeBps, bool Cards, bool Accounts);
public sealed record ShopRequest(string Name, string Category, string? PromptpayId, string? Address, string? Phone, string? TaxId, string? ReceiptNote, string? YourPassword = null);
public sealed class Product { public Guid Id { get; init; } public string Name { get; init; } = ""; public long PriceMinor { get; init; } public string? Picture { get; init; } public int Position { get; init; } }
public sealed record ProductRequest(string Name, long PriceMinor, string? Picture = null);
public sealed record ProductOrderRequest(Guid[] Ids);
public sealed record Picture(string ContentType, byte[] Content);

/// <summary>What a shop says about itself, and what it sells.</summary>
public sealed class ShopService(Db db, ProviderOptions provider, ShopOptions options)
{
    public const int MaxProducts = 500;
    /// <summary>How long a slip stays with its sale. The console says the same number.</summary>
    public const int SlipDays = 90;

    public async Task<ShopProfile> ReadAsync(Guid merchantId, CancellationToken ct = default) =>
        await db.SingleOrDefaultAsync<(Guid Id, string Name, string Category, string? PromptPay, string? Address, string? Phone, string? TaxId, string? Note, int FeeBps)?>(
            "select id, name, category, promptpay_id, address, phone, tax_id, receipt_note, fee_bps from pay.merchant where id = @merchantId", new { merchantId }, ct) is { } m
            ? new ShopProfile(m.Id, m.Name, m.Category, m.PromptPay, CodeFor(m.PromptPay, null), m.Address, m.Phone, m.TaxId, m.Note, m.FeeBps, provider.Enabled, options.Accounts) : throw DomainException.NotFound("Shop");

    /// <summary>The text of a PromptPay code, or null if the shop has no number yet. Where payments are simulated, the code leads to an account that does not exist: a demo must not move real money.</summary>
    public string? CodeFor(string? promptPayId, long? amountMinor) => promptPayId is null ? null : PromptPay.Payload(provider is { Enabled: true, Sandbox: true } ? "0000000000" : promptPayId, amountMinor);

    /// <param name="confirmed">See <see cref="ShopAccounts.ConfirmAsync"/>. Needed to change where transfers go: with another number in it, every customer would pay somebody else.</param>
    public async Task<ShopProfile> ChangeAsync(Actor by, ShopRequest wanted, bool confirmed)
    {
        var merchantId = by.MerchantId!.Value;
        var (name, promptpay) = (NameOf(wanted.Name), PromptPayOf(wanted.PromptpayId));
        if (!ShopCategory.All.Contains(wanted.Category)) throw DomainException.Invalid("invalid_category", $"category must be one of: {string.Join(", ", ShopCategory.All)}.");
        var (address, phone, note) = (Text(wanted.Address, 300, "address"), Text(wanted.Phone, 40, "phone"), Text(wanted.ReceiptNote, 200, "receipt_note"));
        var tax = Text(wanted.TaxId, 20, "tax_id")?.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (tax is not null && (tax.Length != 13 || !tax.All(char.IsAsciiDigit))) throw DomainException.Invalid("invalid_tax_id", "tax_id has 13 digits.");
        await db.InTransactionAsync(async c =>
        {
            var old = await c.QuerySingleOrDefaultAsync<string>("select promptpay_id from pay.merchant where id = @merchantId for no key update", new { merchantId });
            if (old is not null && old != promptpay && !confirmed) throw ShopAccounts.NotConfirmed();
            await c.ExecuteAsync("""
                update pay.merchant set name = @name, category = @Category, promptpay_id = @promptpay, address = @address, phone = @phone, tax_id = @tax, receipt_note = @note where id = @merchantId
                """, new { merchantId, name, wanted.Category, promptpay, address, phone, tax, note });
            // Whoever changes where the money goes leaves a trace, without the number itself.
            await Audit.WriteAsync(c, by, old == promptpay ? "shop.change" : "shop.promptpay", $"merchant:{merchantId}", merchantId, details: old == promptpay ? null : new { old = PromptPay.Masked(old), now = PromptPay.Masked(promptpay) });
        });
        return await ReadAsync(merchantId);
    }

    public static string NameOf(string? name) => Text(name, 120, "name") ?? throw DomainException.Invalid("invalid_name", "name must be 1 to 120 characters.");
    public static string? PromptPayOf(string? typed) => string.IsNullOrWhiteSpace(typed) ? null
        : PromptPay.Normalize(typed) ?? throw DomainException.Invalid("invalid_promptpay", "A PromptPay ID is a mobile number with 10 digits, a citizen or tax ID with 13, or an e-wallet ID with 15.");
    internal static string? Text(string? value, int most, string field) => string.IsNullOrWhiteSpace(value) ? null
        : value.Trim() is var text && text.Length <= most && !text.Any(ch => char.IsControl(ch) && ch != '\n') ? text : throw DomainException.Invalid($"invalid_{field}", $"{field} is limited to {most} characters.");

    // ---- Products ----
    public Task<List<Product>> ProductsAsync(Guid merchantId, CancellationToken ct) =>
        db.QueryAsync<Product>("select id, name, price_minor, picture, position from pay.product where merchant_id = @merchantId and active order by position, id", new { merchantId }, ct);

    public Task<Product> SaveProductAsync(Actor by, Guid? id, ProductRequest wanted) => db.InTransactionAsync(async c =>
    {
        var merchantId = by.MerchantId!.Value;
        var name = Text(wanted.Name, 80, "name") ?? throw DomainException.Invalid("invalid_name", "name must be 1 to 80 characters.");
        if (wanted.PriceMinor is not (> 0 and <= PaymentService.MaxAmountMinor)) throw DomainException.Invalid("invalid_amount", $"price_minor must be an integer from 1 to {PaymentService.MaxAmountMinor}.");
        if (wanted.Picture is { } picture && !await IsPictureAsync(c, merchantId, picture)) throw DomainException.Invalid("invalid_picture", "picture must be art:<name>, or photo:<id> of a photo that this shop uploaded.");
        if (id is null)
        {
            // Waits for another new product of this shop, so that two of them do not both take the last place.
            await c.ExecuteAsync("select pg_advisory_xact_lock(727400, hashtext(@Shop))", new { Shop = merchantId.ToString() });
            if (await c.ExecuteScalarAsync<int>("select count(*)::int from pay.product where merchant_id = @merchantId and active", new { merchantId }) >= MaxProducts) throw DomainException.Conflict("too_many_products", $"A shop has at most {MaxProducts} products.");
            return await c.QuerySingleAsync<Product>("""
                insert into pay.product (id, merchant_id, name, price_minor, picture, position)
                select @New, @merchantId, @name, @PriceMinor, @Picture, coalesce(max(position), 0) + 1 from pay.product where merchant_id = @merchantId returning id, name, price_minor, picture, position
                """, new { New = Guid.CreateVersion7(), merchantId, name, wanted.PriceMinor, wanted.Picture });
        }
        return await c.QuerySingleOrDefaultAsync<Product>("""
            update pay.product set name = @name, price_minor = @PriceMinor, picture = @Picture, updated_at = clock_timestamp() where id = @id and merchant_id = @merchantId and active returning id, name, price_minor, picture, position
            """, new { id, merchantId, name, wanted.PriceMinor, wanted.Picture }) ?? throw DomainException.NotFound("Product");
    });

    /// <summary>Off the menu, but still on the receipts it is on.</summary>
    public async Task RemoveProductAsync(Actor by, Guid id)
    {
        if (await db.ExecuteAsync("update pay.product set active = false, updated_at = clock_timestamp() where id = @id and merchant_id = @MerchantId and active", new { id, by.MerchantId }) == 0) throw DomainException.NotFound("Product");
    }

    public Task OrderProductsAsync(Actor by, Guid[] ids) => db.ExecuteAsync("""
        update pay.product p set position = o.place from unnest(@ids) with ordinality as o(id, place) where p.id = o.id and p.merchant_id = @MerchantId
        """, new { ids, by.MerchantId });

    private static async Task<bool> IsPictureAsync(Npgsql.NpgsqlConnection c, Guid merchantId, string picture) => picture.Split(':') switch
    {
        ["art", { Length: > 0 and <= 40 } name] => name.All(ch => ch is '-' or (>= 'a' and <= 'z')),
        ["photo", var id] => Guid.TryParse(id, out var photo) && photo.ToString() == id && await c.ExecuteScalarAsync<bool>("select exists (select 1 from pay.picture where id = @photo and merchant_id = @merchantId and sale_id is null)", new { photo, merchantId }),
        _ => false,
    };

    // ---- Photos ----
    public async Task<Guid> AddPhotoAsync(Actor by, byte[] content)
    {
        var id = Guid.NewGuid(); // Random and not in order: the address of a photo must not lead to the next one.
        var type = TypeOf(content);
        await db.InTransactionAsync(async c =>
        {
            await RequireRoomAsync(c, options, by.MerchantId!.Value, content.Length);
            await c.ExecuteAsync("insert into pay.picture (id, merchant_id, content_type, content, created_by) values (@id, @MerchantId, @type, @content, @Name)", new { id, by.MerchantId, type, content, by.Name });
        });
        return id;
    }

    internal static async Task RequireRoomAsync(Npgsql.NpgsqlConnection c, ShopOptions options, Guid merchantId, int more)
    {
        // One upload of a shop after the other, or many at once would all see the same room.
        await c.ExecuteAsync("select pg_advisory_xact_lock(727600, hashtext(@Shop))", new { Shop = merchantId.ToString() });
        var used = await c.ExecuteScalarAsync<long>("select coalesce(sum(length(content)), 0)::bigint from pay.picture where merchant_id = @merchantId", new { merchantId });
        if (used + more > (options.PhotoMegabytes ?? (options.SignUp ? 100 : 2000)) * 1_000_000L) throw DomainException.Conflict("too_many_photos", "This shop has no room for more photos.");
    }

    public Task<Picture?> PhotoAsync(Guid id, CancellationToken ct) => db.SingleOrDefaultAsync<Picture>("select content_type, content from pay.picture where id = @id and sale_id is null", new { id }, ct);

    /// <summary>Decided by what is in the file and not by what it is called. A drawing with scripts in it (SVG) is none of these.</summary>
    internal static string TypeOf(byte[] content)
    {
        if (content.Length is 0 or > 600_000) throw DomainException.Invalid("invalid_photo", "A photo has at most 600 KB.");
        ReadOnlySpan<byte> b = content;
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (b.Length > 12 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8)) return "image/webp";
        throw DomainException.Invalid("invalid_photo", "Send a photo as JPEG, PNG or WebP.");
    }
}
