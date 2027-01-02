# Przejście na `/ksef/v2`

[English](migration-v2.md)

Trasy `POST /ksef/{grupa}/{metoda}` są wycofywane: ich nazwy pochodzą od metod biblioteki SDK, a `/ksef/v2/…` odpowiada jeden do jednego [API KSeF](https://github.com/CIRFMF/ksef-api) Ministerstwa. **Stare trasy działają dalej.** Ich usunięcie będzie wcześniej zapowiedziane w [CHANGELOG](../CHANGELOG.md), więc przechodzisz we własnym tempie.

Własne trasy bramy (`/ksef/send`, `/ksef/invoice…`, `/ksef/invoices/…`, `/ksef/status`, `/ksef/contexts`) nie są wycofywane i pozostają prostą drogą.

## Co się zmienia

- **Żądania** są takie, jak w dokumentacji Ministerstwa: przed jej ścieżką dodaj `/ksef/v2`. Znika opakowanie `requestPayload`, a część pól starej treści trafia do ścieżki albo parametrów zapytania. `X-Api-Key` i przy wielu firmach `X-KSeF-NIP` wysyłasz jak dotąd.
- **Nazwy pól i wartości enumów** pochodzą z dokumentacji. Enumy są nazwami (`"Vat"`), a stare trasy odpowiadają liczbami (`0`); daty wracają tak, jak je zapisał KSeF; pola, których KSeF nie przysłał, nie są dodawane.
- **Nie ma koperty `success`/`data`:** odpowiedzią jest treść z KSeF. Błędy KSeF zachowują jego status i treść (stare trasy zamieniają je na 502). Własne błędy bramy (np. 401, 403, 404) nadal mają `success: false`.
- **Statusy KSeF bez zmian:** te same wartości `status.code` dla sesji i faktur.
- **Stronicowanie:** token następnej strony to nagłówek `x-continuation-token`, w odpowiedzi i w następnym żądaniu, a nie pole w treści. `pageSize` i `pageOffset` podajesz w parametrach zapytania.
- **`feature`** przy otwieraniu sesji to nagłówek `X-KSeF-Feature`.
- **Zapisy:** gdy połączenie padnie albo minie czas po tym, jak zapis mógł dotrzeć do KSeF, odpowiedzią jest 502 albo 504 z `data.status: "unknown"`. Sprawdź wynik, zanim ponowisz żądanie.
- **`KSEF_SDK_ENDPOINTS`** działa na `/ksef/v2` całymi grupami: wybór pojedynczych metod nie włącza tych tras. `safe` obejmuje sesje, pobieranie i eksport faktur oraz status wysyłki.

## Przykład: lista faktur

Przed:

```bash
curl -X POST http://localhost:8080/ksef/invoice-download/query-invoice-metadata \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"requestPayload":{"subjectType":"Subject2","dateRange":{"dateType":"Issue","from":"2026-12-01T00:00:00Z","to":"2026-12-31T23:59:59Z"}},"pageOffset":0,"pageSize":50,"sortOrder":"Asc"}'
```

```
{"success":true,"data":{"hasMore":false,"invoices":[{"invoiceType":0,"issueDate":"2026-12-01T00:00:00+00:00", …}], …},"error":null}
```

Po:

```bash
curl -X POST "http://localhost:8080/ksef/v2/invoices/query/metadata?pageOffset=0&pageSize=50&sortOrder=Asc" \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"subjectType":"Subject2","dateRange":{"dateType":"Issue","from":"2026-12-01T00:00:00Z","to":"2026-12-31T23:59:59Z"}}'
```

```
{"hasMore":false,"invoices":[{"invoiceType":"Vat","issueDate":"2026-12-01", …}], …}
```

## Przykład: status sesji

Przed:

```bash
curl -X POST http://localhost:8080/ksef/session-status/get-session-status \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"sessionReferenceNumber":"20250625-SO-2C3E6C8000-B675CF5D68-07"}'
```

```
{"success":true,"data":{"status":{"code":200,"description":"…","details":null},"invoiceCount":1, …},"error":null}
```

Po:

```bash
curl http://localhost:8080/ksef/v2/sessions/20250625-SO-2C3E6C8000-B675CF5D68-07 \
  -H "X-Api-Key: $GATEWAY_API_KEY"
```

```
{"status":{"code":200,"description":"…"},"invoiceCount":1, …}
```

## Wszystkie trasy

Każdy odpowiednik to adres, który stara trasa wywołuje dziś. Samo Ministerstwo oznacza `GET /auth/sessions`, `POST /tokens`, `GET /tokens` i `GET /tokens/{referenceNumber}` jako wycofywane i daje warianty `rev2` o innym kształcie.

| Stara trasa | Odpowiednik |
|---|---|
| `POST /ksef/active-sessions/get-active-sessions` | `GET /ksef/v2/auth/sessions` |
| `POST /ksef/active-sessions/get-active-sessions-rev2` | `GET /ksef/v2/auth/sessions/rev2` |
| `POST /ksef/active-sessions/revoke-current-session` | `DELETE /ksef/v2/auth/sessions/current` |
| `POST /ksef/active-sessions/revoke-session` | `DELETE /ksef/v2/auth/sessions/{referenceNumber}` |
| `POST /ksef/authorization/get-access-token` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/get-auth-challenge` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/get-auth-status` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/get-auth-status-rev2` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/refresh-access-token` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/submit-ksef-token-auth-request` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/authorization/submit-xades-auth-request` | Brak odpowiednika: do KSeF loguje się sama brama. Usuń to wywołanie i wysyłaj klucz bramy. |
| `POST /ksef/batch-session/close-batch-session` | `POST /ksef/v2/sessions/batch/{referenceNumber}/close` |
| `POST /ksef/batch-session/open-batch-session` | `POST /ksef/v2/sessions/batch` |
| `POST /ksef/batch-session/send-batch-parts` | Brak odpowiednika: każdą część wyślij wprost pod jej adres z `partUploadRequests`, podaną tam metodą i z podanymi nagłówkami, bez tokenu. |
| `POST /ksef/batch-session/send-batch-parts-with-stream` | Brak odpowiednika, a trasa i tak nie przyjmuje JSON: każdą część wyślij wprost pod jej adres z `partUploadRequests`, podaną tam metodą i z podanymi nagłówkami, bez tokenu. |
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
| `POST /ksef/session-status/get-upo` | Brak odpowiednika: pobierz plik wprost pod adresem zwróconym przez KSeF (np. `upo.pages[].downloadUrl` ze statusu sesji), bez tokenu. |
