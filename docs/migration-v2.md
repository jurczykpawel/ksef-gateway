# Moving to `/ksef/v2`

[Polski](migration-v2.pl.md)

The routes `POST /ksef/{group}/{method}` are deprecated: they are named after methods of the SDK, while `/ksef/v2/…` mirrors the Ministry's [KSeF API](https://github.com/CIRFMF/ksef-api) one to one. **The old routes keep working.** Their removal will be announced in the [CHANGELOG](../CHANGELOG.md) beforehand, so move at your own pace.

The gateway's own routes (`/ksef/send`, `/ksef/invoice…`, `/ksef/invoices/…`, `/ksef/status`, `/ksef/contexts`) are not deprecated and remain the simple way.

## What changes

- **Requests** are those of the Ministry's documentation: put `/ksef/v2` in front of its path. The `requestPayload` wrapper is gone, and some fields of the old body move into the path or the query string. Send `X-Api-Key` and, with several companies, `X-KSeF-NIP` as before.
- **Field names and enum values** are those of the documentation. Enums are names (`"Vat"`), where the old routes answer with numbers (`0`); dates come back as KSeF wrote them; fields KSeF did not send are not added.
- **No `success`/`data` envelope:** the answer is the body of KSeF. KSeF errors keep the status and body of KSeF (the old routes turn them into 502). The gateway's own errors (e.g. 401, 403, 404) still have `success: false`.
- **KSeF statuses are unchanged:** the same `status.code` values for sessions and invoices.
- **Paging:** the token of the next page is the `x-continuation-token` header, both in the answer and in your next request, not a body field. `pageSize` and `pageOffset` go into the query string.
- **`feature`** of session opening is the `X-KSeF-Feature` header.
- **Writes:** when the connection breaks or times out after a write may have reached KSeF, the answer is 502 or 504 with `data.status: "unknown"`. Check the result before repeating the request.
- **`KSEF_SDK_ENDPOINTS`** applies to `/ksef/v2` by whole group: selecting single methods does not enable these routes. `safe` covers sessions, invoice downloads and export, and send status.

## Example: list of invoices

Before:

```bash
curl -X POST http://localhost:8080/ksef/invoice-download/query-invoice-metadata \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"requestPayload":{"subjectType":"Subject2","dateRange":{"dateType":"Issue","from":"2026-12-01T00:00:00Z","to":"2026-12-31T23:59:59Z"}},"pageOffset":0,"pageSize":50,"sortOrder":"Asc"}'
```

```
{"success":true,"data":{"hasMore":false,"invoices":[{"invoiceType":0,"issueDate":"2026-12-01T00:00:00+00:00", …}], …},"error":null}
```

After:

```bash
curl -X POST "http://localhost:8080/ksef/v2/invoices/query/metadata?pageOffset=0&pageSize=50&sortOrder=Asc" \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"subjectType":"Subject2","dateRange":{"dateType":"Issue","from":"2026-12-01T00:00:00Z","to":"2026-12-31T23:59:59Z"}}'
```

```
{"hasMore":false,"invoices":[{"invoiceType":"Vat","issueDate":"2026-12-01", …}], …}
```

## Example: session status

Before:

```bash
curl -X POST http://localhost:8080/ksef/session-status/get-session-status \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"sessionReferenceNumber":"20250625-SO-2C3E6C8000-B675CF5D68-07"}'
```

```
{"success":true,"data":{"status":{"code":200,"description":"…","details":null},"invoiceCount":1, …},"error":null}
```

After:

```bash
curl http://localhost:8080/ksef/v2/sessions/20250625-SO-2C3E6C8000-B675CF5D68-07 \
  -H "X-Api-Key: $GATEWAY_API_KEY"
```

```
{"status":{"code":200,"description":"…"},"invoiceCount":1, …}
```

## All routes

Each replacement is the address the old route calls today. The Ministry itself marks `GET /auth/sessions`, `POST /tokens`, `GET /tokens` and `GET /tokens/{referenceNumber}` as deprecated and offers `rev2` variants, whose shape differs.

| Old route | Replacement |
|---|---|
| `POST /ksef/active-sessions/get-active-sessions` | `GET /ksef/v2/auth/sessions` |
| `POST /ksef/active-sessions/get-active-sessions-rev2` | `GET /ksef/v2/auth/sessions/rev2` |
| `POST /ksef/active-sessions/revoke-current-session` | `DELETE /ksef/v2/auth/sessions/current` |
| `POST /ksef/active-sessions/revoke-session` | `DELETE /ksef/v2/auth/sessions/{referenceNumber}` |
| `POST /ksef/authorization/get-access-token` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/get-auth-challenge` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/get-auth-status` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/get-auth-status-rev2` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/refresh-access-token` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/submit-ksef-token-auth-request` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/authorization/submit-xades-auth-request` | No replacement: the gateway signs in to KSeF itself. Stop calling it and send your gateway key. |
| `POST /ksef/batch-session/close-batch-session` | `POST /ksef/v2/sessions/batch/{referenceNumber}/close` |
| `POST /ksef/batch-session/open-batch-session` | `POST /ksef/v2/sessions/batch` |
| `POST /ksef/batch-session/send-batch-parts` | No replacement: upload each part directly to its address in `partUploadRequests`, with the method and headers given there and without a token. |
| `POST /ksef/batch-session/send-batch-parts-with-stream` | No replacement, and it takes no JSON: upload each part directly to its address in `partUploadRequests`, with the method and headers given there and without a token. |
| `POST /ksef/certificate/get-certificate-enrollment-data` | `GET /ksef/v2/certificates/enrollments/data` |
| `POST /ksef/certificate/get-certificate-enrollment-status` | `GET /ksef/v2/certificates/enrollments/{referenceNumber}` |
| `POST /ksef/certificate/get-certificate-limits` | `GET /ksef/v2/certificates/limits` |
| `POST /ksef/certificate/get-certificate-list` | `POST /ksef/v2/certificates/retrieve` |
| `POST /ksef/certificate/get-certificate-metadata-list` | `POST /ksef/v2/certificates/query` |
| `POST /ksef/certificate/revoke-certificate` | `POST /ksef/v2/certificates/{certificateSerialNumber}/revoke` |
| `POST /ksef/certificate/send-certificate-enrollment` | `POST /ksef/v2/certificates/enrollments` |
| `POST /ksef/collective-identifiers/generate-collective-identifier` | `POST /ksef/v2/collective-identifiers` |
| `POST /ksef/collective-identifiers/get-collective-identifier-invoices` | `POST /ksef/v2/collective-identifiers/invoices` |
| `POST /ksef/collective-identifiers/get-collective-identifiers-by-ksef-number` | `GET /ksef/v2/collective-identifiers/ksef/{ksefNumber}` |
| `POST /ksef/collective-identifiers/query-collective-identifiers` | `POST /ksef/v2/collective-identifiers/query` |
| `POST /ksef/grant-permission/grants-authorization-permission` | `POST /ksef/v2/permissions/authorizations/grants` |
| `POST /ksef/grant-permission/grants-permission-entity` | `POST /ksef/v2/permissions/entities/grants` |
| `POST /ksef/grant-permission/grants-permission-euentity` | `POST /ksef/v2/permissions/eu-entities/administration/grants` |
| `POST /ksef/grant-permission/grants-permission-euentity-representative` | `POST /ksef/v2/permissions/eu-entities/grants` |
| `POST /ksef/grant-permission/grants-permission-indirect-entity` | `POST /ksef/v2/permissions/indirect/grants` |
| `POST /ksef/grant-permission/grants-permission-person` | `POST /ksef/v2/permissions/persons/grants` |
| `POST /ksef/grant-permission/grants-permission-sub-unit` | `POST /ksef/v2/permissions/subunits/grants` |
| `POST /ksef/internal-ids/create-internal-id` | `POST /ksef/v2/internal-ids` |
| `POST /ksef/internal-ids/query-internal-ids` | `POST /ksef/v2/internal-ids/query` |
| `POST /ksef/internal-ids/update-internal-id` | `POST /ksef/v2/internal-ids/{internalId}` |
| `POST /ksef/invoice-download/export-invoices` | `POST /ksef/v2/invoices/exports` |
| `POST /ksef/invoice-download/get-invoice` | `GET /ksef/v2/invoices/ksef/{ksefNumber}` |
| `POST /ksef/invoice-download/get-invoice-export-status` | `GET /ksef/v2/invoices/exports/{referenceNumber}` |
| `POST /ksef/invoice-download/get-invoice-with-response` | `GET /ksef/v2/invoices/ksef/{ksefNumber}` |
| `POST /ksef/invoice-download/query-invoice-metadata` | `POST /ksef/v2/invoices/query/metadata` |
| `POST /ksef/ksef-token/approve-ksef-token` | `POST /ksef/v2/tokens/{referenceNumber}/approve` |
| `POST /ksef/ksef-token/generate-ksef-token` | `POST /ksef/v2/tokens` |
| `POST /ksef/ksef-token/generate-ksef-token-rev2` | `POST /ksef/v2/tokens/rev2` |
| `POST /ksef/ksef-token/get-ksef-token` | `GET /ksef/v2/tokens/{referenceNumber}` |
| `POST /ksef/ksef-token/get-ksef-token-limits` | `GET /ksef/v2/tokens/limits` |
| `POST /ksef/ksef-token/get-ksef-token-rev2` | `GET /ksef/v2/tokens/rev2/{referenceNumber}` |
| `POST /ksef/ksef-token/query-ksef-tokens` | `GET /ksef/v2/tokens` |
| `POST /ksef/ksef-token/query-ksef-tokens-rev2` | `GET /ksef/v2/tokens/rev2` |
| `POST /ksef/ksef-token/revoke-ksef-token` | `DELETE /ksef/v2/tokens/{referenceNumber}` |
| `POST /ksef/online-session/close-online-session` | `POST /ksef/v2/sessions/online/{referenceNumber}/close` |
| `POST /ksef/online-session/open-online-session` | `POST /ksef/v2/sessions/online` |
| `POST /ksef/online-session/send-online-session-invoice` | `POST /ksef/v2/sessions/online/{referenceNumber}/invoices` |
| `POST /ksef/peppol/query-peppol-providers` | `GET /ksef/v2/peppol/query` |
| `POST /ksef/permission-operation/get-attachment-permission-status` | `GET /ksef/v2/permissions/attachments/status` |
| `POST /ksef/permission-operation/operations-status` | `GET /ksef/v2/permissions/operations/{referenceNumber}` |
| `POST /ksef/revoke-permission/revoke-authorizations-permission` | `DELETE /ksef/v2/permissions/authorizations/grants/{permissionId}` |
| `POST /ksef/revoke-permission/revoke-common-permission` | `DELETE /ksef/v2/permissions/common/grants/{permissionId}` |
| `POST /ksef/search-permission/query-entities-grants` | `POST /ksef/v2/permissions/query/entities/grants` |
| `POST /ksef/search-permission/search-entity-authorization-grants` | `POST /ksef/v2/permissions/query/authorizations/grants` |
| `POST /ksef/search-permission/search-entity-invoice-roles` | `GET /ksef/v2/permissions/query/entities/roles` |
| `POST /ksef/search-permission/search-granted-eu-entity-permissions` | `POST /ksef/v2/permissions/query/eu-entities/grants` |
| `POST /ksef/search-permission/search-granted-person-permissions` | `POST /ksef/v2/permissions/query/persons/grants` |
| `POST /ksef/search-permission/search-granted-personal-permissions` | `POST /ksef/v2/permissions/query/personal/grants` |
| `POST /ksef/search-permission/search-subordinate-entity-invoice-roles` | `POST /ksef/v2/permissions/query/subordinate-entities/roles` |
| `POST /ksef/search-permission/search-subunit-admin-permissions` | `POST /ksef/v2/permissions/query/subunits/grants` |
| `POST /ksef/session-status/get-session-failed-invoices` | `GET /ksef/v2/sessions/{referenceNumber}/invoices/failed` |
| `POST /ksef/session-status/get-session-invoice` | `GET /ksef/v2/sessions/{referenceNumber}/invoices/{invoiceReferenceNumber}` |
| `POST /ksef/session-status/get-session-invoice-upo-by-ksef-number` | `GET /ksef/v2/sessions/{referenceNumber}/invoices/ksef/{ksefNumber}/upo` |
| `POST /ksef/session-status/get-session-invoice-upo-by-reference-number` | `GET /ksef/v2/sessions/{referenceNumber}/invoices/{invoiceReferenceNumber}/upo` |
| `POST /ksef/session-status/get-session-invoices` | `GET /ksef/v2/sessions/{referenceNumber}/invoices` |
| `POST /ksef/session-status/get-session-status` | `GET /ksef/v2/sessions/{referenceNumber}` |
| `POST /ksef/session-status/get-session-upo` | `GET /ksef/v2/sessions/{referenceNumber}/upo/{upoReferenceNumber}` |
| `POST /ksef/session-status/get-sessions` | `GET /ksef/v2/sessions` |
| `POST /ksef/session-status/get-upo` | No replacement: download the file directly from the address KSeF returned (e.g. `upo.pages[].downloadUrl` of the session status), without a token. |
