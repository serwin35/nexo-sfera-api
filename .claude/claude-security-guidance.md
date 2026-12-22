# Security review rules for nexo-sfera-api

The bridge serves several Nexo companies from one process. `SferaServiceRouter` resolves the tenant (database,
operator, warehouse, branch) from the API key claims on every request. Treat these as findings.

## Tenant isolation

- Data read from the SDK (products, stock, customers, documents, dictionaries) is cached only through
  `ISferaService.GetTenantState<T>`. That store belongs to the pooled connection and is partitioned by `TenantCacheKey`.
  A `static` field, a singleton dictionary or `IMemoryCache` holding SDK data is a cross-tenant leak, even when the key contains
  request filters.
- Cache keys and log lines never contain `NexoPassword`, API keys or connection strings.
- Every SQL query that goes past the SDK uses the connection of the current tenant, never a shared or default one.

## Endpoints

- Endpoints require API key authentication. `[AllowAnonymous]` is allowed only for health and the existing settings
  bootstrap. Diagnostic and `debug/*` endpoints carry `[DevelopmentOnly]`.
- No response carries the text of a technical exception, its stack trace or SQL, in any environment. It gives an error id
  (`ServerError.Details`, `Logged`, `Mcp`) and is logged with it; a refusal from Nexo goes through `SdkRejection.Text` in a
  method listed in `ExceptionLeakGuardTests.RejectionSites`. `dotnet test tests/NexoSferaApi.PortableTests` checks it.

## Configuration

- `src/appsettings.json` is tracked and shipped: no password, API key, token, server name or connection string in it.
  Those live only in the host's `appsettings.Secrets.json` (sections `Sfera` and `ApiKeys`; git-ignored, never
  published). A new secret setting goes there and into `appsettings.Secrets.template.json` as an empty placeholder.
- Code never writes `appsettings.json` at runtime; `PUT /api/settings/connection` writes the secrets file only
  (`HostSettings.UpdateSecretsSection`) and needs a bridge-admin key (`[AdminKey]`, `IsAdmin`). An endpoint that
  changes the bridge's own configuration or credentials gets `[AdminKey]` too.
- Switches that open something to every API key (`Settings:ConnectionWriteEnabled`, `Swagger:Enabled`,
  `DocumentRemoval:Enabled`, `Diagnostics:*`) ship `false` in `src/appsettings.json`; the host turns them on. A new
  switch goes into `HostSettings.FeatureFlags` and, as `false`, into `src/appsettings.Development.json`. No tracked file
  sets `AllowStartWithoutSecrets` (start without API keys, Development only). The configuration summary (`HostSettings.Describe`, `GET /api/settings/info`,
  startup log) carries booleans, names and lists only.

## Writes

- A write sets only SDK members that exist; check them with typed readers and writers like `ProductWriter`, not with `dynamic`.
- A request field the endpoint cannot apply returns 400 with the field name. It is never accepted and ignored. Example:
  `documentIdsToSettle` on payments.
- Fiscal and accounting writes (FS, PA, FZ, KP/KW/BP/BW, KSeF import) stay all-or-nothing, run in a single SDK transaction, and
  do not retry on their own.

## Reads that clients act on

- A field that clients use to clear or overwrite their data (prices, e-mail, contacts, supplier ids, stock) never falls
  back to a default (`0`, `null`, `[]`) when the SDK read fails. The request fails, or the field is left out of the
  response. A failed lookup is never cached through `GetTenantState`.
