# Changelog

## [Unreleased]

## [0.7.1] - 2027-01-02

### Added
- n8n templates for WooCommerce and Sellf issue invoices for foreign currency orders with Polish VAT: they set `exchangeRate` to the average NBP rate of the last working day before the payment date. Without such a rate the run stops and nothing is sent. Import the templates again to get this.

### Fixed
- The WooCommerce n8n template no longer stops at **Invoice Valid?** with `Wrong type` (seen on n8n 2.49.9, for every order). Import the template again.
- The WooCommerce n8n template listens at `/webhook/woo-ksef` also when imported with the n8n command line; before, n8n gave it a different address.
- `POST /ksef/invoice` checks `currency` against the FA(3) list. A code outside it (e.g. `XYZ`) gets HTTP 400 naming the field; before, the gateway accepted it and built an invoice which does not match the schema.
- The SDK routes (`POST /ksef/{group}/{method}`) answer HTTP 400 with the reason when the SDK refuses the data before sending it, e.g. a collective identifier with one invoice or an empty serial number. Before, they answered 500.

## [0.7.0] - 2027-01-02

### Added
- `/openapi/v1.json` is enough to generate a client: it includes the exposed `/ksef/v2/…` routes with the parameters, bodies, answers and schemas of the KSeF API contract (schema names prefixed `Mf`), request and response schemas of the gateway's own routes, the `X-Api-Key` security scheme, the `X-KSeF-NIP` header and the gateway's error answers. Route responses are unchanged.
- Routes under `/ksef/v2/…` which mirror the official KSeF API: take a path, query and body from the Ministry's documentation, add the gateway key, and the KSeF answer comes back unchanged (status, body, `Content-Type` and the headers described in the KSeF API; no `success/data` envelope). `KSEF_SDK_ENDPOINTS` controls them by SDK group, client API keys get the `safe` set, and calls count against the same KSeF limits as the other routes. Existing routes are unchanged.
- `/ksef/v2/…` also writes: interactive and batch sessions, invoice export, and (with `KSEF_SDK_ENDPOINTS` set to their group or `all`) permissions, tokens, certificates and the other operations of the KSeF API except authentication and `/testdata`. The `safe` set now includes sessions and export, and the public key comes with the `online-session`, `batch-session` and `invoice-download` groups. A write is sent to KSeF once; when the connection breaks or times out after it may have been sent, the answer is 502 or 504 with `data.status: "unknown"`. The `X-KSeF-Feature` header is passed to KSeF. Package files are transferred directly at the addresses KSeF returns.
- The official KSeF API contract (`open-api.json`) is pinned in `vendor/ksef-openapi` with its commit and checksum, and the daily update check reports when the Ministry changes it. The gateway's routes are unchanged.

### Deprecated
- The SDK routes (`POST /ksef/{group}/{method}`) are marked deprecated in `/openapi/v1.json`, each naming its `/ksef/v2` replacement or saying what to do instead. They keep working; their removal will be announced here. See `docs/migration-v2.md` (Polish: `docs/migration-v2.pl.md`). The gateway's own routes are not affected.

### Fixed
- OpenAPI tags of the SDK routes are spelled in full (`InvoiceDownload`, `InternalIds`, `CollectiveIdentifiers`; the letter "I" was missing). A client generated from the document gets the corrected names.
- A `DELETE` (e.g. revoking a token or permission) is sent to KSeF once; before, it could be repeated when KSeF closed a reused connection without an answer.
- KSeF rate limits: different reference numbers in `tokens/…/approve`, `tokens/rev2/…`, `internal-ids/…` and test-data token paths no longer get separate counters, and `tokens/rev2` has its own.

## [0.6.0] - 2027-01-02

### Added
- Foreign currency invoices sent to `POST /ksef/invoice` now show VAT in PLN for each tax rate alongside the original amounts. Supply one `exchangeRate` in PLN per unit of invoice currency. It applies to the advance payment, remaining balance or signed correction amount as appropriate.

### Fixed
- n8n Sellf templates: when an invoice is needed and the order amount is missing, or the amount or a supplied net total is not a number or is negative, or the unit price reaches the gateway limit, the workflow stops before reservation with the product name and the value, so you can issue the invoice manually. A missing amount is no longer treated as 0; an amount of 0 works as before.
- The gateway starts even when KSeF refuses or does not answer the request for its public keys, and keeps retrying. Until it has them, requests that need them return 503 with `Retry-After`. Downloading a UPO by its address and sending batch parts need neither the keys nor a login.
- When the license keys cannot be fetched, the gateway retries every minute until it can, then returns to every 6 hours. This also applies while a saved copy of the keys keeps the license active. Startup downloads the keys once.
- When KSeF rejects the access token, the gateway logs in again and repeats an invoice or invoice list read once. Sends and SDK routes are not repeated; the next request logs in, also when only closing the send session was rejected.
- A failed connection to KSeF or the PDF service, including a KSeF response cut off mid-way, returns 502 and a KSeF timeout returns 504, each naming the service. When sending batch parts fails for any reason, including a timeout, the gateway returns 502, because the SDK does not pass on the cause.

### Breaking
`POST /ksef/invoice` now returns 400 for requests it accepted before:
- A `currency` value other than three uppercase ASCII letters, including `null`. Omitting the field still selects PLN.
- A non-PLN invoice with any 23%, 8% or 5% line and no `exchangeRate`. The WooCommerce and Sellf templates do not supply this field.
- An `exchangeRate` supplied for PLN, including when `currency` is omitted.
- A nonnumeric, nonpositive or out-of-range `exchangeRate` (up to 16 integer digits and 6 decimal places), or converted VAT exceeding the FA(3) limit of 16 integer digits. A null rate counts as missing.

### Changed
- A client API key reads any invoice by KSeF number that KSeF lets its NIP read, including received invoices. The NIP at the start of the number no longer has to belong to the key.
- Release workflow: image aliases, including `latest`, move only after both image signatures are verified, and a pre-release tag (`vX.Y.Z-rc.1`) no longer moves `latest`. The production rollout finishes only when both services report the released commit.
- `/health` of the published API and PDF images also returns `revision`, the commit the image was built from. Local builds still return only `status`.

## [0.5.0] - 2027-01-02

### Added
- Friendly JSON: `payment.method: "other"` with the new `payment.methodDescription` field (up to 256 characters), written as `PlatnoscInna` and `OpisPlatnosci`.
- SDK routes (`POST /ksef/{group}/{method}`) accept enum values by the names used in the KSeF API documentation, e.g. `"subjectType": "Subject1"`. Numbers still work and responses are unchanged; an unknown name returns 400.
- Sending: if KSeF returns an empty response, JSON `null`, an unreadable response or no invoice reference after submission, or answers the submission with 408, the gateway returns 502 with `data.status: "unknown"`, the session reference and `invoiceReferenceNumber: null`. Check the session before resending. During status checks, an empty or unreadable response keeps polling active. Only documented refusal codes (405, 410, 415, 430, 435, 440, 450, 500, 550) return 502 with `rejected`, both references, the code and, for duplicates, the original numbers when available. Any other code except 200 keeps the gateway waiting until timeout, then the result is `unknown` with both references.

### Fixed
- A running gateway keeps working when KSeF answers 429 or times out during login or a background token refresh; the next request or refresh cycle tries again. A login timeout now returns 503 to the caller.
- KSeF failures for one NIP no longer pause requests of other NIPs.
- Friendly JSON: quantities (up to 6 decimal places) and unit prices (up to 8) are written to the invoice exactly as sent, also in the order section of advance invoices; before, they were rounded to 2. Values with at most 2 decimal places produce the same XML as before.
- n8n WooCommerce templates: quantities must be positive and numeric text is sent as a number. The workflow stops before reservation and names any line whose quantity, value or unit price (up to 8 decimals) falls outside gateway limits or cannot reproduce the line total. For Polish buyers, products, shipping and fees use the order's VAT rates. If a rate is missing, the closest of 23%, 8%, 5% and 0% that reproduces the rounded tax is used. Unsupported or unmatched rates stop the workflow. For every order with a total, including foreign orders whose tax differs from the configured rate, the workflow calculates VAT per rate and stops before reservation if the gross totals differ by more than one grosz per line; the total is compared exactly as written in the order, without rounding it to grosze. The error shows both amounts. Import the updated template before upgrading the gateway.

### Breaking
`POST /ksef/invoice` now returns 400 for requests it accepted before:
- `quantity` with more than 6 decimal places or `unitPrice` with more than 8 (e.g. `33.333333333333336`): round before sending. Other amounts take up to 2.
- `quantity` with more than 16 digits before the decimal point, `unitPrice` with more than 14, or a line worth 100000000000000 or more.
- `payment` with `paid: true`, which is also the default (e.g. `"payment": {}`), and no `date`: add `date` or send `"paid": false`.
- `payment.date` outside 2016-07-01 to 2050-01-01, the range FA(3) accepts.
- `payment.method` other than `transfer`, `cash`, `card`, `other`, `bon`, `check`, `credit`, `mobile` (any letter case); before, it was sent as a bank transfer.
- `payment.method: "other"` without `methodDescription`, or with one that is blank, longer than 256 characters or contains control characters; before, it was sent as a bank transfer.
- Any text field with a control character that XML cannot hold (e.g. `\u0001`); before, the request failed later with 500. Tabs and line breaks are still accepted.
- `payment.methodDescription` that is not text or `null`, with any method; before, the field was ignored.

### Changed
- Sending: temporary status polling errors no longer end the 60-second wait; such errors and unconfirmed submissions are answered with the 502 above instead of the former 429, 503 or 500.
- Sending: the session is closed with its own 10-second limit, also after the client disconnects.
- `POST /ksef/invoice` without `X-KSeF-NIP` selects the seller's context, like `/ksef/send`; a seller without a configured context returns 404.
- `invoice-download/export-invoices` calls the current SDK method. The request may be sent directly or under `requestPayload`; `includeMetadata` is still accepted and has no effect, because KSeF always adds the metadata file.
- SDK calls use HTTPS and the KSeF API host of the selected environment, which also serves batch, export and UPO files.
- KSeF numbers and reference numbers follow the format documented by KSeF; other values return 400.
- **Action may be required:** Docker Compose now publishes the API on `127.0.0.1` by default. If other hosts connect to it directly, set `KSEF_API_BIND=0.0.0.0` in `.env`.
- Docker Compose passes every documented setting to the services, including `GATEWAY_LICENSE`, `TRUSTED_PROXY_SECRET`, `TRUSTED_PROXY_HEADER`, `PDF_SERVICE_SECRET`, `PDF_SERVICE_URL`, `KSEF_CONTEXTS_FILE` and certificate content. Values already present in `.env` take effect after the next `docker compose up`.
- AWS and Azure templates accept the proxy secret and header, license and PDF service secret as optional parameters.
- Render Blueprint generates `PDF_SERVICE_SECRET` and shares it with the PDF service. An existing value on `ksef-api` is kept; `ksef-pdf` takes that value on Blueprint sync.
- PDF service: `KSEF_ENV` accepts the same names as the API, including `PROD` and surrounding whitespace.
- PDF service error logs contain the error type and status; the message is added only for request errors whose text cannot come from the invoice.
- PDF generator: follow upstream CIRFMF release 1.1.55 (was 1.1.54). Upstream moved to i18next 27, renamed its npm package to `@akmf/ksef-pdf-generator` and declares MIT in `package.json`; the gateway builds from its sources, so generated PDFs are unaffected.

## [0.4.7] - 2026-12-25

### Added
- Friendly JSON: `vatRate: "oo"` for domestic reverse charge (`P_12=oo`, `P_13_10`, `P_18=1`); requires `buyer.nip` (#154).
- Friendly JSON: advance invoices (`type: "ZAL"` with `advance`) and settlement invoices (`type: "ROZ"` with `advanceInvoices`). The gateway computes the VAT included in the payment, lists the order, and on settlement charges only the remainder; advances listed twice or with a `vat` that does not match their rate return 400. The last of several advances that completes 100% of the order still needs raw XML (#153).

### Fixed
- Friendly JSON: `type` accepts only VAT, KOR, ZAL, ROZ and UPR. Other values, and `ZAL`/`ROZ` without their advance data, now return 400; before, they were sent with the amounts of an ordinary invoice.
- Friendly JSON: invoices with `np II` items now carry the reverse charge annotation (`P_18=1`, was `2`): under Article 100(1)(4) the buyer accounts for the tax, and Article 106e(1)(18) requires the annotation on such invoices.

### Changed
- KSeF SDK: follow upstream CIRFMF 2.11.1 (was 2.11.0), a security release: its .NET dependencies move to 10.0.16 / 11.0.1 (CVE-2026-128145, CVE-2026-136570). The SDK now requires a patched `Microsoft.Bcl.Cryptography` itself, so the gateway's own pin is removed. `System.Security.Cryptography.Pkcs`/`.Xml`, `Microsoft.AspNetCore.OpenApi`, `Mvc.Testing` and `TestHost` follow to 11.0.1. The reflected route manifest is unchanged.
- Landing: `css-select` 7 and `css-what` 8 overrides in the SVG toolchain (advisories in `css-what` and `domutils`, pulled in by Astro through svgo); they had stopped CI and the image builds.
- Landing: central announcements (`public/ogloszenia.js`) and an author line in the footer. No assets are inlined any more (the report-only CSP flagged inline scripts and `data:` fonts), and the page is no longer 22 px wider than a 390 px screen.
- Release workflow: a `vX.Y.Z` tag stops before any image is built unless `CHANGELOG.md` has a non-empty `## [X.Y.Z]` section.
- READMEs no longer repeat versions and counts of the SDK, the PDF generator and pdfmake (they went stale: pdfmake, the .NET badge); they point to `vendor/nuget/`, the `pdf-service/lib` submodule and this CHANGELOG. The .NET badge shows 11.

## [0.4.6] - 2026-12-18

### Changed
- PDF generator: follow upstream CIRFMF release 1.1.54 (was 1.1.48). A descriptive payment term (`TerminOpis`) is now labelled ("Ilość: 14, Jednostka: dni, Zdarzenie początkowe: …") instead of three bare values, and the payment link (`LinkDoPlatnosci`) is clickable in the PDF (it had no link annotation). Upstream also replaced its JSON translation files with TypeScript modules and moved to Vite 8 / Vitest 5 (build tooling the gateway does not use). A test pins both payment fixes (fails on 1.1.48). README now names the pdfmake version actually shipped in the image (0.3.14, was stated as 0.3.12).

## [0.4.5] - 2026-12-11

### Changed
- KSeF SDK: follow upstream CIRFMF 2.11.0 (was 2.10.0). Reflection discovers 75 methods in 15 groups: five additions (`internal-ids`: create, query, update; `ksef-token/get-ksef-token-limits`; `invoice-download/get-invoice-with-response`, which returns the invoice XML with the KSeF response headers and, being in a `safe` group, is exposed by default: 21 routes). Breaking, only for those who enabled it: `certificate/get-certificate-enrollment-data` now also requires `contextIdentifierType` and `contextIdentifierValue`.
- Security: `Microsoft.Bcl.Cryptography` is pinned to 11.0.1; the 10.0.2 pulled in transitively has a high severity advisory (GHSA-jhxf-6qff-p2jg).
- KSeF SDK: follow upstream CIRFMF 2.10.0 (was 2.9.0.1). Reflection now discovers 70 methods (was 64): six additions, nothing removed or changed (`ksef-token`: `approve-ksef-token`, `generate-/get-/query-ksef-token-rev2`; `authorization`: `get-auth-status-rev2`; `active-sessions`: `get-active-sessions-rev2`). None of them is in the default `safe` set; the approved route manifest, the route-count tests and the OpenAPI path count (74 to 80) are updated. The three tools (`TokenGenerator`, `CertGenerator`, `InvoiceDemo`) now use the rev2 operations (`GetAuthStatusRev2Async`, rev2 token generation and status), because the old ones are marked obsolete and go away on 15.06.2027 (auth status) and 30.09.2027 (tokens); the token generator was verified end to end on KSeF TEST.
- Dependencies: pdf-service and landing npm updates (#227), Docker base-image digests (#226).

## [0.4.4] - 2026-11-17

### Changed
- .NET 11: the API, tests and tools target `net11.0`; Docker images use the .NET 11 SDK and ASP.NET runtime; CI uses the .NET 11 SDK; `Microsoft.AspNetCore.OpenApi`, `Mvc.Testing` and `TestHost` are 11.0.0. The AWS Lambda image keeps building the same code for `net10.0` (AWS has no .NET 11 Lambda base image yet). .NET 11 adds an overload of `CryptographicOperations.FixedTimeEquals`; the reflection test now selects the byte-span overload explicitly.
- Dependabot: the base-image major ignore rule is gone (we follow upstream); majors and PRs that edit workflow files are no longer pinged to the owner, the maintaining agent tests and merges them. Updates: `System.Security.Cryptography.Pkcs`/`.Xml` 11.0.0 (all projects), `Scalar.AspNetCore` 3.0.1, Docker base-image digests, `trufflehog` 3.99.9, `i18next` 27.
- Landing: TypeScript 7.0.2 (was 6). `@astrojs/check` and the `check` script are removed: `astro check` refuses TypeScript 7 and nothing ran it in CI. Type-checking `.astro` files returns through `@astrojs/ts-content-mapper` once TypeScript 7.1 is stable. Clean `npm ci`, audit and build pass.
- Test project and InvoiceDemo: `System.Security.Cryptography.Pkcs` and `.Xml` 11.0.0 (were 10.0.15). 801 unit tests pass and the tool builds.
- CI: Dependabot PRs now run the .NET build with unit tests and the Docker image builds before the self-merge (they were skipped, so NuGet and base-image updates merged unchecked); an update that edits workflow files gets one `@owner` comment instead of a failed merge.
- Release workflow: after a `v*` tag passes tests, smoke and signing, the production services are rolled out automatically to the same signed image digests through Render deploy hooks; the services follow the `latest` image tag, so a manual redeploy in Render cannot roll production back (GitHub environment `production`).

## [0.4.3] - 2026-11-09

### Changed
- KSeF SDK: follow upstream CIRFMF 2.9.0.1 (was 2.9.0), a maintenance release: NuGet dependencies updated to current stable versions, known vulnerabilities in transitive packages removed, QR label drawing moved to the current SkiaSharp API (the gateway does not call it), new `CertificateSerialNumber` validation pattern. The reflected route/signature manifest of the SDK is unchanged.
- PDF generator: follow upstream CIRFMF release 1.1.48 (was 1.1.46). Invoice PDFs now carry generator metadata (Producer = generator name and version, Creator); upstream also added a watermark for PEF invoices and UPO, which the gateway does not use. A test pins the metadata so a future upstream change is noticed.
- Dependabot: every non-major update (patch, minor, Docker digest, submodule) now merges itself once CI is green; a red CI leaves one `@owner` comment on the PR instead of a silent open PR; majors stay for review. Removed `CODEOWNERS` (no branch protection used it; it only requested the owner's review on every PR and mailed them).

## [0.4.2] - 2026-10-28

### Changed
- Dependabot: group patch/minor updates per ecosystem and Docker base-image digests into single PRs, ignore base-image majors, mute TypeScript 7 for the landing until Astro supports it, and merge green patch PRs from the workflow itself (`gh pr merge --auto` needs branch protection this repo does not use, so it failed on every patch PR).
- Dependency updates: `pdfjs-dist` 6 (tests only), `i18next` 26 (typing shim for the vendored PDF library), `dotnet/aspnet` base image digest, `actions/download-artifact` 8 (runs only on release tags), `trufflehog` 3.99.7, `motion` 14.6.
- PDF service image and its CI job now run on Node 26 LTS (previously Node 22).
- Bump `Amazon.Lambda.AspNetCoreServer.Hosting` 1.10.0 -> 2.2.1 (AWS Lambda image). 2.0 only drops .NET 6 targets (the gateway is .NET 10); `AddAWSLambdaHosting(LambdaEventSource.HttpApi)` is unchanged. Verified with the Lambda runtime interface emulator (`/health` 200, API-key gate 401).
- The upstream-change monitor now runs daily and mentions and assigns the repository owner, so GitHub actually sends a notification (previously a bot-opened issue and its comments were silent).
- Fix the Quick Start for first-time installs: send examples with the generator's NIP (`jq` one-liners), export the variables, document `output/test-token.*`, how to reach the gateway from a containerized n8n, and that the alert workflow must be active.
- Add an agent guide for deployment, gateway usage, n8n email notifications and post-deploy checks.
- Send one configurable SMTP email with a PDF attachment per received invoice in the EN/PL n8n examples; commit the checkpoint only after successful delivery of the batch.

### Added
- Add EN/PL n8n error-alert SMTP templates with bounded, redacted error summaries and setup instructions.

## [0.4.1] - 2026-10-26

### Fixed
- The `latest` image tag now follows release tags only; `main` keeps its own tag (previously `latest` also moved on every push to `main`, i.e. to unreleased code).

### Changed
- Build no longer needs a GitHub token: the MIT-licensed KSeF SDK 2.9.0 is vendored as a local NuGet feed.
- Select WooCommerce buyer identity and VAT rate by country, with configurable order meta keys and goods defaults (0 WDT / 0 EX); skip invalid buyers before sending in both EN/PL templates.
- Live KSeF TEST scenarios for foreign buyers and discounts (`Cadence=Nightly`) run in the nightly regression only, so pushes no longer exhaust the hourly session quota.

## [0.4.0] - 2026-10-25

### Changed
- Extend live TEST invoice coverage to foreign buyers, WDT and line discounts; report send quota unblock times without retrying submissions.

- Select Sellf buyer identity and VAT rate by country (PL/EU/non-EU), normalize business IDs, and skip invalid buyers/configuration before sending; keep EN/PL templates synchronized.

- Document production deployment on Render from the signed, digest-pinned GHCR image (no `GITHUB_PAT`, release goes live only on a digest change).

### Added
- Support EU VAT, other tax IDs and unidentified buyers in friendly invoices, plus separate 0% WDT/export summaries, validation and OpenAPI contracts.
- Support optional net line discounts (`items[].discount`, FA(3) `P_10`) with validation, discounted totals, and PDF coverage.

## [0.3.0] - 2026-10-24

### Added
- Regression suite: host contracts and route coverage matrix, quota-aware shared TEST fixture, nightly CI, published-image smoke gate and local `test-full.sh --all`.
- Failing dependency audit gates; pin patched CMS/XML signature packages to 10.0.13 in tests and tools.
- Support exempt (`zw`) and outside-territory (`np I`/`np II`) friendly invoice rates, statutory exemption basis, and `KOR` invoices with signed line differences and original-invoice references.
- Approve the complete reflected SDK 2.9.0 route/signature manifest in tests; SDK contract changes require explicit review and a changelog entry.

### Security
- Add `Cache-Control: no-store` and `X-Content-Type-Options: nosniff` to API and PDF service responses, including errors; exempt health and API documentation.
- Validate JSON-to-XML names and compact metadata, escape attribute values, and cap JSON depth at 100 and values at 100,000 before serialization.
- Add optional SHA-256 client API keys scoped to NIPs, filtered diagnostics and safe SDK routes; preserve the administrator key and fail-closed configuration.
- Pin container base digests and Azure release tags; expand Dependabot coverage to Docker, submodules, tests and tools with authenticated NuGet access.
- Gate image publication on CI for the same ref, attach SPDX SBOMs and sign image digests with keyless cosign.
- Pin all external GitHub Actions to verified commit SHAs.
- Add private vulnerability reporting, ownership templates and third-party license notices in API/PDF images.
- Return minimal public health status and generic server errors with logged correlation IDs.
- Dependency updates resolving 5 advisories in the PDF service.
- Dependency updates resolving 39 advisories across the PDF service and landing page.
- Harden commercial n8n templates with credential/environment secrets, strict raw-body HMAC verification, bounded deduplication and conservative send retries; document static-data durability limits.
- Fix licensing trust endpoints to Sellf HTTPS URLs; bound JWKS/CRL requests to 10 seconds and dispose responses.
- **BREAKING (v0.3.0):** expose only invoice sending/receiving SDK groups by default. Use `KSEF_SDK_ENDPOINTS` for explicit groups/methods or opt into `all` (including token, permission and certificate administration); hidden routes are absent from routing and OpenAPI.
- API and PDF containers run as non-root users; the API retains read access to Render Secret Files. PDF errors return concise JSON without internal messages or stack traces.

### Changed
- Upgrade the PDF generator to CIRFMF release 1.1.46, initialize bundled Polish translations and retain pdfmake 0.3 Promise rendering; verify invoice amounts, zero totals, pagination and environment QR links from real PDF content.
- Migrate the API, tests, tools, CI, and container deployments to .NET 10 LTS while retaining the OpenAPI 3.0 contract and KSeF SDK 2.9.0.
- Pin all NuGet PackageReference versions in the API, tests, and tools to their currently resolved versions, including KSeF SDK 2.9.0.
- PDF image installs production dependencies only (`tsx` remains a runtime dependency) and sets `NODE_ENV=production`.

### Fixed
- Restore commercial n8n webhook secret fallback for default n8n 2.x/Cloud; prefer environment secrets and document Configuration export exposure.
- Fix InvoiceDemo compilation against KSeF SDK 2.9.0; compile all tools during Docker builds and gate them in CI.
- Align bilingual invoice examples and landing claims with API contracts; validate documentation DTOs and FA(3) fixtures in tests.
- Document deployment parameters, troubleshooting, digest-based rollback, secret rotation and backups.
- Bind chunked JSON bodies on SDK routes, return 400 for invalid JSON or missing required arguments, and limit whole-body binding to a single composite business parameter.
- Validate friendly invoice fields before KSeF calls; dispose PDF HTTP resources, propagate cancellation, bound upstream time to 60 seconds by default and limit concurrent PDF renders.
- Preserve full order IDs, convert Sellf gross to net, and include WooCommerce shipping/fees without premature unit-price rounding; add offline n8n tests to CI.
- Serialize per-NIP token authentication and refresh, publish immutable snapshots, refresh at 80% of actual lifetime, and preserve valid tokens on transient refresh failures without swallowing cancellation.
- Count each SDK HTTP attempt against per-NIP operation budgets (anonymous calls per IP), honor upstream Retry-After, update session-close/export limits, and exclude local diagnostics regardless of route casing.
- Apply current Multi-NIP license permissions at each context lookup; revoke and restore additional NIPs without restart and keep status counts current.
- Poll sent invoices by KSeF status code with a 60-second deadline; preserve rate-limit/cancellation errors, always attempt session cleanup, and pass the SDK public key selector.
- Use commercial rounding (midpoints away from zero) for invoice line net amounts and VAT summaries.
- Derive invoice gross totals from the same per-rate net and VAT summaries, fixing discrepancies for small line amounts.
- Emit schema-valid domestic 0% VAT fields (`P_13_6_1` and line `0 KR`, without `P_14_6`); document raw XML for WDT and exports.
- Restore clean landing installs by using TypeScript 6, compatible with `@astrojs/check`; build the landing in CI, including Dependabot PRs.
- Stabilize PDF service tests with per-test ephemeral IPv4 servers and restore environment variables without leaking the string `"undefined"`.
- Derive PDF invoice QR verification hosts from the shared KSeF environment (TEST/DEMO/PRODUCTION/PRD), preserving explicit `KSEF_QR_URL` overrides.
- Validate and normalize `KSEF_ENV` at startup (including production aliases `PRD`/`PROD`); reject unknown values instead of silently using TEST, and report the canonical environment in authenticated `/ksef/status`.
- Validate `X-KSeF-NIP` before rate limiting (400 for malformed/multiple values); reject unconfigured header or selected seller NIPs with 404 before allocating token state or logging their values.
- `POST /ksef/send/json` always returned 401: it called the gateway's own `http://localhost:8080/ksef/send` without `X-Api-Key` (and only worked on port 8080). It now uses the same in-process code path as `/ksef/send`. Regression test added (red on the old code: `Unauthorized`, green on the new)

## [0.2.1] - 2026-10-23

### Security

- Docker images: the build-time GitHub PAT (`read:packages`, used to restore the CIRFMF SDK from GitHub Packages) was passed as a build argument, so BuildKit recorded its value in the public provenance attestation of the published `ksef-gateway-api` images (up to v0.2.0 and `latest` until 2026-10-23). The token has been revoked and replaced. The Dockerfiles (API, Lambda, tools) now take it as a BuildKit **secret** (`--secret id=GITHUB_PAT,env=GITHUB_PAT`), never promote it to `ENV`, and CI/publish workflows pass it as a secret instead of a build argument. `--build-arg GITHUB_PAT=...` still works as a fallback for builders without secret support (Render, SAM). If you built or pushed your own images with the old Dockerfiles, rotate the PAT you used.

### Fixed

- `pdf-service/Dockerfile`: `npm install` without the lockfile crashed (`Cannot read properties of null (reading 'edgesOut')`), so the PDF image failed to build - on Render every PDF-service deploy since 2026-09-23 ended in `build_failed` while the old build kept serving. Now copies `package-lock.json` and runs `npm ci` (reproducible)
- `examples/n8n/receive-invoices*.json`: the checkpoint was never read back - `Get Checkpoint` and `Save Checkpoint` used the `node` static-data scope, which is private to each node, so every run re-fetched the last 30 days. Now uses the `global` scope
- `examples/n8n/receive-invoices*.json`: the checkpoint is committed only after the PDFs were downloaded, saved and notified (a failure midway used to skip the batch); timeouts/retries on the HTTP nodes; PDFs downloaded one at a time (the gateway rate-limits `invoices/get`); the gateway API key is a Header Auth credential instead of plain text in the workflow

### Changed

- Dependency updates merged since 0.2.0 (npm: pdf-service, landing)

### Added

- `examples/n8n/receive-invoices*.json`: wake loop for Render's free tier (`/health` of the gateway and the PDF service, 30 s retries), optional `pdfServiceUrl`; fails on purpose after 6 polls in a row so an Error Workflow can alert you
- Docs: license verification details (domain not checked) and that a `GATEWAY_LICENSE` change on Render needs a deploy

## [0.2.0] - 2026-07-01

### Added

- Multi-NIP support - `TokenPool`/`ContextProvider` manage one auth context per NIP, `X-KSeF-NIP` header selects which one a request uses; verified live with several distinct certificates (not just tokens or one shared certificate) authenticating independently for different NIPs
- Multi-NIP license gating - running more than one NIP requires a `GATEWAY_LICENSE` (one-time purchase, [Sellf](https://sellf.techskills.academy/p/ksef-gateway-multi-nip)), verified fully offline (ECDSA P-256, JWKS + k-anonymity revocation check); a single NIP stays free forever
- `POST /ksef/invoice` - friendly JSON invoice input (`{seller, buyer, items}`) with automatic VAT calculation and XML generation, no XML knowledge required
- Certificate-based authentication (X.509 + XAdES signing) as an alternative to `KSEF_TOKEN` - as a file path or as PEM content (for platforms without file mounts, e.g. AWS Lambda/Azure Container Apps)
- `GET /ksef/invoices/received` and `/received/new` - browse or poll for invoices received as buyer, without needing the KSeF number upfront
- `GET /ksef/invoices/issued` - the seller-role mirror, browse invoices you sent
- Gateway API-key authentication (`GATEWAY_API_KEY` / `X-Api-Key` header) - fails closed, protects every endpoint except `GET /health`
- Client-side rate limiting and circuit-breaker handling with proper `429`/`503`/`502` responses (`Retry-After`) instead of a flat `500`
- Deployment templates for Render (one-click), AWS Lambda, and Azure Container Apps
- Public live demo on Render - try the gateway with zero setup (README "Try the Live Demo", landing page CTA, `bruno/environments/demo.bru`)
- `tools/CertGenerator` and `tools/TokenGenerator` - one-command TEST credential generators
- Bruno API client collection, plus CI integration tests running against a live gateway
- Landing page (Astro, Cloudflare Pages)
- Ready-to-import n8n workflow examples (Sellf, WooCommerce, receive-invoices) in English and Polish
- `pdf-service` test coverage (0 → 34 tests) and its own CI job - previously never built or tested in CI
- Dependabot with auto-merge for patch updates
- TruffleHog secret scanning (CI and pre-commit)

### Changed

- License: MIT → AGPL-3.0
- CI integration tests mint a fresh, disposable KSeF test token per run instead of reusing a static secret - avoids accumulating rate-limit history across months of runs

### Fixed

- `ContextProvider` now warns when more than one KSeF auth method (token, certificate path, certificate content) is configured for the same NIP, instead of silently picking one with no indication anything was ambiguous

## [0.1.0] - 2026-03-25

### Added

- Auto-discovery of 60+ SDK endpoints via .NET reflection
- Token-based KSeF authentication with background refresh
- Scalar API documentation at `/scalar/v1`
- Health and status endpoints (`/health`, `/ksef/status`)
- PDF service sidecar (scaffold, CIRFMF ksef-pdf-generator integration pending)
- Docker Compose one-command setup
- Error handling middleware (KsefApiException, KsefRateLimitException)
- Support for TEST, DEMO, and PRODUCTION KSeF environments
