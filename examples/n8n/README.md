# n8n Integration Workflows

Example n8n workflows for connecting e-commerce platforms to KSeF Gateway - both sending invoices out and pulling received ones in.

Each workflow ships in two languages - the logic is byte-identical, only the sticky-note text differs:

- `*.json` - English sticky notes
- `*-PL.json` - polskie sticky notes (node names and code stay English either way)

Import whichever file matches your preference (n8n → Workflows → Import from File).

**Foreign currency orders with Polish VAT.** For an order in a currency other than PLN with a 23%, 8% or 5% line, the WooCommerce and Sellf templates set `exchangeRate` themselves: the average NBP rate (table A) published for the last working day before the payment date (art. 31a(1) of the Polish VAT Act), read from `api.nbp.pl` without a key. WooCommerce takes the payment date from `date_paid`, or today when it is missing; Sellf uses the day of the purchase webhook. If there is no such rate (NBP unreachable, a currency outside table A, or a rate with more than 6 decimal places), the run stops before the invoice is reserved and nothing is sent: deliver the webhook again or issue that invoice manually. If you settle VAT by another permitted method (e.g. ECB rates or income tax rules), replace **Get NBP Rate** and **Add Rate**.

## Receive & Download Invoices

**Files:** `receive-invoices.json` / `receive-invoices-PL.json`

For finding out what's been issued *to* you - KSeF has no email/webhook notifications, so this polls instead. See [Receiving Invoices](../../README.en.md#receiving-invoices) ([PL](../../README.md#odbieranie-faktur)) in the main README for the underlying endpoints.

### What it does

1. Runs on a schedule (every 20 minutes by default)
2. **Wakes the services** - calls `/health` on the gateway (and the PDF service) and retries every 30 s, up to 8 times. Only matters on Render's free tier, where services sleep after ~15 minutes and the first request gets an error page; elsewhere it passes straight through
3. Reads the last checkpoint from the workflow's own static data (first run: the gateway returns the last 30 days)
4. Calls `GET /ksef/invoices/received/new?since=<checkpoint>`
5. *Remembers* the new `nextSince` - it is only **committed after the PDFs are downloaded, saved and notified** (or immediately when nothing new came back). A failed poll or a failure midway leaves the checkpoint untouched, so nothing is skipped; the same window is retried (at-least-once: a notification can repeat after a failed run, an invoice is never lost)
6. For each new invoice, downloads its PDF (`GET /ksef/invoice/{ksefNumber}/pdf`, one at a time - the gateway allows 16 `invoices/get` per minute) and saves it to disk
7. Sends one SMTP email per invoice using **Send Email**, with its KSeF number, seller, issue date, gross amount/currency and the PDF attached
8. After 6 failed polls in a row (~2 h) the run fails on purpose - set an **Error Workflow** in the workflow settings to get alerted

### Setup

1. **Import workflow** - n8n → Workflows → Import from File → select `receive-invoices.json` (or the `-PL` variant)
2. **Create a credential** - *Header Auth*, name `X-Api-Key`, value = your gateway's `GATEWAY_API_KEY` (see [Security](../../README.en.md#security) in the main README). Select it on the two HTTP Request nodes (`Get New Invoices`, `Download Invoice PDF`; the `Wake` nodes need no key). The key is deliberately **not** stored in the workflow JSON
3. **Edit the "Configuration (EDIT ME)" node**:
   - `ksefGatewayUrl` - your KSeF Gateway base URL
   - `ksefNip` - the NIP whose inbox to poll (sent as `X-KSeF-NIP`)
   - `ksefInvoicesDir` - where to save downloaded PDFs on the n8n host. The folder must **exist**, be writable by the n8n user, and lie inside n8n's allowed file path (default `~/.n8n-files`, controlled by `N8N_RESTRICT_FILE_ACCESS_TO`) - otherwise `Save PDF To Disk` fails with *Access to the file is not allowed*. The default value assumes the official Docker image (`/home/node/.n8n-files/ksef-invoices`; create it first)
   - `pdfServiceUrl` - only on Render's free tier: the public URL of the PDF service (e.g. `https://your-pdf.onrender.com`). Leave empty elsewhere
4. **Configure email** - replace `notifyEmailFrom` and `notifyEmailTo` in **Configuration (EDIT ME)** with real sender/recipient addresses (both default to the placeholder `faktury@example.com`). Create an **SMTP** credential in n8n and select it on **Send Email**
5. **Activate the workflow** in n8n. Static data is only saved in production runs (triggered by the schedule) - a manual test run does **not** move the checkpoint, so every test fetches the last 30 days again

### E-mail notification

Create an **SMTP** credential in n8n with your mail provider's host, port, TLS settings and login/password, then select it on **Send Email**. Use a sender address authorized by that provider in `notifyEmailFrom` and your destination mailbox in `notifyEmailTo`. The workflow JSON exports no SMTP credential or password; the credential must be selected after import.

**Send Email** sends **one email per invoice**. Its subject contains the KSeF number, seller name (or seller NIP when the name is empty), gross amount and currency. The plain-text body includes the KSeF number, seller name/NIP, issue date and gross amount/currency. The PDF is attached from binary property `data`, which **Download Invoice PDF** produces and **Save PDF To Disk** preserves.

The checkpoint is committed only after the entire batch has been saved and emailed. An SMTP failure stops the run before **Commit Checkpoint**, leaving the previous checkpoint intact. Delivery is **at-least-once**: when a failed run is retried, emails already sent in that window can be sent again (including when SMTP accepted a message but the response was lost). Manual test runs also repeat the window because n8n does not persist their static data. If replacing disk storage, ensure its output still carries binary `data` for the attachment.

### Customization

- **Poll interval** - default 20 minutes, matches KSeF's own rate-limit guidance (don't go below ~15 min - `query/metadata` is capped at 20 requests/hour)
- **Checkpoint storage** - uses n8n's workflow static data (scope `global` - the `node` scope is private to the node that wrote it and would never be read back); move it to a database node if you run multiple n8n instances without shared storage
- **Render free tier** - the wake loop above is enough for a poller. You do **not** need `render-keepalive.json` for this: keeping a service awake 24/7 eats the shared 750 h/month (see below)
- **Multi-NIP** - duplicate the workflow per NIP, or extend the Configuration node into a loop over several NIPs (the gateway needs a [multi-NIP license](../../README.en.md#multi-nip-licensing) for more than one)

## WooCommerce → KSeF

**Files:** `woocommerce-ksef.json` / `woocommerce-ksef-PL.json`

### What it does

1. Receives a signed WooCommerce order webhook and verifies its `X-WC-Webhook-Signature` header
2. Classifies the buyer identifier from order meta data by billing country; missing or inconsistent identifiers are skipped before reservation or HTTP
3. Builds the invoice using per-line tax totals for PL and configured goods rates for foreign business buyers
4. Sends `POST /ksef/invoice` to your KSeF Gateway
5. Returns the KSeF number (or a skip/error reason) in the webhook response

### Setup

1. **Import workflow** - n8n → Workflows → Import from File → select `woocommerce-ksef.json` (or the `-PL` variant)
2. **Edit the "Configuration (EDIT ME)" node** - fill in:
   - `ksefGatewayUrl` - your KSeF Gateway base URL
   - `sellerNip`, `sellerName`, `sellerStreet`, `sellerCity` - your company's invoicing details
3. **Configure secrets and serialization** as described in **Commercial workflow safety** below (restart n8n only when changing environment settings)
4. In WooCommerce, configure your NIP/VAT-UE checkout plugin to store the business identifier in order meta. Match `buyerIdMetaKeys` to the actual keys emitted in the webhook; plugin field names differ.
5. **Configure the WooCommerce webhook:**
   - WooCommerce → Settings → Advanced → Webhooks → Add Webhook
   - Topic: `Order completed`
   - Delivery URL: this workflow's Production URL (Webhook node)
   - Secret: the same value as `WOO_WEBHOOK_SECRET` or the Configuration `webhookSecret` fallback
6. **Activate the workflow** in n8n

### WooCommerce buyer country and identifier → fields and rate

Country comes from `order.billing.country` (trimmed, uppercase; defaults to `PL`). Configuration `buyerIdMetaKeys` is an ordered array, defaulting to `['_billing_nip', 'billing_nip', '_billing_vat_number', '_billing_eu_vat_number', '_vat_number', 'vat_number']`. The first nonempty matching order meta value wins, regardless of the order of `meta_data`. Check your NIP/VAT-UE plugin's webhook output and edit this array when it uses different keys. An invalid first identifier is skipped rather than replaced with another identifier.

| Country / identifier | Gateway buyer fields | VAT rate |
|---|---|---|
| `PL` or missing country, 10-digit NIP | `buyer.nip` (spaces, hyphens and `PL` prefix removed) | The order's VAT rates; a line without a rate gets the closest of 23%, 8%, 5% and 0% that reproduces its rounded tax, otherwise the workflow stops |
| EU other than PL, VAT ID with or without country prefix | `buyer.euVatNumber`, `buyer.address.country` | `euB2bVatRate` (default `"0 WDT"`) |
| Non-EU, including US/GB, with tax ID | `buyer.taxId`, `buyer.address.country` | `exportVatRate` (default `"0 EX"`) |
| Missing/invalid ID or country, inconsistent EU prefix or invalid configuration | No reservation or gateway POST; HTTP 200 with `skipped: true` and `reason: "pominięto: <powód>"` | No invoice |

WooCommerce defaults target **goods**, unlike Sellf's digital-product defaults. For services/digital content, change `euB2bVatRate` to `"np II"` and `exportVatRate` to `"np I"`. Both fields accept numbers `23`, `8`, `5`, `0` or strings `"np II"`, `"np I"`, `"0 WDT"`, `"0 EX"`, `"zw"`. `0 WDT` requires an EU VAT ID; `zw` requires a nonempty Configuration `exemptionBasis`, forwarded to the invoice. Invalid configuration skips the order.

Normalization follows Sellf: Greece uses address `GR` and VAT prefix `EL`; Northern Ireland uses `XI`, while `GB` follows the non-EU path. EU VAT IDs use 1–12 letters/digits/`+`/`*` after the prefix and contain a digit; conflicting EU prefixes are skipped. NIP validation checks 10 ASCII digits. Foreign tax IDs retain their spelling, trimmed, up to 50 characters. There is no VIES or tax eligibility lookup.

**Foreign B2C/OSS is outside scope**; missing identifiers are skipped, never sent as `noId`. Net prices always use post-discount `total / quantity`, without adding or deducting VAT, including shipping and fees. Valid domestic payloads keep their existing shape (no explicit address country; the gateway defaults to PL) and tax detection.

### Customization

- **VAT rates** - PL uses the order's VAT rates; a line without a rate gets the closest of 23%, 8%, 5% and 0% that reproduces its rounded tax, otherwise the workflow stops; foreign business buyers use `euB2bVatRate` / `exportVatRate` above. Line totals already include discounts, and shipping/fees become additional lines
- **Manual invoices** - the invoice gross must match `order.total` (a difference of up to 1 grosz per line is allowed), so issue the invoice by hand for orders with a gift card deducted from the total, a discount entered as a negative fee, prices rounded to whole złoty, or foreign tax that differs from the configured rate
- **Invoice number format** - defaults to `WOO/{order.id}` (full immutable order ID), edit in the **Transform to KSeF** node
- **Payment method mapping** - `cod` → cash, everything else → transfer

---

## Sellf → KSeF

**Files:** `sellf-ksef.json` / `sellf-ksef-PL.json`

For [Sellf](https://github.com/jurczykpawel/sellf) digital products platform. This is the
**source of truth** - the same two files are mirrored into the Sellf repo (`n8n/`) by a
scheduled sync there, so edit them here only.

### What it does

1. Receives a signed Sellf `purchase.completed` webhook and verifies its `X-Sellf-Signature` header
2. Checks `needsInvoice`, then classifies the business identifier and VAT rate using the invoice country
3. Builds a KSeF invoice payload from your seller details and the order
4. Sends `POST /ksef/invoice` to your KSeF Gateway
5. On success: captures the returned `ksefNumber` (ready to save to your DB)
6. On an ambiguous failure: records `uncertain` and requires manual reconciliation before resending

### Setup

1. **Import workflow** - n8n → Workflows → Import from File → select `sellf-ksef.json` (or the `-PL` variant)
2. **Edit the "Configuration (EDIT ME)" node** - fill in:
   - `ksefGatewayUrl` - your KSeF Gateway base URL
   - `sellerNip`, `sellerName`, `sellerStreet`, `sellerCity`, `defaultVatRate` - your company's invoicing details
   - `euB2bVatRate` (default `"np II"`) and `exportVatRate` (default `"np I"`) - rates for EU and non-EU business buyers
3. **Configure secrets and serialization** as described in **Commercial workflow safety** below (restart n8n only when changing environment settings)
4. **Configure the Sellf webhook** - Sellf admin → Settings → Webhooks:
   - URL: this workflow's Production URL (Webhook node)
   - Event: `purchase.completed`
5. **Activate the workflow** in n8n

### Customization

- **VAT rates** - set `defaultVatRate`, `euB2bVatRate` and `exportVatRate` in Configuration; see the buyer classification below
- **Invoice number format** - `FV/{sessionId}` (full Sellf session ID)
- **Error alerts** - inspect the final `status` response and add your own alert after **Record Send Result**

### Sellf buyer country and identifier → fields and rate

The template reads `invoice.country` and `invoice.nip` from the signed Sellf payload (extracted as `invoiceCountry` and `invoiceNip`). All business identifiers, including foreign ones, use Sellf's `invoice.nip` field.

| Country / identifier | Gateway buyer field | Configuration rate (shipped default) |
|---|---|---|
| `PL` or missing country, 10-digit NIP | `buyer.nip` (spaces, hyphens and `PL` prefix removed) | `defaultVatRate` (`23`) |
| EU other than PL, VAT ID with or without its country prefix | `buyer.euVatNumber` (uppercase, prefix added if missing) | `euB2bVatRate` (`"np II"`) |
| Non-EU, including `US` / `GB`, with a tax ID | `buyer.taxId` and `buyer.address.country` | `exportVatRate` (`"np I"`) |
| Missing/unusable ID, invalid NIP/country, or inconsistent EU prefix | No invoice or reservation; HTTP 200 with `skipped: true`, `reason: "pominięto: <powód>"` | No gateway POST |

Country codes are normalized to uppercase. The EU VAT prefix list matches FA(3) `TKodyKrajowUE`: Greece uses address `GR` and VAT prefix `EL` (`EL` input country is normalized to `GR`); Northern Ireland uses `XI`. A `GB` address follows the non-EU path; use `XI` in Sellf to select Northern Ireland's EU VAT path. EU IDs must have 1–12 letters/digits/`+`/`*` after the prefix and contain a digit; no VIES or tax eligibility lookup is performed. Conflicting EU prefixes are skipped. NIP validation checks 10 ASCII digits, without a checksum lookup.

All three rate fields are validated: numbers `23`, `8`, `5`, `0`, or strings `"np II"`, `"np I"`, `"0 WDT"`, `"0 EX"`, `"zw"`. Invalid configuration skips the invoice with a reason. The gateway additionally requires an EU VAT ID for `"0 WDT"`; for `"zw"`, add a nonempty `exemptionBasis` string to Configuration, which is forwarded to the invoice. Without these required fields the template skips the invoice.

Defaults target services/digital content sold to businesses. **Foreign B2C/OSS is outside this template's scope**; missing identifiers are skipped, never sent as `noId`. Configure rates for your transaction type; structural validation does not establish legal eligibility. Skip reasons contain no customer details; avoid logging full customer payloads in custom alert nodes.

## Commercial workflow safety (Sellf and WooCommerce)

Before activation, configure **Header Auth** with name `X-Api-Key` and value equal to `GATEWAY_API_KEY`; select this credential on **Send to KSeF Gateway**. No gateway key belongs in Configuration or exported workflow JSON.

The Code node cannot access Header Auth credentials directly. **Verify Signature** selects the signing secret in this order:

1. `$env.SELLF_WEBHOOK_SECRET` or `$env.WOO_WEBHOOK_SECRET`, when access is allowed and the value is nonempty.
2. Otherwise, `webhookSecret` in **Configuration (EDIT ME)**. Replace `your-webhook-secret` with the same secret configured at the webhook provider. This fallback works with blocked environment access, including n8n Cloud.

[n8n 2.x blocks environment access in Code nodes by default](https://docs.n8n.io/changelog/v20-breaking-changes/#block-environment-variable-access-from-code-node-by-default). Setting `N8N_BLOCK_ENV_ACCESS_IN_NODE=false` is optional, for self-hosted installations choosing environment secrets; only trusted workflow editors should have this access. Self-hosted execution runtimes/task runners also need `NODE_FUNCTION_ALLOW_BUILTIN=crypto` and a restart after environment changes. Empty/missing secrets and the shipped placeholder deny the webhook (401) with a configuration warning that does not print the secret. A nonempty environment value takes precedence even if it is a placeholder (which is rejected).

**Fallback tradeoff:** the secret in the Configuration field appears in that node's output and in workflow exports. Prefer an environment variable or your own credential-backed verification node; **do not share workflow exports containing a secret**. The template reads the fallback only inside Verify Signature and does not copy it to later node outputs, webhook responses or gateway requests. Successful/error execution saving, manual saving and execution progress saving are disabled in the templates; inspect these settings after import. Disabling execution saving does not remove the secret from the workflow definition or its Configuration output during a run.

Webhook **Raw Body** stays enabled, and Configuration preserves binary data. Verification uses `this.helpers.getBinaryDataBuffer(0, 'data')`, supporting n8n-managed binary storage. Missing raw bytes, invalid JSON, malformed hex/base64, wrong HMAC or an expired Sellf timestamp deny with 401. There is no JSON reserialization fallback. See the [official binary helper documentation](https://docs.n8n.io/code/cookbook/code-node/get-binary-data-buffer/) and [environment variable access reference](https://docs.n8n.io/code/builtin/n8n-metadata/).

### Duplicate deliveries and uncertain outcomes

**Reserve Invoice** stores up to 1,000 order keys and statuses in workflow static data (`global`), before sending. Sellf uses the full session ID; WooCommerce uses the immutable order ID, so different webhook deliveries for the same order cannot create another invoice. A repeat returns HTTP 200 with `duplicate: true`, its status and the KSeF number when known. An unresolved record is never evicted automatically; at capacity, only an old `sent` entry can be evicted. Once evicted, that old order is outside the deduplication window.

Statuses: `in_progress` before POST, `sent` after a confirmed KSeF number, `not_accepted` after exhausted health/safe rejection attempts, and `uncertain` after timeout, transport errors, gateway JSON errors or an unconfirmed response. All these records block another POST. Terminal handled outcomes return HTTP 200 (with `success: false` for failures), allowing n8n to complete normally and persist state; **200 does not imply an invoice was issued**. Monitor these results externally. Sellf no longer acknowledges before processing; provider/proxy timeouts during cold starts are possible.

**Important durability boundary:** n8n persists static data only after successful production executions, not at the line that assigns `in_progress`; manual runs do not persist it. Static data is not an atomic distributed lock. Run these templates with **production concurrency 1 on a single execution instance** (for example a dedicated regular-mode instance with `N8N_CONCURRENCY_PRODUCTION_LIMIT=1`); avoid queue/multiple-worker deployment. See [n8n static data limitations](https://docs.n8n.io/code/cookbook/builtin/get-workflow-static-data/). A process crash, cancelled execution, or workflow failure after POST can lose the reservation even with concurrency 1. These JSON-only templates cannot guarantee exactly-once invoicing across such failures. For unattended crash-safe operation, add a durable external reservation/job store with a unique order key and reconciliation before enabling retries. This is deliberately outside these database-free examples.

A gateway 502 after the invoice reached KSeF carries `data.sessionReferenceNumber` and `data.invoiceReferenceNumber` (`data.status` is `unknown` or `rejected`). These templates do not store them; read them from the gateway response if you extend the workflow. Check an unknown result with `GET /ksef/v2/sessions/{referenceNumber}/invoices/{invoiceReferenceNumber}` and both numbers, or `GET /ksef/v2/sessions/{referenceNumber}/invoices` when the invoice number is `null`.

For `uncertain`, interrupted executions or `not_accepted`: inspect KSeF and the gateway logs using the full invoice/order identifier, record any existing KSeF number, and only then manually reconcile the static-data entry. Do not delete the entry and rerun blindly. Preserve/backup workflow static data when migrating or reimporting; a fresh workflow has a fresh deduplication window.

### Cold starts and retry policy

The gateway `/health` loop has a 60-second request timeout and waits 30 seconds between attempts (9 probes maximum). Exhaustion ends without any invoice POST. POST has a **120-second timeout**, no n8n automatic retry, and at most **two additional attempts** only for:

- HTTP 429 with a valid `Retry-After` (seconds or HTTP date) between 0 and 300 seconds; wait at least 1 second.
- An upstream HTTP 503 with an empty or HTML body; wait 5, then 10 seconds. This assumes your reverse proxy produces these responses **before forwarding**. Disable this retry branch if your proxy can return HTML 503 after forwarding a request.

Gateway JSON 503, 502, timeouts and transport failures are **uncertain** and never retried automatically. Waiting does not clear the reservation, and repeated webhook delivery never invokes the retry loop. The optional PDF service is not called by these issuing workflows and is not woken.

### Amounts and supported orders

Sellf `order.amount` is the amount charged, in minor units. When available, `order.netTotal` (also minor units) supplies the net amount, including zero. Otherwise numeric rates use `gross / (1 + selectedRate / 100)`, rounded to cents; `"np I"` / `"np II"` use `netAmount ?? amount` without VAT addition or deduction (the other nonnumeric rates also have zero VAT). Domestic numeric-rate behavior is unchanged. Set the three rate fields to the actual rates for your sales. This single-product template assumes one VAT rate and a two-decimal currency: baskets with bumps/mixed tax rates or other currency minor units require explicit per-line mapping before use.

WooCommerce uses post-discount `line_items[].total` and each line's tax total, includes `shipping_lines` and `fee_lines`, and preserves `total / quantity` precision. Thus 10.00 net across 3 units stays 10.00 after line rounding instead of 9.99. It does not subtract coupons a second time. Domestic detected VAT rates are 23/8/5/0; foreign business rates follow Configuration above. Review unusual tax classes, mixed taxes on one line, refunds and credit notes separately.

Run the offline harness with `node --test "examples/n8n/test/*.test.mjs"` (also runs in CI). It checks code with mocked n8n helpers and workflow graph structure; live import/runner and provider timeout validation remain deployment checks.

## Render keep-alive (stop free services spinning down)

**File:** `render-keepalive.json`

Only relevant if you deployed on **Render's free tier**. Free web services spin down after 15 minutes with no traffic and take ~1 minute to wake on the next request. This workflow pings `/health` on a schedule so the service stays warm - useful when a slow first response would hurt (e.g. a public demo).

### What it does

1. Runs on a schedule (default: every 10 minutes, **Mon-Fri 07:00-19:00** in your n8n's timezone)
2. Reads the list of health URLs from the "Configuration (EDIT ME)" node
3. Sends `GET <url>/health` to each (no API key needed - `/health` bypasses every gate), ignoring failures so a cold-start timeout doesn't fail the run

### ⚠️ Read this before widening the schedule

Render gives each **workspace** 750 free instance-hours **per month, shared across all your free services** - and spun-down time doesn't count. Keeping one service awake 24/7 is already ~730h (almost the whole budget). Keeping **two** services awake around the clock (~1460h) blows past 750, and Render **suspends** your free services until the next month. That's why the default schedule is work-hours-only (~290h/service/month). Widen it only if you've got the hours to spare - or put the service on a **paid** plan, which never sleeps (then you don't need this workflow at all).

For a demo that must feel instant 24/7, free tier can't do it for two services no matter how you schedule it - host it on an always-on box (a small VPS you already run) or a paid instance instead.

### Setup

1. **Import workflow** - n8n → Workflows → Import from File → select `render-keepalive.json`
2. **Edit the "Configuration (EDIT ME)" node** - set your gateway's public `…onrender.com/health` URL (and uncomment the PDF service line if you render PDFs)
3. **Adjust the schedule** if needed - the trigger uses a cron expression (`*/10 7-19 * * 1-5`) in your n8n's timezone
4. **Activate the workflow** in n8n


## Error alert (e-mail)

**Files:** [`error-alert.json`](error-alert.json) / [`error-alert-PL.json`](error-alert-PL.json) — identical logic; only sticky notes are translated.

1. In n8n, choose **Import from File**, import either file and save the workflow.
2. Open **Configuration (EDIT ME)** and replace `alertEmailFrom` and `alertEmailTo` (`@example.com` placeholders). Set `n8nBaseUrl` to your n8n editor's HTTP(S) base URL, including any subpath, if you want execution links. Empty means **no link**, even when the trigger supplies one.
3. On **Send Email**, create/select your **SMTP credential**. The JSON intentionally contains empty `credentials`; SMTP passwords belong in n8n credentials, never in Configuration or exports.
4. In **each** workflow you want to monitor, open **Settings → Error Workflow**, select this saved alert workflow and save. Do this for `receive-invoices` and the Sellf/WooCommerce templates as well. **Activate the alert workflow too**: on n8n 2.45.4 an inactive error workflow was not executed (`Workflow … is not active and cannot be executed`). See [n8n Error Trigger documentation](https://docs.n8n.io/integrations/builtin/core-nodes/n8n-nodes-base.errortrigger/).

The chain is **Error Trigger → Configuration (EDIT ME) → Build Alert → Send Email**. Mail is plain text: workflow name, failed node name, error name/message (at most 500 characters combined), alert time in UTC, execution ID when available, and an optional execution link. Missing fields use readable fallbacks; trigger failures may have no execution ID/URL or `lastNodeExecuted`. A supplied execution URL is used only under the configured base with a recognized execution path; otherwise an available ID builds `<n8nBaseUrl>/executions/<id>`.

No node input/output data, headers, stack traces, error context or attachments are included. `X-Api-Key: …` / `X-Api-Key=…` and `Bearer …` patterns are replaced with `[REDACTED]` **before** truncation. This is a limited filter, not a guarantee that arbitrary error messages contain no personal data or secrets: keep upstream error text minimal. Execution saving is disabled in this template to reduce retention of the original trigger payload.

Error Trigger responds to **failed automatic executions**, not manual test runs or errors handled by the source workflow. In `receive-invoices`, polling failure alerts arrive only once its failure budget makes the workflow fail. Sellf/WooCommerce handled outcomes such as `uncertain`, `not_accepted`, skipped orders or `success: false` need separate result monitoring; this template does not turn them into failures. To check delivery after import, use a separate automatically triggered test workflow that deliberately fails. An SMTP outage can prevent the alert from being delivered; this example adds no retries, external monitoring or escalation.

## Running n8n next to the gateway (Docker) and testing by hand

- A containerized n8n reaches a gateway on the same machine at `http://host.docker.internal:8080` (on Linux add `--add-host=host.docker.internal:host-gateway`). Put that in `ksefGatewayUrl`.
- Minimal n8n for PDF saving: `docker run -d -p 5678:5678 -v n8n_data:/home/node/.n8n -e N8N_RESTRICT_FILE_ACCESS_TO=/home/node/.n8n-files n8nio/n8n`, then create the PDF folder inside the container (`/home/node/.n8n-files/ksef-invoices`).
- `n8n import:workflow --input=<file>` imports the workflow only. Credentials (Header Auth, SMTP) are not created or attached by it: create them in the UI and select them in the nodes, or script it with `n8n import:credentials` plus a workflow JSON that references the credential ids.
- A workflow with a Schedule Trigger can't be run from the CLI (`n8n execute` fails with "Missing node to start execution"); start it from the editor with *Execute workflow*, or temporarily add a Manual Trigger.
- On a fresh TEST account `received/new` returns nothing until an invoice is addressed to your NIP. For a quick test send yourself a self-invoice (buyer NIP = seller NIP; see the [Quick Start](../../README.en.md#4-send-your-first-invoice)).
