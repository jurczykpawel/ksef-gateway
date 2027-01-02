# Examples

Three representations of one shared invoice fixture. Each uses a different input contract.

Run from the repository root. Export `GATEWAY_API_KEY` matching the gateway, and set `KSEF_NIP`. Replace the demo NIP `3202004132` in all fixtures with your context NIP and update party details, dates and invoice number before sending. The simple DTO is the shared documentation fixture; the other files encode the same invoice in FA(3). Send each representation with a distinct invoice number to avoid duplicates.

## Setup

```bash
# 1. Start gateway
docker compose up

# 2. Replace demo NIP 3202004132 in example files with your NIP from .env
# Or just run the test script which does it automatically:
KSEF_NIP=3270165758 ./examples/test.sh
```

## Option 1: XML (`POST /ksef/send`)

Full control. You provide complete FA(3) XML.

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/send \
  -H "Content-Type: application/xml" \
  --data-binary @examples/invoice.xml
```

**File:** [invoice.xml](invoice.xml)

**When to use:** Your system already generates FA(3) XML, or you need features not covered by the other formats (attachments, special annotations).

## Option 2: JSON - xml-js format (`POST /ksef/send/json`)

JSON structure mirrors XML 1:1. When FA(3) XSD changes, adapt the input data and validate the generated XML.

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/send/json \
  -H "Content-Type: application/json" \
  -d @examples/invoice.json
```

**File:** [invoice.json](invoice.json)

**When to use:** You want JSON but need access to ALL FA(3) fields. Structure follows [xml-js compact format](https://www.npmjs.com/package/xml-js#compact-notation) - every XML element becomes `{ "_text": "value" }`, attributes go in `{ "_attributes": { ... } }`.

## Option 3: Friendly JSON (`POST /ksef/invoice`)

Intuitive structure with auto-calculated totals. Gateway builds the XML for you.

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/invoice \
  -H "Content-Type: application/json" \
  -d @examples/invoice-simple.json
```

**File:** [invoice-simple.json](invoice-simple.json)

**When to use:** Standard VAT invoices, exempt/outside-territory/reverse charge rates, corrections expressed as signed differences, and advance ([invoice-advance.json](invoice-advance.json)) and settlement ([invoice-settlement.json](invoice-settlement.json)) invoices. Gateway auto-calculates net/VAT/gross totals per VAT rate, fills headers and annotations. Covers ~90% of use cases.

**Foreign currency invoices** — [invoice-foreign-currency.json](invoice-foreign-currency.json) uses the three items from the [Ministry of Finance example](../pdf-service/test/fixtures/mf-fa3-eur.xml). With `"currency": "EUR"` and `"exchangeRate": 4.5005`, VAT on EUR 13,560 net is EUR 3,118.80 and PLN 14,036.16. Replace the example rate with the issuer's rate in PLN per EUR before sending.

**Auto-calculated fields:**
- `P_11` (net value per line) = quantity x unitPrice
- `P_13_1` / `P_14_1` (net/VAT totals for 23%) - grouped by VAT rate
- `P_14_1W`, `P_14_2W`, `P_14_3W` (VAT in PLN for 23%, 8%, 5% respectively) on foreign currency invoices
- `P_15` (gross total)
- `Naglowek` (form code, variant, timestamp)
- `Adnotacje` (standard defaults)

**Payment methods:** `transfer` (6), `cash` (1), `card` (2), `bon` (3), `check` (4), `credit` (5), `mobile` (7), `other` (requires `methodDescription`)

`paid` defaults to `true` and then requires `date`. Quantities take up to 6 decimal places and unit prices up to 8.

## Response

All three endpoints return the same response:

```json
{
  "success": true,
  "data": {
    "ksefNumber": "1234567890-20260324-ABC123000000-05",
    "status": "accepted",
    "statusDescription": "Sukces",
    "sessionReferenceNumber": "20260324-SO-...",
    "invoiceReferenceNumber": "20260324-EE-..."
  }
}
```

## After sending

```bash
# Download invoice XML from KSeF
curl -H "X-Api-Key: $GATEWAY_API_KEY" "http://localhost:8080/ksef/invoice/$KSEF_NUMBER"

# Download PDF with QR code (one call)
curl -H "X-Api-Key: $GATEWAY_API_KEY" -o faktura.pdf "http://localhost:8080/ksef/invoice/$KSEF_NUMBER/pdf"
```

A send response with HTTP 502 and `data.status: "unknown"` means the result is not known yet. Check it before sending again:

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -X POST http://localhost:8080/ksef/session-status/get-session-invoice \
  -d '{"sessionReferenceNumber":"...","invoiceReferenceNumber":"..."}'
```

See the main README for `invoiceReferenceNumber: null` and rejected invoices.

## Multi-NIP

If you manage multiple firms, the gateway auto-selects the context by seller NIP from the invoice. Or set it explicitly:

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/send \
  -H "Content-Type: application/xml" \
  -H "X-KSeF-NIP: $KSEF_NIP" \
  --data-binary @examples/invoice.xml
```

List configured contexts:
```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" http://localhost:8080/ksef/contexts
```

## Test script

Runs all examples end-to-end, assigning distinct invoice numbers for XML, xml-js and DTO sends:

```bash
KSEF_NIP=3270165758 ./examples/test.sh
```

Expected output:

```
=== KSeF Gateway Test ===

1. Health check
{ "status": "ok", "discoveredEndpoints": 60, "authenticated": true, ... }

2. Gateway status
{ "success": true, "data": { "mode": "single-nip", "contexts": [...] } }

3. Configured contexts
{ "success": true, "data": [{ "nip": "3270165758", "authenticated": true }] }

4. Send invoice (XML)
   POST http://localhost:8080/ksef/send
{ "success": true, "data": { "ksefNumber": "3270165758-...", "status": "accepted" } }

5. Send invoice (JSON - xml-js format)
   POST http://localhost:8080/ksef/send/json
{ "success": true, "data": { "ksefNumber": "3270165758-...", "status": "accepted" } }

6. Send invoice (friendly JSON)
   POST http://localhost:8080/ksef/invoice
{ "success": true, "data": { "ksefNumber": "3270165758-...", "status": "accepted" } }

7. Download invoice XML
   GET http://localhost:8080/ksef/invoice/3270165758-...
<?xml version="1.0" encoding="utf-8"?>
<Faktura xmlns="http://crd.gov.pl/wzor/2025/06/25/13775/">
   ...

8. Download invoice PDF
   GET http://localhost:8080/ksef/invoice/3270165758-.../pdf
   Saved to /tmp/ksef-test-invoice.pdf (32100 bytes)

=== Done ===
```

Each invoice send (steps 4-6) takes ~30-60 seconds because the gateway opens a session, encrypts, sends, closes, and polls for the KSeF number.

The PDF (step 8) contains the official KSeF layout with QR verification code.

## Exempt invoices and corrections

- [invoice-exempt.json](invoice-exempt.json): `vatRate: "zw"` with the required Polish statutory `exemptionBasis`.
- [invoice-correction.json](invoice-correction.json): `type: "KOR"`, reason, original invoice reference (outside KSeF), and a -10 net difference at 23%.

Replace `SELLER_NIP` with your configured NIP. Send either file using:

```bash
curl -X POST http://localhost:8080/ksef/invoice \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d @examples/invoice-exempt.json
curl -X POST http://localhost:8080/ksef/invoice \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d @examples/invoice-correction.json
```
