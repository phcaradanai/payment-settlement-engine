using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>
/// The production drill, in two halves. The first makes everything an installation needs that must never be in a repository. The second comes
/// from outside, as a browser and as a merchant, and tries what has to work and what must not. See deploy/production/compose.yml.
/// </summary>
public static partial class Rehearsal
{
    private const string Pay = "https://pay.pse.test", Login = "https://login.pse.test";
    /// <summary>Maria has no second factor, and Sam was given two roles.</summary>
    private static readonly (string Name, string[] Roles, bool SecondFactor)[] People =
        [("olivia", ["pse-operator"], true), ("anan", ["pse-approver"], true), ("maria", ["pse-operator"], false), ("sam", ["pse-operator", "pse-approver"], true)];

    private static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public static int Prepare()
    {
        const string root = "/made";
        // On a volume that only the rehearsal mounts and that is gone afterwards.
        void Write(string path, string text)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        var now = DateTimeOffset.UtcNow.AddMinutes(-5);
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=Rehearsal CA", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var ca = caRequest.CreateSelfSigned(now, now.AddDays(2));
        Write("ca/ca.crt", ca.ExportCertificatePem());
        foreach (var (owner, names) in new[] { ("db", new[] { "db.pse.test" }), ("proxy", ["pay.pse.test", "login.pse.test", "provider.pse.test"]) })
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest($"CN={names[0]}", key, HashAlgorithmName.SHA256);
            var san = new SubjectAlternativeNameBuilder();
            foreach (var name in names) san.AddDnsName(name);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            using var certificate = request.Create(ca, now, now.AddDays(1), RandomNumberGenerator.GetBytes(8));
            Write($"secrets/{owner}/tls.crt", certificate.ExportCertificatePem());
            Write($"secrets/{owner}/tls.key", key.ExportPkcs8PrivateKeyPem());
        }

        var (ownerPassword, appPassword, providerPassword) = (NewSecret(), NewSecret(), NewSecret());
        var (providerKey, webhookSecret, clientSecret, adminPassword) = (NewSecret(), NewSecret(), NewSecret(), NewSecret());
        string Connection(string user, string password, string database = "pse") => $"Host=db.pse.test;Database={database};Username={user};Password={password};SSL Mode=VerifyFull;Root Certificate=/made/ca/ca.crt;Gss Encryption Mode=Disable;Maximum Pool Size=30";
        void Secrets(string who, params (string Name, string Value)[] values) { foreach (var (name, value) in values) Write($"secrets/{who}/{name}", value); }
        Secrets("db", ("POSTGRES_PASSWORD", NewSecret()), ("PSE_DB_OWNER_PASSWORD", ownerPassword), ("PSE_DB_PROVIDER_PASSWORD", providerPassword));
        Secrets("tools", ("Tools__OwnerConnection", Connection("pse_owner", ownerPassword)), ("Tools__AppPassword", appPassword), ("Database__ConnectionString", Connection("pse_app", appPassword)));
        var worker = new[] { ("Database__ConnectionString", Connection("pse_app", appPassword)), ("Provider__ApiKey", providerKey), ("Provider__WebhookSecrets__0", webhookSecret), ("Notifications__MasterSecret", NewSecret()) };
        Secrets("worker", worker);
        Secrets("api", [.. worker, ("Sso__ClientSecret", clientSecret)]);
        Secrets("provider", ("Sim__ConnectionString", Connection("pse_provider", providerPassword, "provider")), ("Sim__ApiKey", providerKey), ("Sim__WebhookSecret", webhookSecret));

        var people = People.Select(p => (p.Name, p.Roles, Password: NewSecret(), Seed: p.SecondFactor ? NewSecret()[..32] : null)).ToArray();
        Secrets("check", [("Rehearsal__AdminPassword", adminPassword), ("Provider__ApiKey", providerKey), ("Database__ConnectionString", Connection("pse_app", appPassword)),
            .. people.SelectMany(p => new[] { ($"Rehearsal__{p.Name}__Password", p.Password), ($"Rehearsal__{p.Name}__Seed", p.Seed ?? "") })]);
        Write("secrets/keycloak/admin-password", adminPassword);
        Write("secrets/keycloak/pse-realm.json", new JsonObject
        {
            ["realm"] = "pse", ["enabled"] = true, ["sslRequired"] = "all",
            ["roles"] = new JsonObject { ["realm"] = new JsonArray([.. new[] { "pse-operator", "pse-approver", "pse-auditor" }.Select(r => new JsonObject { ["name"] = r })]) },
            ["clients"] = new JsonArray(new JsonObject
            {
                ["clientId"] = "pse-console", ["secret"] = clientSecret, ["publicClient"] = false, ["standardFlowEnabled"] = true, ["implicitFlowEnabled"] = false, ["directAccessGrantsEnabled"] = false,
                ["redirectUris"] = new JsonArray($"{Pay}/v1/session/callback"), ["attributes"] = new JsonObject { ["pkce.code.challenge.method"] = "S256", ["post.logout.redirect.uris"] = $"{Pay}/" },
                ["protocolMappers"] = new JsonArray(
                    Mapper("roles", "oidc-usermodel-realm-role-mapper", ("claim.name", "roles"), ("multivalued", "true"), ("jsonType.label", "String")),
                    Mapper("how", "oidc-amr-mapper", ("claim.name", "amr"))),
            }),
            ["users"] = new JsonArray([.. people.Select(p => new JsonObject
            {
                ["username"] = p.Name, ["enabled"] = true, ["emailVerified"] = true, ["email"] = $"{p.Name}@pse.test", ["firstName"] = p.Name, ["lastName"] = "Rehearsal", ["realmRoles"] = new JsonArray([.. p.Roles.Select(r => JsonValue.Create(r))]),
                ["credentials"] = new JsonArray([.. new[]
                {
                    new JsonObject { ["type"] = "password", ["value"] = p.Password },
                    p.Seed is null ? null : new JsonObject
                    {
                        ["type"] = "otp", ["secretData"] = new JsonObject { ["value"] = p.Seed }.ToJsonString(),
                        ["credentialData"] = new JsonObject { ["subType"] = "totp", ["digits"] = 6, ["counter"] = 0, ["period"] = 30, ["algorithm"] = "HmacSHA1" }.ToJsonString(),
                    },
                }.Where(c => c is not null)]),
            })]),
        }.ToJsonString());
        Console.WriteLine("Made certificates, secrets and a realm for this rehearsal");
        return 0;
    }

    private static JsonObject Mapper(string name, string kind, params (string Key, string Value)[] config)
    {
        var settings = new JsonObject { ["id.token.claim"] = "true", ["access.token.claim"] = "false" };
        foreach (var (key, value) in config) settings[key] = value;
        return new JsonObject { ["name"] = name, ["protocol"] = "openid-connect", ["protocolMapper"] = kind, ["config"] = settings };
    }

    /// <summary>A person in a browser. Cookies, redirects and certificates are handled as strictly as a browser does.</summary>
    private sealed class Person(string name, string password, string seed) : IDisposable
    {
        private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() });

        public async Task<(int Status, string? To, string Text)> GoAsync(HttpMethod method, string url, params (string, string)[] form)
        {
            using var request = new HttpRequestMessage(method, url);
            if (form.Length > 0) request.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
            using var r = await http.SendAsync(request);
            var to = r.Headers.Location is { } l ? new Uri(new Uri(url), l).ToString() : null;
            return ((int)r.StatusCode, to, await r.Content.ReadAsStringAsync());
        }

        /// <summary>How often a password was wanted.</summary>
        public int Asked { get; private set; }
        private long period;

        /// <returns>The page of the console that opens in the end.</returns>
        public async Task<string> SignInAsync()
        {
            var (method, url, form) = (HttpMethod.Get, $"{Pay}/v1/session/start", Array.Empty<(string, string)>());
            for (var step = 0; step < 12; step++)
            {
                if (url.StartsWith(Pay, StringComparison.Ordinal) && !url.Contains("/v1/session/", StringComparison.Ordinal)) return url[Pay.Length..];
                var (status, to, text) = await GoAsync(method, url, form);
                (method, form) = (HttpMethod.Get, []);
                if (to is not null) { url = to; continue; }
                var action = FormAction().Match(text);
                if (status != 200 || !action.Success) throw new LabException($"{name}: {url.Split('?')[0]} answered {status} without a form");
                url = WebUtility.HtmlDecode(action.Groups[1].Value);
                if (text.Contains("name=\"password\"", StringComparison.Ordinal)) Asked++;
                (method, form) = (HttpMethod.Post, text.Contains("name=\"otp\"", StringComparison.Ordinal) ? [("otp", NextCode())] : [("username", name), ("password", password)]);
            }
            throw new LabException($"{name}: signing in does not end");
        }

        public async Task<Reply> Api(HttpMethod method, string path, object? body = null, string? from = Pay)
        {
            using var request = new HttpRequestMessage(method, Pay + path);
            if (from is not null) request.Headers.Add("Origin", from);
            if (body is not null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
            using var r = await http.SendAsync(request);
            return new Reply((int)r.StatusCode, await r.Content.ReadAsStringAsync());
        }

        /// <summary>RFC 6238, as an authenticator app computes it. A code works once, so a second sign-in within half a minute uses the one after it, which Keycloak accepts for clocks that are a little ahead.</summary>
        private string NextCode()
        {
            period = Math.Max(period + 1, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
            var counter = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(period));
#pragma warning disable CA5350 // The standard asks for SHA-1 here.
            var hash = HMACSHA1.HashData(Encoding.UTF8.GetBytes(seed), counter);
#pragma warning restore CA5350
            var at = hash[^1] & 15;
            var number = ((hash[at] & 127) << 24 | hash[at + 1] << 16 | hash[at + 2] << 8 | hash[at + 3]) % 1_000_000;
            return number.ToString("D6", CultureInfo.InvariantCulture);
        }
        public void Dispose() => http.Dispose();
    }
    [GeneratedRegex("<form[^>]*\\saction=\"([^\"]+)\"")] private static partial Regex FormAction();

    public static async Task<int> CheckAsync(Lab lab)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        void Say(string what) => Console.WriteLine($"ok    {what}");
        void Require(bool holds, string what) { if (!holds) throw new LabException(what); Say(what); }
        Person Someone(string name) => new(name, lab.Need($"Rehearsal:{name}:Password"), lab.Config[$"Rehearsal:{name}:Seed"] ?? "");

        // How a password and a code are called in the ID token is a setting of Keycloak that a realm file cannot carry.
        await NameTheFactorsAsync(http, lab.Need("Rehearsal:AdminPassword"));

        using (var plain = await http.GetAsync("http://pay.pse.test/v1/me")) Require(plain.StatusCode == HttpStatusCode.Forbidden && (await plain.Content.ReadAsStringAsync()).Contains("https_required", StringComparison.Ordinal), "a request without TLS is refused");
        using (var page = await http.GetAsync($"{Pay}/v1/session/options"))
            Require(page.Headers.Contains("Strict-Transport-Security") && !(await page.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("staff_keys").GetBoolean(), "browsers are told to insist on TLS, and staff cannot use API keys");
        using (var personas = await http.GetAsync($"{Pay}/v1/sandbox/personas")) Require(personas.StatusCode == HttpStatusCode.NotFound, "there are no demo sign-ins");
        var open = new NpgsqlConnectionStringBuilder(lab.Need("Database:ConnectionString")) { SslMode = SslMode.Disable, RootCertificate = null, Pooling = false }.ConnectionString;
        await using (var c = new NpgsqlConnection(open))
        {
            var refused = false;
            try { await c.OpenAsync(); } catch (PostgresException e) when (e.SqlState == "28000") { refused = true; }
            Require(refused, "the database refuses a connection without TLS");
        }

        using (var maria = Someone("maria")) Require(await maria.SignInAsync() == "/?sign_in=second_factor_required", "a password alone does not let anyone in");
        using (var sam = Someone("sam")) Require(await sam.SignInAsync() == "/?sign_in=several_roles", "nobody can hold the roles of two people");
        using var olivia = Someone("olivia");
        using var anan = Someone("anan");
        Require(await olivia.SignInAsync() == "/" && await anan.SignInAsync() == "/", "an operator and an approver sign in with password and code");
        Require((await olivia.Api(HttpMethod.Get, "/v1/me")).Expect(200).Text("role") == "operator", "the role comes from the identity provider");
        Require((await olivia.Api(HttpMethod.Post, "/v1/admin/merchants", new { name = "x", fee_bps = 1 }, "https://evil.test")).Status == 403, "another website cannot use that session");

        var merchant = (await olivia.Api(HttpMethod.Post, "/v1/admin/merchants", new { name = "First Shop", fee_bps = 300 })).Expect(201).Id;
        var shop = new User(http, Pay, (await olivia.Api(HttpMethod.Post, $"/v1/admin/merchants/{merchant}/api-keys")).Expect(200).Text("token"));
        var payment = await shop.Captured("order 1", 100_000);
        Say("a merchant takes a payment, and the provider is reached over TLS");

        var provider = new User(http, "https://provider.pse.test", lab.Need("Provider:ApiKey"));
        async Task ReconcileAsync()
        {
            var s = Json.Read<Statement>((await provider.Post("/sim/statements", new { errors = 0, seed = 1 })).Expect(200).Raw);
            (await olivia.Api(HttpMethod.Post, "/v1/admin/reconciliation/import", new { source = "mock", csv = s.Csv, coverage_through = s.CoverageThrough })).Expect(201);
        }
        async Task<Reply> PayOutAsync()
        {
            var batch = (await olivia.Api(HttpMethod.Post, "/v1/admin/settlements", new { merchant_id = merchant })).Expect(201);
            (await olivia.Api(HttpMethod.Post, $"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.Long("amount_minor") })).Expect(403);
            (await anan.Api(HttpMethod.Post, $"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.Long("amount_minor") })).Expect(200);
            return await Lab.Until("the payout", async () => (await anan.Api(HttpMethod.Get, $"/v1/admin/settlements/{batch.Id}")).Expect(200) is var r && r.Json.GetProperty("batch").GetProperty("status").GetString() == "PAID" ? r : null);
        }
        await ReconcileAsync();
        Require((await PayOutAsync()).Json.GetProperty("batch").GetProperty("amount_minor").GetInt64() == 97_000, "two people pay the merchant out");
        Require((await shop.Do(payment, "refunds", new { amount_minor = 20_000 })).Status == 409, "a refund that nothing covers is refused");
        await shop.Captured("order 2", 50_000);
        (await shop.Do(payment, "refunds", new { amount_minor = 20_000 })).Expect(200, 202);
        await ReconcileAsync();
        Require((await PayOutAsync()).Json.GetProperty("batch").GetProperty("amount_minor").GetInt64() == 48_500 - 19_400, "a refund after the payout comes out of the next one");

        await using (var c = new NpgsqlConnection(lab.Need("Database:ConnectionString")))
        {
            await c.OpenAsync();
            await using var away = new NpgsqlCommand("update pay.staff_session set last_seen_at = now() - interval '1 hour' where staff_id = (select id from pay.staff where name = 'olivia')", c);
            await away.ExecuteNonQueryAsync();
        }
        Require((await olivia.Api(HttpMethod.Get, "/v1/me")).Status == 401, "a session that nobody uses ends");
        Require(await olivia.SignInAsync() == "/" && olivia.Asked == 2, "and the identity provider asks for the password again, although its own session is still open");

        var goodbye = (await olivia.Api(HttpMethod.Post, "/v1/session/end")).Expect(200).Json.GetProperty("provider_sign_out_url").GetString()!;
        Require((await olivia.Api(HttpMethod.Get, "/v1/me")).Status == 401, "signing out ends the session");
        Require((await olivia.GoAsync(HttpMethod.Get, goodbye)).To == $"{Pay}/", "and the one at the identity provider, without a question");
        var checks = (await anan.Api(HttpMethod.Get, "/v1/admin/ledger/verify")).Expect(200).Json.EnumerateArray().ToArray();
        Require(checks.Length >= 28 && checks.All(c => c.GetProperty("violations").GetInt64() == 0), $"all {checks.Length} ledger checks pass");
        return 0;
    }

    private static async Task NameTheFactorsAsync(HttpClient http, string password)
    {
        using var signIn = await http.PostAsync($"{Login}/realms/master/protocol/openid-connect/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "password", ["client_id"] = "admin-cli", ["username"] = "admin", ["password"] = password }));
        var bearer = new AuthenticationHeaderValue("Bearer", (await signIn.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString());
        async Task<JsonElement> Admin(HttpMethod method, string path, object? body = null)
        {
            using var request = new HttpRequestMessage(method, $"{Login}/admin/realms/pse/{path}") { Headers = { Authorization = bearer }, Content = body is null ? null : JsonContent.Create(body) };
            using var r = await http.SendAsync(request);
            var text = await r.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
            return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
        }
        foreach (var step in (await Admin(HttpMethod.Get, "authentication/flows/browser/executions")).EnumerateArray())
            if (step.TryGetProperty("providerId", out var kind) && kind.GetString() is "auth-username-password-form" or "auth-otp-form" && !step.TryGetProperty("authenticationConfig", out _))
                await Admin(HttpMethod.Post, $"authentication/executions/{step.GetProperty("id").GetString()}/config", new
                {
                    alias = $"rehearsal {kind.GetString()}",
                    config = new Dictionary<string, string> { ["default.reference.value"] = kind.GetString() == "auth-otp-form" ? "otp" : "pwd", ["default.reference.maxAge"] = "36000" },
                });
    }
}
