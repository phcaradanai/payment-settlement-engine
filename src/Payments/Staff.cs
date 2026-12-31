using System.Security.Cryptography;
using System.Text;
using Dapper;
using Pse.Shared;

namespace Pse.Payments;

public sealed class AccessOptions
{
    /// <summary>Lets operators, approvers and auditors use API keys. For the demo and for tests. Refused in Production, where they sign in as themselves.</summary>
    public bool StaffKeys { get; set; } = true;
    /// <summary>A staff session ends when the person has done nothing for this many minutes. A console that is only open does not count.</summary>
    public int IdleMinutes { get; set; } = 15;
    /// <summary>And after this many hours in any case. Someone who left the company keeps access for no longer than this, unless they are disabled here.</summary>
    public int SessionHours { get; set; } = 10;
}

/// <param name="IdToken">Handed back to the provider when the person signs out, so that it ends its own session without asking.</param>
public sealed record StaffIdentity(string Issuer, string Subject, string UserName, string Role, string? IdToken = null);

public sealed class StaffMember
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime LastSignInAt { get; init; }
    public DateTime? DisabledAt { get; init; }
    public int OpenSessions { get; init; }
}

/// <summary>
/// Sessions of staff who signed in with their company account. The browser holds 256 random bits and we hold their hash, like an API key.
/// Every request reads the row, so ending a session or disabling a person works at once.
/// </summary>
public sealed class StaffSessions(Db db, AccessOptions options)
{
    /// <returns>The token for the browser.</returns>
    public async Task<string> OpenAsync(StaffIdentity who, string? requestId)
    {
        var (token, refused) = await db.InTransactionAsync(async c =>
        {
            await c.ExecuteAsync("select pg_advisory_xact_lock(727300)"); // Two first sign-ins at the same moment must not both take a name.
            var staff = await c.QuerySingleOrDefaultAsync<(Guid Id, string Name, DateTime? DisabledAt)>("select id, name, disabled_at from pay.staff where issuer = @Issuer and subject = @Subject", who);
            if (staff.Id == Guid.Empty)
            {
                staff = (Guid.CreateVersion7(), who.UserName.Trim().ToLowerInvariant(), null);
                if (staff.Name.Length is 0 or > 120) staff.Name = "staff";
                // Another person who happens to have the same name must stay another person. Subjects are unique at their issuer.
                if (staff.Name is "system" or "staff" || await c.ExecuteScalarAsync<bool>("select exists (select 1 from pay.staff where name = @Name)", new { staff.Name }))
                    staff.Name += $" ({Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(who.Issuer + "\n" + who.Subject)))[..12]})";
                await c.ExecuteAsync("insert into pay.staff (id, issuer, subject, name) values (@Id, @Issuer, @Subject, @Name)", new { staff.Id, who.Issuer, who.Subject, staff.Name });
            }
            var actor = new Actor(staff.Name, who.Role, null, requestId);
            if (staff.DisabledAt is not null)
            {
                await Audit.WriteAsync(c, actor, "staff.sign_in", $"staff:{staff.Id}", outcome: "DENIED", reason: "disabled");
                return (null!, true);
            }
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            await c.ExecuteAsync("""
                update pay.staff set last_sign_in_at = now() where id = @StaffId;
                insert into pay.staff_session (id, token_hash, id_token, staff_id, role, expires_at) values (@SessionId, @Hash, @IdToken, @StaffId, @Role, now() + make_interval(hours => @SessionHours))
                """, new { StaffId = staff.Id, SessionId = Guid.CreateVersion7(), Hash = Hash(token), who.IdToken, who.Role, options.SessionHours });
            await Audit.WriteAsync(c, actor, "staff.sign_in", $"staff:{staff.Id}");
            return (token, false);
        });
        return refused ? throw new DomainException(403, "account_disabled", "This account may not use the system any more.") : token;
    }

    /// <param name="byPerson">Whether somebody did something. News that a console fetches by itself does not keep a session open.</param>
    public async Task<Actor?> AuthenticateAsync(string token, bool byPerson, string? requestId, CancellationToken ct)
    {
        if (token.Length != 64) return null;
        var row = await db.SingleOrDefaultAsync<(Guid Id, string Name, string Role, bool Touch)>("""
            select s.id, p.name, s.role, s.last_seen_at < now() - interval '30 seconds' from pay.staff_session s join pay.staff p on p.id = s.staff_id
            where s.token_hash = @Hash and s.ended_at is null and p.disabled_at is null and s.expires_at > now() and s.last_seen_at > now() - make_interval(mins => @IdleMinutes)
            """, new { Hash = Hash(token), options.IdleMinutes }, ct);
        if (row.Id == Guid.Empty) return null;
        if (row.Touch && byPerson) await db.ExecuteAsync("update pay.staff_session set last_seen_at = now() where id = @Id", new { row.Id }, ct);
        return new Actor(row.Name, row.Role, null, requestId);
    }

    /// <summary>Whether this browser holds a session that ran out and was never signed out of. Whoever sits there now has to prove who they are again.</summary>
    public Task<bool> RanOutAsync(string token, CancellationToken ct) => db.SingleOrDefaultAsync<bool>("""
        select exists (select 1 from pay.staff_session where token_hash = @Hash and ended_at is null and (expires_at <= now() or last_seen_at <= now() - make_interval(mins => @IdleMinutes)))
        """, new { Hash = Hash(token), options.IdleMinutes }, ct);

    /// <summary>Also for a session that has run out: the one at the provider may still be open.</summary>
    /// <returns>The ID token of the session that ended.</returns>
    public Task<string?> CloseAsync(string token, string? requestId) => db.InTransactionAsync(async c =>
    {
        var ended = await c.QuerySingleOrDefaultAsync<(Guid Staff, string Name, string Role, string? IdToken)>("""
            with open as (select s.id, s.staff_id, p.name, s.role, s.id_token from pay.staff_session s join pay.staff p on p.id = s.staff_id where s.token_hash = @Hash and s.ended_at is null for update of s)
            update pay.staff_session s set ended_at = now(), id_token = null from open where s.id = open.id returning open.staff_id, open.name, open.role, open.id_token
            """, new { Hash = Hash(token) });
        if (ended.Staff != Guid.Empty) await Audit.WriteAsync(c, new Actor(ended.Name, ended.Role, null, requestId), "staff.sign_out", $"staff:{ended.Staff}");
        return ended.IdToken;
    });

    public Task<List<StaffMember>> ListAsync(CancellationToken ct) => db.QueryAsync<StaffMember>("""
        select p.*, (select count(*)::int from pay.staff_session s where s.staff_id = p.id and s.ended_at is null and s.expires_at > now() and s.last_seen_at > now() - make_interval(mins => @IdleMinutes)) as open_sessions
        from pay.staff p order by p.name limit 1000
        """, new { options.IdleMinutes }, ct);

    /// <summary>For the case that cannot wait until the company account is closed. Ends every session of this person as well.</summary>
    public Task SetDisabledAsync(Actor by, Guid staffId, bool disabled, string? reason) => db.InTransactionAsync(async c =>
    {
        if (string.IsNullOrWhiteSpace(reason)) throw DomainException.Invalid("reason_required", "A reason is required.");
        var name = await c.QuerySingleOrDefaultAsync<string>("update pay.staff set disabled_at = case when @disabled then coalesce(disabled_at, now()) end where id = @staffId returning name", new { staffId, disabled }) ?? throw DomainException.NotFound("Staff member");
        if (by.Is(name)) throw new DomainException(403, "four_eyes", "Somebody else has to do this for you.");
        if (disabled) await c.ExecuteAsync("update pay.staff_session set ended_at = now(), id_token = null where staff_id = @staffId and ended_at is null", new { staffId });
        await Audit.WriteAsync(c, by, disabled ? "staff.disable" : "staff.enable", $"staff:{staffId}", reason: reason, details: new { name });
    });

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
