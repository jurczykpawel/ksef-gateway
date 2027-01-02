# ksef-gateway

Universal REST API gateway wrapping the official CIRFMF KSeF C# SDK.

## Stack
- **ksef-api**: ASP.NET 9 Minimal API + CIRFMF KSeF.Client SDK (vendored NuGet packages)
- **ksef-pdf**: Node.js + tsx + CIRFMF ksef-pdf-generator (git submodule)
- **Orchestration**: Docker Compose (2 containers, no DB, no Redis)

## Quick start
```bash
cp .env.example .env  # set GATEWAY_API_KEY (openssl rand -hex 32)
docker compose --profile tools run --rm token-generator  # generates KSEF_TOKEN + KSEF_NIP
# paste output into .env
docker compose up --build
# API: http://localhost:8080 (every request except /health needs header X-Api-Key: <GATEWAY_API_KEY>)
# Docs: http://localhost:8080/scalar/v1 (needs the header too)
```

## Deploy, use, notifications

### Deploy
- Docker Compose: follow [Quick start](#quick-start), configure `.env` from `.env.example`,
  then run `docker compose up -d --build` (API + PDF, no database).
- Required: `GATEWAY_API_KEY`, `KSEF_NIP` and exactly one authentication method:
  `KSEF_TOKEN`, `KSEF_CERT_PATH` + `KSEF_KEY_PATH`, or
  `KSEF_CERT_CONTENT` + `KSEF_KEY_CONTENT`; encrypted keys also need `KSEF_KEY_PASSWORD`.
  See `README.md` / `README.en.md` for certificate setup and multi-NIP `contexts.json`.
- Set `KSEF_ENV=TEST` for verification, including in the PDF service for matching QR links.
  Configure `PDF_SERVICE_URL` to reach the PDF service. Optional: `TRUSTED_PROXY_SECRET`
  (proxy must overwrite its secret header), `PDF_SERVICE_SECRET` (same in API and PDF;
  required for a public PDF service), `GATEWAY_LICENSE` (more than one NIP).
- Render from GHCR: choose a release tag such as `vX.Y.Z`; read both image digests from
  that release's `image-digests.txt` attachment. Verify each image before deploying:
  ```bash
  # TAG=vX.Y.Z; DIGEST=sha256:<API digest from image-digests.txt>
  cosign verify "ghcr.io/jurczykpawel/ksef-gateway-api@${DIGEST}" \
    --certificate-identity "https://github.com/jurczykpawel/ksef-gateway/.github/workflows/docker-publish.yml@refs/tags/${TAG}" \
    --certificate-oidc-issuer https://token.actions.githubusercontent.com
  ```
  Repeat for `ksef-gateway-pdf` with its digest and the same release identity.
  Set each Render service's `imagePath` to its verified GHCR reference with `@sha256:…`,
  `healthCheckPath=/health`, and configure the environment above. After deploy, `GET /health`.
  On Render free, use the PDF service's public HTTPS URL and matching `PDF_SERVICE_SECRET`.
- Render Blueprint from git: use `render.yaml`; it builds from the tracked branch.
  AWS / Azure: follow `deploy/aws/README.md` / `deploy/azure/README.md`.
- Before a release, follow regression/publication gates in `CONTRIBUTING.md`, review
  `.github/workflows/docker-publish.yml` and update `CHANGELOG.md` under `[Unreleased]`.
  A `vX.Y.Z` tag fails the publish workflow unless `CHANGELOG.md` has a non-empty `## [X.Y.Z]`
  section. A product change needs a documentation page in the same change (README in both languages);
  `scripts/docs-gate.mjs` enforces it in CI and pre-push. When nothing changes for users, end a commit
  message with `Docs: none — <reason>`. Keep dependency versions and counts out of the READMEs: they live in their source
  files and in the CHANGELOG, so the READMEs cannot go stale.
  Do not publish a release or push a release tag without the owner's explicit approval.

### Use
Send friendly JSON to `POST /ksef/invoice`, FA(3) XML to `POST /ksef/send`, or xml-js
JSON to `POST /ksef/send/json`. Fetch XML with `GET /ksef/invoice/{nr}` and PDF with
`GET /ksef/invoice/{nr}/pdf` (replace `{nr}` with the KSeF number). Poll `GET /ksef/invoices/received/new?since=…` for received invoices.
Use `GET /ksef/status` for KSeF authentication/environment diagnostics; `GET /health`
reports public liveness only. Every request except `/health` needs `X-Api-Key`;
use `X-KSeF-NIP` to select an authorized NIP context. See both READMEs for contracts.

Use invoice payloads in `examples/` and requests in `bruno/` to exercise the gateway.
Import n8n templates from `examples/n8n/`; follow `examples/n8n/README.md` for setup,
Header Auth credentials, configuration nodes and workflow activation.

### Notifications
KSeF does not push invoice notifications. Import `examples/n8n/receive-invoices.json`
to poll and send one email per received invoice with its PDF attached. Set
`notifyEmailFrom` / `notifyEmailTo` in `Configuration (EDIT ME)` and select an SMTP
credential in `Send Email`. The checkpoint commits after email succeeds; retries can
send duplicates. Import `examples/n8n/error-alert.json`, configure `alertEmailFrom`,
`alertEmailTo`, optional `n8nBaseUrl` and SMTP, then select it as the **Error Workflow**
in each monitored workflow's Settings. See the n8n README for setup and alert contents.

### Post-deploy checks
1. `GET /health` returns 200 with `{"status":"ok"}` (liveness, not dependency readiness).
2. Authenticated `GET /ksef/status` shows the intended environment and authenticated NIP.
3. Send a sample invoice only after confirming KSeF TEST; never send a valid invoice to production as a test.
4. Execute the configured n8n receiving workflow on TEST; verify PDF email and checkpoint.
5. Trigger a controlled failure in an active test workflow; verify the Error Workflow email.

## Key files
- `src/KSeFGateway.Api/Discovery/SdkReflector.cs` - reflection engine (discovers 60+ SDK methods)
- `src/KSeFGateway.Api/Discovery/EndpointMapper.cs` - auto-registers POST /ksef/{group}/{method}
- `src/KSeFGateway.Api/Auth/TokenPool.cs` - multi-NIP KSeF auth (token or certificate/XAdES) + background refresh
- `src/KSeFGateway.Api/Auth/KsefContext.cs` - per-NIP context: token XOR certificate+key(+password)
- `src/KSeFGateway.Api/Auth/ContextProvider.cs` - loads NIP contexts, caps them at LicenseService.MaxNips
- `src/KSeFGateway.Api/Licensing/` - GATEWAY_LICENSE verification (LicenseService, LicenseVerifier, JwksClient, RevocationClient) - gates multi-NIP
- `src/KSeFGateway.Api/Endpoints/WorkflowEndpoints.cs` - high-level: /ksef/send, /ksef/send/json, /ksef/invoice/{nr}/pdf
- `src/KSeFGateway.Api/Endpoints/PdfService.cs` - single place for calling `ksef-pdf`: normalizes `PDF_SERVICE_URL` scheme (Render Blueprint `fromService … hostport` is schemeless, HttpClient rejects it) + attaches optional `X-Pdf-Secret` (`PDF_SERVICE_SECRET`) so the PDF service can be reached over its public URL on Render free tier (free web services can't receive private-network traffic) without being an open XML→PDF endpoint
- `src/KSeFGateway.Api/Endpoints/InvoiceDownloadEndpoints.cs` - /ksef/invoices/received, /ksef/invoices/received/new, /ksef/invoices/issued
- `src/KSeFGateway.Api/Endpoints/HealthEndpoints.cs` - /health, /ksef/status
- `src/KSeFGateway.Api/Middleware/ApiKeyMiddleware.cs` - fail-closed X-Api-Key check on every request except /health (gateway has no other caller-facing auth)
- `src/KSeFGateway.Api/Middleware/TrustedProxyMiddleware.cs` - opt-in (TRUSTED_PROXY_SECRET): require a proxy-injected secret header so direct-to-origin hits bypassing a CF/reverse-proxy IP allowlist get 403; no-op when unset; shares constant-time compare via Middleware/SecretComparison.cs
- `src/KSeFGateway.Api/Middleware/ErrorHandlingMiddleware.cs` - KsefApiException/KsefRateLimitException/KsefCircuitBreakerOpenException → HTTP responses
- `src/KSeFGateway.Api/Middleware/EndpointErrorHandling.cs` - shared `Guard()` helper so every endpoint handler rethrows KSeF errors to the middleware instead of flattening them into 500
- `pdf-service/src/server.ts` - PDF generation, JSON→XML conversion, QR codes; `app.ts` has an opt-in shared-secret gate (require `X-Pdf-Secret` == `PDF_SERVICE_SECRET` when set; open otherwise; `/health` always bypasses)
- `pdf-service/lib/` - git submodule: CIRFMF/ksef-pdf-generator
- `tools/TokenGenerator/` - one-command KSeF TEST token generator
- `tools/CertGenerator/` - one-command KSeF TEST certificate generator (self-signed, verifies auth, exports PEM)
- `tools/InvoiceDemo/` - E2E invoice send demo

## SDK
The MIT-licensed CIRFMF SDK is included in `vendor/nuget` (the `.nupkg` file names carry the version); no GitHub account or token is required.
`nuget.config` in `src/KSeFGateway.Api/` and `tools/*/` configures the source.

## Build
Everything builds inside Docker. No local .NET SDK required.
```bash
docker compose build                                    # all services
docker compose --profile tools build token-generator    # tools
```

## Tests
```bash
# .NET unit tests inside Docker (no local SDK required)
docker compose run --rm ksef-api-tests
# PDF service (local)
cd pdf-service && npm test
```
Note: `ksef-api`'s runtime image has no SDK and a fixed `ENTRYPOINT`, so it can't run `dotnet test` directly — `ksef-api-tests` is a separate compose service built from the `test` stage in `KSeFGateway.Api/Dockerfile` (profile `tools`, mirrors CI's `build-api` job, excludes `Category=Integration`).

## Architecture
- `LicenseService` (BackgroundService, mirrors TokenPool) verifies `GATEWAY_LICENSE` offline (ECDSA P-256/SHA-256) against Sellf's JWKS (product slug `ksef-gateway-multi-nip`, seller 83789f79-bdd7-4918-af1f-e56325fa5070) + a k-anonymity revocation check; `Program.cs` awaits one explicit `RefreshAsync()` right after `builder.Build()` so `ContextProvider`'s constructor already has a resolved `MaxNips` (1 = free, unlimited = licensed) before it truncates configured NIPs - JWKS unreachable fails closed (free tier), the revocation check fails open (never revoke a valid token just because the CRL is down)
- `ApiKeyMiddleware` runs first in the pipeline: rejects with 503 if `GATEWAY_API_KEY` isn't configured, 401 if the `X-Api-Key` header is missing/wrong, passes through `/health` unconditionally - the gateway authenticates itself to KSeF but has no other mechanism to authenticate its own callers
- `SdkReflector` discovers all methods on `IKSeFClient` (13 sub-interfaces) via .NET reflection at startup
- `EndpointMapper` registers each method as `POST /ksef/{group}/{method}` with dynamic JSON→SDK parameter mapping
- `TokenPool` (BackgroundService) authenticates per NIP via `IAuthCoordinator.AuthKsefTokenAsync()` (token) or `.AuthAsync()` with an XAdES `xmlSigner` built from a loaded `X509Certificate2` (certificate) and auto-refreshes at 80% TTL
- `WorkflowEndpoints` provide high-level flows: XML/JSON → encrypt → session → send → KSeF number
- `InvoiceDownloadEndpoints` wraps `QueryInvoiceMetadataAsync` (SubjectType=Subject2/buyer) for discovering received invoices without knowing their KSeF number; `/received/new` uses `DateType=PermanentStorage` + HWM for a stateless polling cursor; `/issued` is the seller-role mirror (SubjectType=Subject1, no polling variant - you already know when you sent something)
- Every endpoint handler runs through `EndpointErrorHandling.Guard()`, which rethrows `KsefApiException`/`KsefRateLimitException`/`KsefCircuitBreakerOpenException` (unwrapping `TargetInvocationException` from reflection-invoked calls first) so `ErrorHandlingMiddleware` can turn them into 502/429+Retry-After/503+Retry-After; it also maps KSeF and PDF connection failures (502) and timeouts (504) - everything else becomes a generic 500
- `pdf-service` uses xml-js for bidirectional JSON/XML conversion and CIRFMF lib for PDF rendering
- QR codes use SHA-256 hash of KSeF-canonical XML + P_1 date + seller NIP

