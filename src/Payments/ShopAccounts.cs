using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;
using Pse.Shared;

namespace Pse.Payments;

public sealed record SignInRequest(string Login, string Password);
public sealed record SetupRequest(string ShopName, string Category, string OwnerName, string Login, string Password, string? PromptpayId = null, string? Code = null);
/// <param name="YourPassword">The password of whoever asks. Needed for a person who may do everything.</param>
public sealed record PersonRequest(string Name, string Login, string Password, string Role, string? YourPassword = null);
/// <param name="YourPassword">The password of whoever asks, until now. Needed for one's own account and for anybody else who may do everything.</param>
public sealed record PasswordRequest(string Password, string? YourPassword = null);
public sealed record EnableRequest(string? YourPassword = null);
public sealed class ShopPerson
{
    public Guid Id { get; init; }
    public string Login { get; init; } = "";
    public string Name { get; init; } = "";
    public string Role { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime? DisabledAt { get; init; }
    /// <summary>The account this session belongs to.</summary>
    public bool IsYou { get; init; }
}

/// <summary>
/// People of a shop, who sign in with a name and a password. The browser gets 256 random bits in a cookie, like staff do, and we keep their hash.
/// Staff of a platform never come this way: they decide about other people's money and have company accounts (ADR 0009).
/// </summary>
public sealed class ShopAccounts(Db db, ShopOptions options, AccessService access)
{
    private const int Iterations = 600_000;
    /// <summary>Checking a password is slow on purpose. No more than this many at once, or strangers could keep the whole computer busy with it.</summary>
    private readonly SemaphoreSlim checks = new(4);
    private static readonly string Nobody = HashPassword("nobody has this password");

    /// <param name="address">Where the request comes from, as <c>RateLimits.NameOf</c> writes it.</param>
    /// <returns>The token for the browser.</returns>
    public async Task<string> SignInAsync(SignInRequest request, string address, string? requestId)
    {
        if (!options.Accounts) throw DomainException.NotFound("Sign-in with a password");
        var login = (request.Login ?? "").Trim().ToLowerInvariant();
        var user = await db.SingleOrDefaultAsync<(Guid Id, Guid MerchantId, string Name, string Role, string? Hash)>("""
            select u.id, u.merchant_id, u.name, u.role, u.password_hash from pay.shop_user u join pay.merchant m on m.id = u.merchant_id
            where u.login = @login and u.disabled_at is null and m.active
            """, new { login });
        var right = await IsPasswordAsync(login, user.Hash, address, request.Password);
        var actor = new Actor(user.Name ?? login, user.Role ?? "none", user.Id == Guid.Empty ? null : user.MerchantId, requestId);
        if (!right)
        {
            // Only for names that exist. What strangers make up would fill the audit trail, which is never deleted.
            if (user.Id != Guid.Empty) await access.DenyAsync(actor, "shop.sign_in", $"shop_user:{user.Id}", "wrong password");
            throw new DomainException(401, "wrong_password", "The name or the password is wrong.");
        }
        return await db.InTransactionAsync(async c =>
        {
            await Audit.WriteAsync(c, actor, "shop.sign_in", $"shop_user:{user.Id}", user.MerchantId);
            return await OpenAsync(c, user.Id);
        });
    }

    /// <summary>
    /// Five tries for a name from one address, then a minute of waiting, then two, and never more than a quarter of an hour. Somewhere else the name still works.
    /// An unknown name is answered in the same way and takes as long, so nobody learns which names exist.
    /// </summary>
    /// <param name="hash">What is stored for this name, or null if nobody has it.</param>
    private async Task<bool> IsPasswordAsync(string login, string? hash, string address, string? password)
    {
        // Nobody can have a name of another form, so it is not worth a row in the database.
        var counts = IsLogin(login);
        var from = new { login, address };
        if (counts && await db.SingleOrDefaultAsync<bool>("select locked_until > now() from pay.sign_in_failure where login = @login and address = @address and locked_until is not null", from))
            throw new DomainException(429, "too_many_tries", "Too many wrong passwords. Wait a few minutes and try again.");
        if (await CheckAsync(password ?? "", hash ?? Nobody) && hash is not null)
        {
            await db.ExecuteAsync("delete from pay.sign_in_failure where login = @login and address = @address", from);
            return true;
        }
        if (counts) await db.ExecuteAsync("""
            insert into pay.sign_in_failure as f (login, address) values (@login, @address) on conflict (login, address) do update set failures = f.failures + 1, last_at = now(),
                locked_until = case when f.failures + 1 >= 5 then now() + least(interval '15 minutes', interval '1 minute' * power(2, least(f.failures + 1 - 5, 10))) end
            """, from);
        return false;
    }

    /// <summary>
    /// Whoever sits down at a till that somebody left open is signed in, but does not know the password. So it is asked for again before anything that would hand over the shop or its money.
    /// </summary>
    /// <param name="ownToken">The session that asks. Null for a key of the API, which has no password and whose holder needs none of this.</param>
    /// <returns>Whether the password was given. Throws if it is wrong.</returns>
    public async Task<bool> ConfirmAsync(string? ownToken, string? password, string address)
    {
        if (ownToken is null) return true;
        if (string.IsNullOrEmpty(password)) return false;
        var own = await db.SingleOrDefaultAsync<(string? Login, string? Hash)>("select u.login, u.password_hash from pay.shop_session s join pay.shop_user u on u.id = s.user_id where s.token_hash = @Hash", new { Hash = Hash(ownToken) });
        return own.Login is not null && await IsPasswordAsync(own.Login, own.Hash, address, password) ? true : throw new DomainException(403, "wrong_own_password", "This is not your own password.");
    }
    public static DomainException NotConfirmed() => new(403, "own_password_needed", "Enter your own password as well (your_password).");

    /// <summary>A new shop together with the person who runs it: the very first of an installation, or any where shops may sign up by themselves.</summary>
    public async Task<string> SetUpAsync(SetupRequest request, string? requestId)
    {
        if (!options.Setup && !options.SignUp) throw DomainException.NotFound("Setup");
        if (!options.SignUp && options.SetupCode is { Length: > 0 } code && !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(code)), SHA256.HashData(Encoding.UTF8.GetBytes(request.Code ?? ""))))
            throw new DomainException(403, "wrong_code", "This address needs the code that the installation has shown.");
        var (shop, promptpay) = (ShopService.NameOf(request.ShopName), ShopService.PromptPayOf(request.PromptpayId));
        var person = Require(new PersonRequest(request.OwnerName, request.Login, request.Password, Roles.Merchant));
        var hash = await SlowAsync(() => HashPassword(request.Password));
        return await LoginTakenAsync(() => db.InTransactionAsync(async c =>
        {
            await c.ExecuteAsync("select pg_advisory_xact_lock(727500)"); // Two browsers must not both be the first.
            var (shops, new_) = await c.QuerySingleAsync<(bool, int)>("select exists (select 1 from pay.merchant), (select count(*)::int from pay.merchant where created_at > now() - interval '1 hour')");
            if (shops && !options.SignUp) throw DomainException.Conflict("already_set_up", "This installation has a shop already. Sign in.");
            if (shops && new_ >= options.SignUpsPerHour) throw new DomainException(429, "too_many_shops", "Many shops were opened within the last hour. Try again later.");
            var merchantId = await AccessService.InsertMerchantAsync(c, new Actor(person.Name, Roles.Merchant, null, requestId), Guid.CreateVersion7(), shop, request.Category, feeBps: 0, webhookUrl: null, receivableLimitMinor: 0);
            await c.ExecuteAsync("update pay.merchant set promptpay_id = @promptpay where id = @merchantId", new { merchantId, promptpay });
            var id = await InsertAsync(c, new Actor(person.Name, Roles.Merchant, merchantId, requestId), person, hash);
            return await OpenAsync(c, id);
        }));
    }

    private static async Task<T> LoginTakenAsync<T>(Func<Task<T>> work)
    {
        try { return await work(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw DomainException.Conflict("login_taken", "Somebody already signs in with this name. Choose another one."); }
    }

    public async Task<bool> NeedsSetupAsync(CancellationToken ct) => options.Setup && !await db.SingleOrDefaultAsync<bool>("select exists (select 1 from pay.merchant)", ct: ct);

    /// <param name="byPerson">Whether somebody did something. News that a page fetches by itself does not keep a session open.</param>
    public async Task<Actor?> AuthenticateAsync(string token, bool byPerson, string? requestId, CancellationToken ct)
    {
        if (token.Length != 64) return null;
        var row = await db.SingleOrDefaultAsync<(Guid Id, string Name, string Role, Guid MerchantId, bool Touch)>("""
            select s.id, u.name, u.role, u.merchant_id, s.last_seen_at < now() - interval '1 minute' from pay.shop_session s join pay.shop_user u on u.id = s.user_id join pay.merchant m on m.id = u.merchant_id
            where s.token_hash = @Hash and s.ended_at is null and u.disabled_at is null and m.active and s.expires_at > now() and s.last_seen_at > now() - make_interval(hours => @IdleHours)
            """, new { Hash = Hash(token), options.IdleHours }, ct);
        if (row.Id == Guid.Empty) return null;
        if (row.Touch && byPerson) await db.ExecuteAsync("update pay.shop_session set last_seen_at = now() where id = @Id", new { row.Id }, ct);
        return new Actor(row.Name, row.Role, row.MerchantId, requestId);
    }

    public Task SignOutAsync(string token) => db.ExecuteAsync("update pay.shop_session set ended_at = now() where token_hash = @Hash and ended_at is null", new { Hash = Hash(token) });

    // ---- People ----
    public Task<List<ShopPerson>> ListAsync(Guid merchantId, string? ownToken, CancellationToken ct) => db.QueryAsync<ShopPerson>("""
        select u.id, u.login, u.name, u.role, u.created_at, u.disabled_at, exists (select 1 from pay.shop_session s where s.user_id = u.id and s.token_hash = @Hash) as is_you
        from pay.shop_user u where u.merchant_id = @merchantId order by u.created_at limit 200
        """, new { merchantId, Hash = ownToken is null ? null : Hash(ownToken) }, ct);

    /// <param name="confirmed">See <see cref="ConfirmAsync"/>.</param>
    public async Task<ShopPerson> AddAsync(Actor by, PersonRequest request, bool confirmed)
    {
        if (!options.Accounts) throw DomainException.NotFound("Sign-in with a password");
        var person = Require(request);
        if (person.Role == Roles.Merchant && !confirmed) throw NotConfirmed();
        var hash = await SlowAsync(() => HashPassword(request.Password));
        return await LoginTakenAsync(() => db.InTransactionAsync(async c =>
        {
            var id = await InsertAsync(c, by, person, hash);
            return await c.QuerySingleAsync<ShopPerson>("select id, login, name, role, created_at, disabled_at from pay.shop_user where id = @id", new { id });
        }));
    }

    /// <summary>Ends all sessions of this person, except the one that asks.</summary>
    /// <param name="ownToken">The session of whoever asks.</param>
    /// <param name="confirmed">See <see cref="ConfirmAsync"/>.</param>
    public async Task SetPasswordAsync(Actor by, Guid id, string? password, string? ownToken, bool confirmed)
    {
        var user = await db.SingleOrDefaultAsync<(Guid Id, string Login, string Role)>("select id, login, role from pay.shop_user where id = @id and merchant_id = @MerchantId", new { id, by.MerchantId });
        if (user.Id == Guid.Empty) throw DomainException.NotFound("Person");
        if (user.Role == Roles.Merchant && !confirmed) throw NotConfirmed();
        RequirePassword(password, user.Login);
        var hash = await SlowAsync(() => HashPassword(password!));
        await db.InTransactionAsync(async c =>
        {
            await c.ExecuteAsync("""
                update pay.shop_user set password_hash = @hash where id = @Id;
                delete from pay.sign_in_failure where login = @Login;
                update pay.shop_session set ended_at = now() where user_id = @Id and ended_at is null and token_hash is distinct from @Keep
                """, new { user.Id, user.Login, hash, Keep = ownToken is null ? null : Hash(ownToken) });
            await Audit.WriteAsync(c, by, "shop.password", $"shop_user:{user.Id}", by.MerchantId);
        });
    }

    /// <summary>For the owner who forgot it, run on the computer itself: whoever can do that owns the database anyway.</summary>
    /// <returns>The new password, or null if nobody has this name.</returns>
    public async Task<string?> ResetPasswordAsync(string login)
    {
        var password = string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 4)));
        var user = await db.SingleOrDefaultAsync<(Guid Id, Guid MerchantId)>("select id, merchant_id from pay.shop_user where login = @login", new { login = login.Trim().ToLowerInvariant() });
        if (user.Id == Guid.Empty) return null;
        await SetPasswordAsync(new Actor("system", Roles.Merchant, user.MerchantId), user.Id, password, null, confirmed: true);
        return password;
    }

    /// <param name="confirmed">Letting an owner in again needs it, see <see cref="ConfirmAsync"/>. Locking somebody out has to be quick.</param>
    public Task SetDisabledAsync(Actor by, Guid id, bool disabled, bool confirmed) => db.InTransactionAsync(async c =>
    {
        // Locks every person of the shop, so that two owners cannot lock each other out at the same moment and leave nobody.
        var people = (await c.QueryAsync<(Guid Id, string Role, DateTime? DisabledAt)>("select id, role, disabled_at from pay.shop_user where merchant_id = @MerchantId order by id for update", new { by.MerchantId })).AsList();
        if (people.All(p => p.Id != id)) throw DomainException.NotFound("Person");
        if (disabled && !people.Any(p => p.Id != id && p.Role == Roles.Merchant && p.DisabledAt is null)) throw DomainException.Conflict("last_owner", "Somebody has to stay who may run the shop.");
        if (!disabled && !confirmed && people.Any(p => p.Id == id && p.Role == Roles.Merchant)) throw NotConfirmed();
        await c.ExecuteAsync("update pay.shop_user set disabled_at = case when @disabled then coalesce(disabled_at, now()) end where id = @id", new { id, disabled });
        if (disabled) await c.ExecuteAsync("update pay.shop_session set ended_at = now() where user_id = @id and ended_at is null", new { id });
        await Audit.WriteAsync(c, by, disabled ? "shop.person_disable" : "shop.person_enable", $"shop_user:{id}", by.MerchantId);
    });

    private async Task<string> OpenAsync(NpgsqlConnection c, Guid userId)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await c.ExecuteAsync("insert into pay.shop_session (id, token_hash, user_id, expires_at) values (@Id, @Hash, @userId, now() + make_interval(days => @SessionDays))", new { Id = Guid.CreateVersion7(), Hash = Hash(token), userId, options.SessionDays });
        return token;
    }

    private static async Task<Guid> InsertAsync(NpgsqlConnection c, Actor by, PersonRequest person, string hash)
    {
        var id = Guid.CreateVersion7();
        await c.ExecuteAsync("insert into pay.shop_user (id, merchant_id, login, name, role, password_hash) values (@id, @MerchantId, @Login, @Name, @Role, @hash)", new { id, by.MerchantId, person.Login, person.Name, person.Role, hash });
        await Audit.WriteAsync(c, by, "shop.person_add", $"shop_user:{id}", by.MerchantId, details: new { person.Role });
        return id;
    }

    private static PersonRequest Require(PersonRequest p)
    {
        var name = ShopService.Text(p.Name, 60, "name") ?? throw DomainException.Invalid("invalid_name", "name must be 1 to 60 characters.");
        var login = (p.Login ?? "").Trim().ToLowerInvariant();
        if (!IsLogin(login))
            throw DomainException.Invalid("invalid_login", "login has 3 to 60 characters: letters a to z, digits, and . _ @ + -");
        if (p.Role is not (Roles.Merchant or Roles.Cashier)) throw DomainException.Invalid("invalid_role", "role must be merchant or cashier.");
        RequirePassword(p.Password, login);
        return p with { Name = name, Login = login };
    }

    private static bool IsLogin(string login) => login.Length is >= 3 and <= 60 && char.IsAsciiLetterOrDigit(login[0]) && login.All(ch => char.IsAsciiLetterOrDigit(ch) || "._@+-".Contains(ch, StringComparison.Ordinal));

    /// <summary>Long is what counts. Nobody is asked for a digit and a special character, which only leads to Password1!.</summary>
    private static void RequirePassword(string? password, string login)
    {
        if (password is not { Length: >= 10 and <= 200 } || password.Distinct().Count() < 5 || password.Contains(login, StringComparison.OrdinalIgnoreCase) || "01234567890123456789".Contains(password, StringComparison.Ordinal))
            throw DomainException.Invalid("weak_password", "A password has at least 10 characters, is not the sign-in name and not a simple row such as 1234567890.");
    }

    private Task<bool> CheckAsync(string password, string stored) => password.Length > 200 ? Task.FromResult(false) : SlowAsync(() => Matches(password, stored));

    private async Task<T> SlowAsync<T>(Func<T> work)
    {
        if (!await checks.WaitAsync(TimeSpan.FromSeconds(10))) throw new DomainException(429, "rate_limited", "Too many people are signing in at the moment. Try again.");
        try { return await Task.Run(work); }
        finally { checks.Release(); }
    }

    /// <summary>PBKDF2 with the count beside the hash, so that it can be raised later without breaking old passwords.</summary>
    internal static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return string.Create(CultureInfo.InvariantCulture, $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(password, salt, Iterations))}");
    }
    internal static bool Matches(string password, string stored) => stored.Split('$') is ["pbkdf2-sha256", var count, var salt, var hash]
        && CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(salt), int.Parse(count, CultureInfo.InvariantCulture)), Convert.FromBase64String(hash));
    private static byte[] Derive(string password, byte[] salt, int iterations) => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
