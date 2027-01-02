# Running it for real

What this repository brings for real use, what was tried, and what is missing. The last part is the important one.

> **A shop that wants to take cash and PromptPay needs none of this.** It has an [installation of its own](../shop/README.md), started by a double-click. This page is for whoever processes card payments for others.

## In one paragraph

Set `ASPNETCORE_ENVIRONMENT=Production` (every other name counts as Production too, except `Sandbox`, `Development`, `Testing` and `Rehearsal`, and `Shop`, which has rules of its own for a till without a card provider) and the API, the worker and the tools refuse to start until every setting is fit for it: TLS to the database with a checked certificate, TLS in front, staff through the company's sign-in with a second factor, no demo, no shared or guessable secrets, three copies of every event. They name what is wrong, all at once, and never print a value. `make production-drill` starts the whole system that way on one machine and tries it from outside.

## Settings

Names are written as environment variables. Everything secret can be a file of the same name in the folder that `PSE_SECRETS_DIR` points to.

| Setting | For | |
|---|---|---|
| `Database__ConnectionString` | all | Role `pse_app`, `SSL Mode=VerifyFull`. **Secret.** |
| `Tools__OwnerConnection`, `Tools__AppPassword` | `migrate` only | Role `pse_owner`. **Secret.** Nothing that serves requests may have it. |
| `AllowedHosts` | API | The public host names |
| `Http__TrustedProxies__0` | API | The network of the proxy that ends TLS. Forwarded addresses are believed from there only. |
| `Sso__Authority`, `Sso__ClientId`, `Sso__ClientSecret` | API | The company's OpenID Connect provider. Redirect address: `https://{host}/v1/session/callback`, after signing out: `https://{host}/`. |
| `Sso__RequiredAmr__0` or `Sso__RequiredAcr__0` | API | How the ID token shows a second factor. See below. |
| `Sso__RoleClaim`, `Sso__OperatorRole`, `Sso__ApproverRole`, `Sso__AuditorRole` | API | Default: claim `roles` with `pse-operator`, `pse-approver`, `pse-auditor` |
| `Access__StaffKeys=false` | API | No API keys for people |
| `Access__IdleMinutes`, `Access__SessionHours` | API | 15 minutes, 10 hours |
| `Provider__BaseUrl`, `Provider__ApiKey`, `Provider__WebhookSecrets__0` | API, worker | `Provider__Sandbox=false` as well. **Secrets.** |
| `Notifications__MasterSecret` | API, worker | Signs what merchants receive. **Secret**, and losing it changes every merchant's secret. |
| `Notifications__AllowPublicHosts=true`, `Notifications__MaxTries=20`, `Notifications__BaseDelayMs=5000` | API, worker | Merchants name their own servers, and we keep trying for almost two days |
| `Worker__Brokers`, `Worker__TopicReplicas=3`, `Worker__Kafka__security.protocol` | worker | Optional. Without a broker, events go straight to the notification sender. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | API, worker | Metrics and traces |

### Keycloak

It writes `amr` only if every step of the sign-in flow has been given a reference value: in the authentication flow, open the settings of the password and the one-time-code step, set *Authenticator Reference* to `pwd` and `otp`, and add the mapper *Authentication Method Reference (AMR)* to the client. [Rehearsal.cs](../../src/Tools/Rehearsal.cs) does exactly that by API and can be read as instructions.

## Deploying

- **One server:** [deploy/production](../../deploy/production/compose.yml) is the rehearsal. It shows every setting in place, but holds one copy of everything and a simulated provider.
- **Kubernetes:** [deploy/k8s-production](../../deploy/k8s-production/README.md), rendered and checked against the schemas, never run.
- **Backups:** [continuous, with recovery to any moment](../runbooks/backup-restore.md). Practise it with `make pitr-drill`.
- **Images:** pinned by digest, scanned by `make scan` and weekly on GitHub.

## Measured against standards

Read by the author, not by an auditor. "Holds" means that a test or a drill shows it, not that somebody certified it.

| Standard | State | Shown by, or missing |
|---|---|---|
| Double-entry bookkeeping, append-only | Holds | Enforced by PostgreSQL, 28 checks repeated every minute |
| OpenID Connect Core, PKCE (RFC 7636) | Holds | `SignInTests`, `production-drill` with Keycloak. No back-channel logout. |
| [OWASP API Security Top 10, 2023](https://owasp.org/API-Security/editions/2023/en/0x11-t10/) | Holds, with one gap | [Table below](#owasp-api-security-top-10) |
| [OWASP ASVS](https://owasp.org/www-project-application-security-verification-standard/) | Not assessed | Many of its requirements are met, but nobody went through the list |
| Problem details (RFC 9457) | Holds | One handler writes every error of the API |
| [Standard Webhooks](https://www.standardwebhooks.com/) | Holds for what we send | Signature checked against the specification's method in `SignatureTests` |
| OpenTelemetry, W3C trace context | Holds | The trace of a request goes on in the worker, also through Kafka |
| SLSA, signed releases | Missing | Images are pinned, listed (SBOM) and scanned. They are not signed and carry no provenance, because there is no release yet. |
| PCI DSS | Out of scope | Works only as long as no card data ever comes here |
| WCAG | Not assessed | Labels, keyboard and contrast were kept in mind, and nothing is shown in the 3D town only. No tool and no person has checked it. |

### OWASP API Security Top 10

| Risk | Answer |
|---|---|
| 1 Object level authorization | Every merchant query filters by the key's merchant; a foreign ID is `404` |
| 2 Authentication | Company sign-in with a second factor; hashed keys; limits on guessing |
| 3 Object property level authorization | Requests with unknown fields are refused, answers are typed and compared with the published contract |
| 4 Resource consumption | Limits per merchant and per address, sizes and pages bounded. **Gap: each copy of the API counts on its own.** |
| 5 Function level authorization | A route without a role fails the build |
| 6 Sensitive business flows | Two people for payouts and corrections; refunds, payouts and corrections may not leave a merchant's debt without cover |
| 7 Server-side request forgery | [ADR 0010](../adr/0010-merchant-webhooks.md) |
| 8 Misconfiguration | Production refuses unfit settings |
| 9 Inventory | One version, one contract file, compared with the running API |
| 10 Consumption of other APIs | A provider's answer that does not fit what we asked for is kept as a conflict and changes nothing |

## What is missing before real money

Nothing in this list can be solved by more code in this repository alone.

1. **Permission.** Holding money for others and paying it out needs a licence in most countries, in Thailand under the Payment Systems Act. Ask a lawyer first.
2. **A provider.** A contract, test keys, and an [adapter](provider-adapter.md). Until then every answer comes from a simulator whose failures its author thought of.
3. **A second pair of eyes.** No accountant has read the accounting model, and nobody has tried to break in who was paid for it.
4. **Provider fees, taxes, chargebacks, other currencies.** Not modelled. The first two appear on the first real statement.
5. **High availability.** Two copies of API and worker were tried, a second database never. A standby that takes over, and tests that switch to it under load, belong to the place where it will run.
6. **Backups in another place.** The archive is on the same machine as the database. Copy it elsewhere, encrypted, and restore from *there*.
7. **An audit trail nobody here can change.** It is in the same database. Ship it to a separate store.
8. **Alerts that reach someone.** The rules exist, the receiver does not.
9. **A shared rate limit** in the proxy or gateway, because each copy of the API counts on its own.
10. **Load numbers from there.** The [benchmarks](../benchmarks/README.md) come from one busy laptop.
11. **People.** Who is called at three in the morning, who may approve, who talks to a merchant in debt.
