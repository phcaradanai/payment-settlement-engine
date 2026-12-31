# Kubernetes, for real use

What differs from the [sandbox](../k8s/README.md): no database, simulator or demo sign-ins in the cluster, `ASPNETCORE_ENVIRONMENT=Production` (which refuses unsafe settings at the start), secrets as files, staff through the company's sign-in, outgoing traffic closed except where it is needed, three to six copies of the API on different machines.

**Checked:** `kubectl kustomize` renders it and `kubeconform -strict` accepts all resources. **Not checked:** it has never run on a cluster. The same images with the same kind of settings do run in `make production-drill`, on one machine with Compose.

## You bring

- PostgreSQL 17 with a synchronous standby, point-in-time recovery and TLS with a certificate for its name. Create the roles as in [01-roles.sh](../k8s/db-init/01-roles.sh).
- Kafka with three brokers, TLS and a user that may write to and read from the topic of [events.json](../../contracts/events.json) and use the group `merchant-notifications`. If the user may also create topics, the worker makes this one; otherwise it has to be there. Without Kafka, leave out `Worker__Brokers` and the secret `pse-kafka`: events then go straight to the merchants.
- An OpenID Connect provider that reports the second factor in `amr` or `acr`, and gives each person exactly one of the roles `pse-operator`, `pse-approver`, `pse-auditor`.
- An adapter for your payment provider. See the [guide](../../docs/architecture/provider-adapter.md).
- A place for metrics and traces: `OTEL_EXPORTER_OTLP_ENDPOINT` in the config map `engine`, and a rule in `network.yaml` that lets them out.

## Secrets

Better kept in a vault and synchronised into the cluster. Each key is a file name, `__` stands for a level:

| Secret | Keys |
| --- | --- |
| `pse-app` | `Database__ConnectionString` (role `pse_app`, `SSL Mode=VerifyFull`), `Provider__ApiKey`, `Provider__WebhookSecrets__0`, `Notifications__MasterSecret` |
| `pse-sso` | `Sso__ClientSecret` |
| `pse-kafka` | `Worker__Kafka__sasl.password`. Not needed without Kafka |
| `pse-migrate` | `Tools__OwnerConnection` (role `pse_owner`), `Tools__AppPassword`, `Database__ConnectionString` |

`Notifications__MasterSecret` is what every merchant's signing secret is made from. If it is lost, all of them change at once.

## Order of a release

1. Back up, or note the time if you have point-in-time recovery.
2. `kubectl -n pse delete job migrate --ignore-not-found`, then apply. Most migrations only add things that the running release does not mind. **`0010` is not one of them** (a merchant now has two accounts): when you come from a release before it, scale `api` and `worker` to zero first.
3. Copies of the API that start before the migration has finished answer `503` on `/health/ready` and get no traffic.
4. Run `verify` with `pse-tools` and look at the alerts for ten minutes.
