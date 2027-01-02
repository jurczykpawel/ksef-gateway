# KSeF Gateway

> REST API do polskiego Krajowego Systemu e-Faktur (KSeF). Wysyłasz JSON, dostajesz numer KSeF. Odbierasz faktury bez znajomości ich numeru. Jedno wywołanie HTTP w obie strony.

Przykłady uruchamiaj z katalogu repo. W powłoce ustaw `GATEWAY_API_KEY` zgodny z konfiguracją usługi (plik `.env` nie eksportuje go automatycznie). Wspólny fixture to [`examples/invoice-simple.json`](examples/invoice-simple.json): NIP `3202004132` jest firmą demo TEST. Dla własnej instalacji zmień oba NIP-y i dane stron, daty oraz numer faktury; sprzedawca musi odpowiadać skonfigurowanemu kontekstowi KSeF. Przy ponownej wysyłce nadaj nowy numer. `KSEF_NUMBER` w pobieraniu oznacza numer zwrócony w `data.ksefNumber`; `KSEF_NIP` — NIP Twojego kontekstu. Przy włączonym sekrecie proxy korzystaj z adresu proxy.

<details>
<summary>🇬🇧 In English</summary>

**KSeF Gateway** is a REST API gateway for Poland's National e-Invoice System (KSeF). Send a simple JSON invoice, get a KSeF number back. Receive invoices issued to you without knowing their number - search by date instead. One HTTP call instead of building XML, AES-256 encryption, session management, and token handling.

```bash
curl -H "Content-Type: application/json" -H "X-Api-Key: $GATEWAY_API_KEY" -X POST https://your-gateway/ksef/invoice \
  -d '{
  "invoiceNumber": "FV/EXAMPLE/001/2026",
  "issueDate": "2026-03-24",
  "issuePlace": "Warszawa",
  "saleDate": "2026-03-24",
  "currency": "PLN",
  "type": "VAT",
  "seller": {"nip": "3202004132", "name": "Przykładowa Firma sp. z o.o.", "address": {"street": "ul. Sprzedawcy 10", "city": "00-001 Warszawa", "country": "PL"}, "email": "firma@example.com", "phone": "123456789"},
  "buyer": {"nip": "3202004132", "name": "Klient Testowy sp. z o.o.", "address": {"street": "ul. Kupiecka 5", "city": "30-001 Kraków", "country": "PL"}},
  "items": [{"name": "Usługa konsultingowa IT", "unit": "godz.", "quantity": 10, "unitPrice": 80.0, "vatRate": 23}, {"name": "Konfiguracja serwera", "unit": "szt.", "quantity": 1, "unitPrice": 200.0, "vatRate": 23}],
  "payment": {"paid": true, "date": "2026-03-24", "method": "transfer"}
}'
# → {"success":true,"data":{"ksefNumber":"1234567890-20260326-..."}}
```

**Quick start:** `docker compose up` and you're done. No local .NET required.

**Features:** sending and receiving invoices, official Ministry of Finance SDK (CIRFMF), PDF with QR code, 60+ endpoints, multi-NIP, one-click deploy (Render/Lambda/Azure). Ready for mandatory KSeF (production, not just test).

**Full README:** [README.en.md](README.en.md)

</details>

![License](https://img.shields.io/badge/License-AGPL%20v3-blue)
![Status](https://img.shields.io/badge/Status-Beta-yellow)
![.NET](https://img.shields.io/badge/.NET-11-512BD4)
![Open Source](https://img.shields.io/badge/Open%20Source-100%25-brightgreen)
[![CI](https://github.com/jurczykpawel/ksef-gateway/actions/workflows/ci.yml/badge.svg)](https://github.com/jurczykpawel/ksef-gateway/actions/workflows/ci.yml)

[![Deploy to Render](https://render.com/images/deploy-to-render-button.svg)](https://render.com/deploy?repo=https://github.com/jurczykpawel/ksef-gateway)

---

## Problem

Integracja z KSeF bezpośrednio oznacza:
- Budowanie XML FA(3) od zera (skomplikowany schemat, polskie nazwy pól jak P_13_1, P_14_1)
- Szyfrowanie faktur AES-256 kluczem publicznym RSA KSeF
- Zarządzanie sesjami (otwarcie, wysłanie, sprawdzanie statusu, zamknięcie)
- Autoryzacja tokenem z podpisami XAdES i auto-odświeżaniem
- Obsługa limitów żądań, ponawiania prób i kodów błędów z API KSeF

**KSeF Gateway zajmuje się tym wszystkim.** Wysyłasz prosty JSON, dostajesz numer KSeF.

### Bez KSeF Gateway

```
Twoja aplikacja → zbuduj XML → zaszyfruj AES-256 → wymień klucze RSA → otwórz sesję
→ wyślij zaszyfrowaną fakturę → sprawdzaj status → sparsuj odpowiedź → zamknij sesję
→ obsłuż błędy, ponów próby, odśwież token...
```

### Z KSeF Gateway

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST https://twoj-serwer/ksef/invoice \
  -H "Content-Type: application/json" \
  -d '{
  "invoiceNumber": "FV/EXAMPLE/001/2026",
  "issueDate": "2026-03-24",
  "issuePlace": "Warszawa",
  "saleDate": "2026-03-24",
  "currency": "PLN",
  "type": "VAT",
  "seller": {"nip": "3202004132", "name": "Przykładowa Firma sp. z o.o.", "address": {"street": "ul. Sprzedawcy 10", "city": "00-001 Warszawa", "country": "PL"}, "email": "firma@example.com", "phone": "123456789"},
  "buyer": {"nip": "3202004132", "name": "Klient Testowy sp. z o.o.", "address": {"street": "ul. Kupiecka 5", "city": "30-001 Kraków", "country": "PL"}},
  "items": [{"name": "Usługa konsultingowa IT", "unit": "godz.", "quantity": 10, "unitPrice": 80.0, "vatRate": 23}, {"name": "Konfiguracja serwera", "unit": "szt.", "quantity": 1, "unitPrice": 200.0, "vatRate": 23}],
  "payment": {"paid": true, "date": "2026-03-24", "method": "transfer"}
}'

# → {"success":true,"data":{"ksefNumber":"1234567890-20260326-..."}}
```

---

## Dlaczego KSeF Gateway?

- **Jedno wywołanie HTTP** - wysyłasz JSON, dostajesz numer KSeF. Usługa obsługuje szyfrowanie, sesje, odpytywanie statusu
- **Proste dane wejściowe JSON** - `{seller, buyer, items}` z automatycznym liczeniem VAT. Nie musisz znać XML
- **Odbieranie bez znajomości numeru** - KSeF nie wysyła powiadomień e-mail/webhook; zamiast tego [przeglądaj lub odpytuj o faktury wystawione na Ciebie](#odbieranie-faktur) po dacie
- **PDF z kodem QR** - pobierz zweryfikowany PDF faktury po numerze KSeF, jednym wywołaniem
- **Oficjalne SDK w środku** - opakowuje [CIRFMF/ksef-client-csharp](https://github.com/CIRFMF/ksef-client-csharp), utrzymywane przez Ministerstwo Finansów
- **60+ automatycznie odkrytych endpointów** z SDK przez refleksję .NET
- **Wdrażaj gdziekolwiek** - Docker, Render (jednym kliknięciem), AWS Lambda, Azure
- **Nie potrzebujesz .NET lokalnie** - wszystko buduje się i działa w Dockerze

---

## Bezpieczeństwo

Odpowiedzi API (w tym błędy), z wyjątkiem `/health` i dokumentacji `/scalar` oraz `/openapi`, a także odpowiedzi serwisu PDF `/pdf/invoice` i `/json-to-xml`, zawierają `Cache-Control: no-store` i `X-Content-Type-Options: nosniff`, aby zapobiegać przechowywaniu danych podatkowych w cache i zgadywaniu typu treści.

Usługa uwierzytelnia *samą siebie* w KSeF (token lub certyfikat - patrz niżej), ale sama z siebie **nie ma żadnego sposobu, żeby uwierzytelnić tego, kto ją wywołuje**. Wdróż ją pod publicznym adresem bez zabezpieczenia, a każdy, kto znajdzie ten adres, może wysyłać lub czytać prawdziwe faktury dla NIP-u, na który jest skonfigurowana.

**`GATEWAY_API_KEY` zamyka tę lukę.** Każde żądanie oprócz `GET /health` (używanego przez health checki/monitoring) musi zawierać ten klucz jako nagłówek `X-Api-Key`, inaczej usługa je odrzuci - łącznie z `/scalar/v1` i JSON-em OpenAPI, więc sama powierzchnia API też nie jest wystawiona:

| Sytuacja | Odpowiedź |
|---|---|
| `GATEWAY_API_KEY` nie ustawiony na usłudze | `503` - zawodzi **domknięte**: odmawia wszystkiego zamiast po cichu zostać otwarta |
| Brakujący lub zły nagłówek `X-Api-Key` | `401` |
| Poprawny nagłówek `X-Api-Key` | Żądanie przechodzi normalnie |

Wygeneruj silny klucz raz, trzymaj w tajemnicy - tak samo jak `KSEF_TOKEN`:

```bash
openssl rand -hex 32
```

> To jest osobne od autoryzacji `KSEF_TOKEN`/certyfikatem, która chroni własne połączenie usługi *do* KSeF. Potrzebujesz obu: jednego żeby usługa mogła rozmawiać z KSeF, drugiego żeby tylko Ty mógł rozmawiać z usługą.

**Obrona w głąb dla produkcji - allowlista IP:** klucz API to jedyna rzecz stojąca między publicznym adresem a całym internetem, więc dla prawdziwego wdrożenia dołóż warstwę sieciową: postaw usługę za Cloudflare albo reverse proxy i **przepuszczaj tylko adres(y), z których faktycznie ją wołasz** - zwykle egress IP Twojego serwera automatyzacji (n8n) czy backendu. Dzięki temu nawet gdyby klucz wyciekł, użyje go wyłącznie zaufany adres. Działa to najlepiej, gdy caller to stały serwer ze stabilnym IP; adresy domowe/mobilne bywają zmienne, a wewnętrzne adresy VPN (np. Tailscale `100.x`) nie są widoczne dla publicznej usługi - wtedy kieruj ruch przez stały host i to jego IP dodaj do allowlisty. Nie polegaj na kluczu jako jedynej warstwie.

#### Allowlista IP krok po kroku (przykład: Cloudflare WAF)

Konkretny przepis, gdy caller to stały serwer (np. n8n) - dokładnie tak stoi produkcyjne wdrożenie tego repo:

1. **Przepuść domenę przez Cloudflare (proxied).** Skieruj swoją domenę (np. `ksef.twojafirma.pl`) na usługę rekordem DNS w Cloudflare z **włączonym proxy (pomarańczowa chmurka)** - tylko wtedy WAF Cloudflare widzi ruch. Na Renderze: dodaj domenę w *Settings → Custom Domains*, utwórz proxied CNAME na adres `…onrender.com`, a tryb SSL w Cloudflare ustaw na **Full (strict)**.
2. **Poznaj egress IP swojego callera - IPv4 i IPv6.** Z hosta, który wywołuje usługę:
   ```bash
   curl -4 ifconfig.co    # np. 203.0.113.10
   curl -6 ifconfig.co    # np. 2001:db8::1   (jeśli host ma IPv6)
   ```
   Dodaj **oba** - jeśli pominiesz IPv6, ruch po IPv6 obejdzie regułę.
3. **Dodaj regułę WAF „blokuj wszystko poza moim IP".** Cloudflare → *Security → WAF → Custom rules → Create rule*:
   - Expression: `(not ip.src in {203.0.113.10 2001:db8::1})`
   - Action: **Block**

   Kilku callerów (np. serwer n8n + Twój stały adres)? Dopisz ich IP do tego samego zbioru `{…}`.
4. **Sprawdź.** Z dozwolonego hosta `curl https://ksef.twojafirma.pl/health` → `200`. Z dowolnego innego adresu → `403` (ubite przez WAF, zanim dojdzie do usługi).
5. **Domknij obejście origin.** Sama allowlista chroni tylko ruch *przez* Cloudflare - publiczny origin (`*.onrender.com`) wciąż da się uderzyć wprost. Włącz też [`TRUSTED_PROXY_SECRET`](#wymuś-ruch-tylko-przez-proxy-trusted_proxy_secret) (niżej), żeby strzał z pominięciem proxy dostawał `403`.

Nie na Cloudflare? Ta sama zasada działa reverse-proxy (nginx `allow 203.0.113.10; deny all;`), regułą firewalla albo listą dozwolonych na load-balancerze - chodzi o to, żeby tylko znane IP dobiło do usługi.

### Wymuś ruch tylko przez proxy (`TRUSTED_PROXY_SECRET`)

Jest haczyk: allowlista IP na Cloudflare/proxy chroni tylko ruch, który *przez nie przechodzi*. Jeśli platforma daje usłudze publiczny adres origin (np. `*.onrender.com`), ktoś może uderzyć w niego **bezpośrednio, z pominięciem proxy** - i wtedy cała allowlista IP jest do obejścia (zostaje sam klucz API).

Domknij to opcjonalnym sekretem proxy. Ustaw `TRUSTED_PROXY_SECRET`, a w proxy wstrzykuj ten sam sekret jako nagłówek (Cloudflare: Transform Rule → *Set static header*; domyślna nazwa `X-Trusted-Proxy-Secret`, zmienisz przez `TRUSTED_PROXY_HEADER`). Od tej chwili każde żądanie poza `GET /health` musi nieść ten nagłówek:

- ruch przez Twój Cloudflare/proxy → nagłówek jest → przechodzi (i podlega allowliście IP na proxy),
- strzał wprost w origin z pominięciem proxy → brak nagłówka → `403`.

Opcja jest **domyślnie wyłączona**: bez `TRUSTED_PROXY_SECRET` nic się nie zmienia (chroni tylko klucz API). `GET /health` zawsze pomija ten check, żeby health-check platformy (uderzający w origin bezpośrednio) działał.

| Zmienna | Rola |
|---|---|
| `TRUSTED_PROXY_SECRET` | Ustaw, by włączyć. Sekret wspólny między proxy a usługą (`openssl rand -hex 32`). |
| `TRUSTED_PROXY_HEADER` | Opcjonalna nazwa nagłówka (domyślnie `X-Trusted-Proxy-Secret`). |

> **Przy konfiguracji uważaj na dwie rzeczy:** (1) w proxy ustaw nagłówek trybem **overwrite** (Cloudflare: *Set static header*, nie *Add*) — inaczej ewentualna kopia od klienta doklei się do sekretu (`wartość-klienta, sekret`) i odrzuci **cały** legalny ruch; (2) origin nie może logować ani odbijać nagłówków żądań — wyciek sekretu = ktoś powtórzy go wprost w origin i obejdzie zabezpieczenie. Gdy włączysz opcję, a proxy nie wstrzykuje nagłówka, wszystko poza `/health` zwróci `403` (a `/health` dalej świeci zielono) — usługa loguje wtedy przy starcie, że enforcement jest ON.

### Gdzie hostować i jak traktowany jest certyfikat

Żeby usługa mogła sama podpisywać żądania do KSeF (i wstawać bez Ciebie po restarcie), klucz prywatny - a jeśli jest zaszyfrowany, to i jego hasło - musi być dla niej dostępny w czasie działania. Wynika z tego kilka rzeczy, które warto rozumieć, zanim wybierzesz hosting:

- **Sekrety nie trafiają do repozytorium ani do obrazu.** Certyfikat, klucz i `contexts.json` podajesz w runtime (zmienne środowiskowe, Secret Files albo zamontowany plik) - nigdy nie commitujesz ich i nie wbudowujesz w obraz Dockera.
- **Klucz może leżeć zaszyfrowany na dysku** (`PrivateKeyPassword` / `KSEF_KEY_PASSWORD`), a usługa odszyfrowuje go dopiero w pamięci przy starcie. To chroni przed *częściowym* wyciekiem - ktoś, kto dostanie sam plik klucza bez hasła, ma coś bezużytecznego. Nie chroni przed pełnym przejęciem hosta, bo hasło i tak jest na tym samym hoście. Sam klucz nigdy nie opuszcza serwera - do KSeF lecą wyłącznie podpisy, nie klucz.
- **Każdy host to „zaufana strona".** Managed PaaS (Render, Fly, Railway…) odszyfrowuje Twoje sekrety i wstrzykuje je do kontenera, więc platforma technicznie ma do nich dostęp. Ale to samo dotyczy własnego VPS-a: dostawca ma dostęp do pamięci i dysku Twojej maszyny (warstwa hypervisora). **Self-hosting nie eliminuje tego problemu - zmienia tylko, komu ufasz.**
- **Współdzielony serwer = większy promień rażenia.** Jeśli postawisz usługę na maszynie, na której działa też kilka innych rzeczy, luka w *którejkolwiek* z nich może sięgnąć po certyfikat KSeF. Odizolowana, minimalna instancja jest pod tym względem czystsza niż zatłoczony własny serwer.

**Co realnie chroni - niezależnie od hosta:**

1. Największe ryzyko to nie kradzież certyfikatu, tylko **ktoś wywołuje usługę i wystawia fałszywe faktury na Twój NIP**. Dlatego mocny `GATEWAY_API_KEY` + ograniczenie, kto może wołać usługę (allowlista IP / reverse proxy), znaczą więcej niż to, gdzie fizycznie leży certyfikat.
2. Certyfikat jest **odwoływalny** - przy podejrzeniu kompromitacji generujesz nowy na portalu KSeF, a stary przestaje działać.
3. Dla większości wdrożeń **reputowany managed host to rozsądny i bezpieczny wybór** - jego izolacja bywa lepsza niż zatłoczonego własnego serwera. Jeśli zależy Ci na maksymalnej izolacji, użyj dedykowanej, minimalnej maszyny tylko na tę usługę.

---

## Wypróbuj Live Demo

Bez konfiguracji. Publiczna instancja demo działa non-stop (bez usypiania), uwierzytelniona certyfikatem do jednorazowej firmy **TEST** KSeF (nie prawdziwy biznes). Samofakturowanie jest włączone, więc możesz wysłać fakturę i od razu odnaleźć siebie jako nabywcę:

```bash
DEMO_URL="https://ksef-demo.techskills.academy"
GATEWAY_API_KEY="0679d36400bfdedcaf1f7d1f5774d0d94ffae5a9f6bc7596cbf24de94d42a8ee"
DEMO_NIP="3202004132"

curl -X POST "$DEMO_URL/ksef/invoice" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: $GATEWAY_API_KEY" \
  -d '{
  "invoiceNumber": "FV/EXAMPLE/001/2026",
  "issueDate": "2026-03-24",
  "issuePlace": "Warszawa",
  "saleDate": "2026-03-24",
  "currency": "PLN",
  "type": "VAT",
  "seller": {"nip": "3202004132", "name": "Przykładowa Firma sp. z o.o.", "address": {"street": "ul. Sprzedawcy 10", "city": "00-001 Warszawa", "country": "PL"}, "email": "firma@example.com", "phone": "123456789"},
  "buyer": {"nip": "3202004132", "name": "Klient Testowy sp. z o.o.", "address": {"street": "ul. Kupiecka 5", "city": "30-001 Kraków", "country": "PL"}},
  "items": [{"name": "Usługa konsultingowa IT", "unit": "godz.", "quantity": 10, "unitPrice": 80.0, "vatRate": 23}, {"name": "Konfiguracja serwera", "unit": "szt.", "quantity": 1, "unitPrice": 200.0, "vatRate": 23}],
  "payment": {"paid": true, "date": "2026-03-24", "method": "transfer"}
}'
# → {"success":true,"data":{"ksefNumber":"..."}}

curl "$DEMO_URL/ksef/invoices/received?from=2026-01-01&to=2026-12-31" \
  -H "X-Api-Key: $GATEWAY_API_KEY"
# → {"success":true,"data":{"invoices":[{"ksefNumber":"...","invoiceNumber":"DEMO/...",...}],"hasMore":false}}
```

Albo zaimportuj [kolekcję Bruno](#testowanie-z-bruno) i przełącz na środowisko `demo` - każde żądanie działa od razu, żadnych danych do szukania.

> **To demo jest publiczne i współdzielone** - nie wysyłaj niczego wrażliwego. To jednorazowy NIP środowiska TEST, niepowiązany z żadnym prawdziwym biznesem, a klucz API może zostać rotowany bez ostrzeżenia w razie nadużycia.

---

## Szybki Start

### Wymagania wstępne
- Docker & Docker Compose

Nie potrzebujesz konta GitHub ani tokenu: SDK jest w `vendor/nuget` (MIT).

### 1. Sklonuj i skonfiguruj

```bash
git clone --recurse-submodules https://github.com/jurczykpawel/ksef-gateway.git
cd ksef-gateway
cp .env.example .env
# Edytuj .env: ustaw GATEWAY_API_KEY (np. `openssl rand -hex 32`)
```

> **Dlaczego `.env` potrzebuje `GATEWAY_API_KEY`?** Usługa nie ma żadnej innej autoryzacji dla wywołujących - patrz [Bezpieczeństwo](#bezpieczeństwo) niżej. Każde żądanie oprócz `GET /health` potrzebuje go z powrotem jako nagłówek `X-Api-Key`, inaczej usługa je odrzuci.

### 2. Wygeneruj testowy token KSeF

```bash
docker compose --profile tools run --rm token-generator
```

Skopiuj wynik (`KSEF_TOKEN`, `KSEF_NIP`, `KSEF_ENV`) do pliku `.env`. Wartości zapisują się też w `output/test-token.txt` (token) i `output/test-token.nip` (NIP), skąd można je wczytać bez przepisywania. Token może zawierać znaki specjalne - nie wklejaj go przez `sed`, edytuj plik w edytorze.

> **Co to robi?** Patrz [Jak Działa Generator Tokenów](#jak-działa-generator-tokenów) niżej. Wolisz przetestować [ścieżkę autoryzacji certyfikatem](#autoryzacja-certyfikatem-alternatywa-dla-tokenów)? `docker compose --profile tools run --rm cert-generator` robi to samo dla certyfikatów - patrz [Jak Działa Generator Certyfikatów](#jak-działa-generator-certyfikatów).

### 3. Uruchom usługę

```bash
docker compose up --build -d   # -d zostawia usługi w tle; pierwszy build trwa 1-2 minuty
curl http://localhost:8080/health
```

API: `http://localhost:8080` | Dokumentacja: `http://localhost:8080/scalar/v1`

### 4. Wyślij pierwszą fakturę

Generator losuje własny NIP testowy, więc przykładowe faktury trzeba wysłać z **tym** NIP-em jako sprzedawcą (inaczej KSeF zwróci `502 Nieprawidłowy zakres uprawnień`). Ustaw zmienne w powłoce (plik `.env` ich nie eksportuje):

```bash
export GATEWAY_API_KEY=...                  # ta sama wartość co w .env
export KSEF_NIP=$(cat output/test-token.nip)  # NIP z generatora tokenu

jq --arg nip "$KSEF_NIP" --arg nr "FV/$(date +%s)" \
   '.seller.nip=$nip | .buyer.nip=$nip | .invoiceNumber=$nr' examples/invoice-simple.json |
curl -s -X POST http://localhost:8080/ksef/invoice \
  -H "Content-Type: application/json" -H "X-Api-Key: $GATEWAY_API_KEY" -d @- | tee wynik.json

# Odpowiedź: {"success":true,"data":{"ksefNumber":"1234567890-20260326-..."}}

# Pobierz PDF z kodem QR
export KSEF_NUMBER=$(jq -r .data.ksefNumber wynik.json)
curl -H "X-Api-Key: $GATEWAY_API_KEY" -o faktura.pdf "http://localhost:8080/ksef/invoice/$KSEF_NUMBER/pdf"
```

Pełna treść faktury jest w [`examples/invoice-simple.json`](examples/invoice-simple.json). Każda wysyłka wymaga nowego numeru faktury (stąd `date +%s`). Bez `jq` zmień ręcznie `seller.nip`, `buyer.nip` i `invoiceNumber` w pliku.

> **Wspiera też surowy XML** (`POST /ksef/send`) i format JSON xml-js (`POST /ksef/send/json`) - patrz [Wysyłanie Faktur](#wysyłanie-faktur) niżej.

### 5. Znajdź fakturę wysłaną do Ciebie

Na TEST/DEMO możesz spróbować od razu bez drugiej firmy: ustaw `buyer.nip` na **ten sam** NIP, którego użyłeś jako `seller.nip` powyżej (KSeF wspiera samofakturowanie), potem odnajdź siebie jako nabywcę:

```bash
curl "http://localhost:8080/ksef/invoices/received?from=2026-03-01&to=2026-04-01" \
  -H "X-Api-Key: $GATEWAY_API_KEY" \
  -H "X-KSeF-NIP: $KSEF_NIP"

# Odpowiedź: {"success":true,"data":{"invoices":[{"ksefNumber":"...","invoiceNumber":"FV/2026/001",...}],"hasMore":false}}
```

Nie musisz znać numeru KSeF wcześniej - patrz [Odbieranie Faktur](#odbieranie-faktur) niżej po pełny obraz, łącznie z odpytywaniem o nowe faktury.

---

## Testowanie z Bruno

W katalogu `bruno/` znajduje się kolekcja [Bruno](https://www.usebruno.com/) - wszystkie endpointy z asercjami.

**Konfiguracja:**
1. Zainstaluj Bruno (aplikacja desktopowa albo CLI: `npm install -g @usebruno/cli`)
2. Otwórz kolekcję w Bruno desktop: **Open Collection** → wybierz `bruno/`
3. Wybierz środowisko `local`, `render` (Twój własny deploy na Render) albo `demo` ([live demo](#wypróbuj-live-demo) - żadnych danych do ustawiania, już wypełnione)
4. Dla `local`/`render`: ustaw `apiKey` na Twój `GATEWAY_API_KEY` i `sellerNip` na Twój NIP - nagłówek na poziomie kolekcji (`collection.bru`) automatycznie wysyła `apiKey` jako `X-Api-Key` w każdym żądaniu

**Uruchamianie z CLI:**
```bash
# Health check (jedyny endpoint, który nie potrzebuje klucza API)
cd bruno && bru run health.bru --env local

# Cała kolekcja (wymaga GATEWAY_API_KEY, KSEF_TOKEN + KSEF_NIP w .env)
bru run --env local
```

`send-xml.bru` i `send-invoice.bru` automatycznie zapisują zwrócony `ksefNumber` jako zmienną - po wysłaniu `get-invoice-xml` i `get-invoice-pdf` działają od razu.

**Co jest w kolekcji:**

| Żądanie | Endpoint |
|---|---|
| `health.bru` | `GET /health` |
| `status.bru` | `GET /ksef/status` |
| `contexts.bru` | `GET /ksef/contexts` |
| `send-invoice.bru` | `POST /ksef/invoice` (przyjazny JSON) |
| `send-xml.bru` | `POST /ksef/send` (surowy XML FA(3)) |
| `send-xml-explicit-nip.bru` | `POST /ksef/send` z nagłówkiem `X-KSeF-NIP` (multi-NIP) |
| `send-json.bru` | `POST /ksef/send/json` (format xml-js) |
| `check-send-result.bru` | `GET /ksef/v2/sessions/{referenceNumber}/invoices/{invoiceReferenceNumber}` (wynik wysyłki po numerach) |
| `get-invoice-xml.bru` | `GET /ksef/invoice/{ksefNumber}` |
| `get-invoice-pdf.bru` | `GET /ksef/invoice/{ksefNumber}/pdf` |
| `list-received-invoices.bru` | `GET /ksef/invoices/received` |
| `list-new-received-invoices.bru` | `GET /ksef/invoices/received/new` |
| `list-issued-invoices.bru` | `GET /ksef/invoices/issued` |

---

## Endpointy API

> **Każdy endpoint poniżej oprócz `GET /health` wymaga nagłówka `X-Api-Key`** (patrz [Bezpieczeństwo](#bezpieczeństwo)). Przykłady poniżej pomijają go dla zwięzłości - zakładaj, że tam jest.

### Endpointy Workflow (wysokopoziomowe)

| Metoda | Endpoint | Wejście | Wyjście |
|--------|----------|-------|--------|
| `POST` | `/ksef/invoice` | Przyjazny JSON `{seller, buyer, items}` | Numer KSeF |
| `POST` | `/ksef/send` | Ciało XML FA(3) | Numer KSeF |
| `POST` | `/ksef/send/json` | JSON (format xml-js, 1:1 z XML) | Numer KSeF |
| `GET` | `/ksef/invoice/{ksefNumber}` | - | XML faktury |
| `GET` | `/ksef/invoice/{ksefNumber}/pdf` | - | PDF z kodem QR |
| `GET` | `/ksef/invoices/received` | `?from=&to=&page=&pageSize=` | Lista faktur, które odebrałeś (rola nabywcy) |
| `GET` | `/ksef/invoices/received/new` | `?since=` | Nowe faktury od checkpointu, do odpytywania/synchronizacji |
| `GET` | `/ksef/invoices/issued` | `?from=&to=&page=&pageSize=` | Lista faktur, które wystawiłeś (rola sprzedawcy) |
| `GET` | `/ksef/status` | - | Status usługi + KSeF |
| `GET` | `/health` | - | Health check |

### Automatycznie odkryte endpointy SDK (niskopoziomowe)

**Wycofywane:** trasy `POST /ksef/{grupa}/{metoda}` działają dalej, ale nowe integracje korzystają z [`/ksef/v2`](#trasy-zgodne-z-oficjalnym-api-ksefv2). [Przejście na `/ksef/v2`](docs/migration-v2.pl.md) podaje odpowiednik każdej trasy; ich usunięcie będzie zapowiedziane w [CHANGELOG.md](CHANGELOG.md).

Refleksja odkrywa wszystkie metody przypiętego SDK (wersja w [CHANGELOG.md](CHANGELOG.md) i `vendor/nuget/`). Domyślnie wystawiamy metody potrzebne do fakturowania i odbioru jako `POST /ksef/{grupa}/{metoda}`:

| Grupa | Domyślnie | Opis |
|-------|-----------|------|
| `online-session` | Tak | Interaktywne wysyłanie faktur |
| `batch-session` | Tak | Wysyłanie wsadowe (pakiety ZIP) |
| `invoice-download` | Tak | Pobieranie, zapytania, eksport faktur |
| `session-status` | Tak | Status sesji/faktury, UPO |
| `active-sessions` | Nie | Przeglądanie i unieważnianie sesji uwierzytelniania |
| `authorization` | Nie | Uwierzytelnianie, wydawanie i odświeżanie tokenów |
| `ksef-token` | Nie | Generowanie, sprawdzanie, unieważnianie tokenów |
| `certificate` | Nie | Zarządzanie certyfikatami KSeF |
| `grant-permission` | Nie | Nadawanie uprawnień |
| `revoke-permission` | Nie | Cofanie uprawnień |
| `search-permission` | Nie | Wyszukiwanie uprawnień |
| `permission-operation` | Nie | Status operacji na uprawnieniach |
| `internal-ids` | Nie | Identyfikatory wewnętrzne |
| `collective-identifiers` | Nie | Zbiorcze identyfikatory faktur |
| `peppol` | Nie | Wyszukiwanie dostawców Peppol |

`KSEF_SDK_ENDPOINTS`: brak, pusta wartość lub `safe` oznacza powyższy zestaw domyślny. `all` włącza wszystkie metody i wypisuje ostrzeżenie przy starcie. Lista po przecinku wybiera dokładnie grupy lub pojedyncze metody, np. `online-session,invoice-download/get-invoice`. Nazwy rozróżniają wielkość liter; spacje wokół wpisów są ignorowane. Nieznana nazwa albo błędna składnia zatrzymuje start z listą dostępnych nazw. `safe` i `all` to samodzielne tryby, nie elementy listy.

**BREAKING (v0.3.0):** jeśli używałeś `ksef-token`, `permissions` (obecnie cztery osobne grupy) lub `certificate`, świadomie ustaw `KSEF_SDK_ENDPOINTS=all` albo wybierz tylko potrzebne grupy/metody. Te operacje mogą tworzyć trwały dostęp do KSeF poza bramką. `lighthouse` nie występuje w refleksji obecnego SDK; jeśli pojawi się w nowszym SDK, należy do zestawu `safe`.

Ukryte trasy zwracają 404 po przejściu middleware uwierzytelniania i nie występują w `/openapi/v1.json` ani `/scalar/v1`. Własne endpointy (`/ksef/send`, `/ksef/send/json`, `/ksef/invoice`, `/ksef/invoice/{ksefNumber}` i `/pdf`, `/ksef/invoices/*`, `/ksef/status`, `/ksef/contexts`) oraz uwierzytelnianie wewnętrzne zawsze działają niezależnie od tej zmiennej. `/health` zwraca `{"status":"ok"}`, a w opublikowanych obrazach także `revision`, czyli commit, z którego powstał obraz. Chronione kluczem `/ksef/status` podaje środowisko, stan uwierzytelnienia, `exposedEndpoints` i `discoveredEndpoints`; obie liczby trafiają też do logu startowego.

Interaktywna dokumentacja wystawionych tras pod `/scalar/v1`.

**Generowanie klienta:** `/openapi/v1.json` (OpenAPI 3.0) opisuje wystawione trasy razem z treściami, odpowiedziami i błędami, a trasy `/ksef/v2` tak, jak kontrakt Ministerstwa (nazwy schematów zaczynają się od `Mf`). Pobierz dokument z kluczem bramy i podaj go generatorowi, np. Kiota, NSwag albo openapi-typescript; klient wysyła klucz w `X-Api-Key`.

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" http://localhost:8080/openapi/v1.json -o ksef-gateway.json
```

---

### Trasy zgodne z oficjalnym API (`/ksef/v2`)

Weź ścieżkę, parametry i treść z [dokumentacji KSeF API](https://github.com/CIRFMF/ksef-api), dodaj przed ścieżką `/ksef/v2` i podaj klucz bramy. Token KSeF dokłada brama.

```bash
curl -X POST "http://localhost:8080/ksef/v2/invoices/query/metadata?pageSize=50" \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d '{"subjectType":"Subject2","dateRange":{"dateType":"Issue","from":"2026-01-01T00:00:00Z"}}'
```

- Status, treść, `Content-Type` i nagłówki opisane w API KSeF (np. `Retry-After`, `x-continuation-token`, `x-ms-meta-hash`) pochodzą z KSeF bez zmian, także przy błędach (bez koperty `success/data`). Do KSeF przechodzą też nagłówki `Accept`, `x-continuation-token`, `X-Error-Format` i `X-KSeF-Feature`. Błędy samej bramy (klucz, NIP, limit, sieć, czas) mają format opisany w sekcji o błędach.
- Dostępne są wszystkie operacje kontraktu poza uwierzytelnianiem (loguje się brama) i `/testdata`.
- **Wysyłka:** jak w dokumentacji Ministerstwa. Pobierz klucz publiczny (`GET /ksef/v2/security/public-key-certificates`), zaszyfruj fakturę po swojej stronie, otwórz sesję (`POST /ksef/v2/sessions/online`), wyślij fakturę (`…/{referenceNumber}/invoices`), zamknij sesję (`…/close`) i pobierz UPO. Wysyłka wsadowa zaczyna się od `POST /ksef/v2/sessions/batch`.
- **Pliki paczek** (wysyłka wsadowa i eksport) przesyłasz i pobierasz bezpośrednio pod adresami z odpowiedzi KSeF (`partUploadRequests`, `parts[].url`), z podanymi tam nagłówkami i bez tokenu. Brama oddaje te adresy bez zmian i nie pośredniczy w przesyłaniu plików.
- **Zapis idzie do KSeF najwyżej raz:** brama go nie ponawia. Token odrzucony przez KSeF daje 502, a następne żądanie loguje się od nowa (odczyt brama sama powtarza raz po zalogowaniu).
- **Wynik nieznany:** gdy przy zapisie połączenie się urwie lub minie czas, dostajesz 502 albo 504 z `"data": { "status": "unknown" }`. KSeF mógł przyjąć żądanie, więc **sprawdź wynik (np. listę faktur sesji) przed ponowieniem**. Gdy połączenie w ogóle nie powstało, odpowiedź to zwykłe `KSeF is unreachable`.
- `KSEF_SDK_ENDPOINTS` działa tu całymi grupami: `safe` daje sesje interaktywne i wsadowe, pobieranie i eksport faktur oraz status wysyłki/UPO. Klucz publiczny dochodzi z każdą z grup `online-session`, `batch-session`, `invoice-download`. Uprawnienia (`grant-permission`, `revoke-permission`), tokeny, certyfikaty, sesje logowania i identyfikatory są poza `safe`. Wybór pojedynczych metod SDK nie włącza tras `/ksef/v2`. Operacje bez grupy w SDK (np. limity) włącza tylko `all`.
- **Wielkość żądania:** brama przyjmuje do 10 MiB na żądanie (AWS Lambda ma własne limity). Przy wysyłce liczy się treść po zaszyfrowaniu i zakodowaniu w base64: faktura 8 MB dostaje 413, 3 MB przechodzi. Większe wyślij wysyłką wsadową, której części omijają bramę.
- Klucz klienta ma wyłącznie zestaw `safe` (pozostałe dają 404). NIP wybierasz nagłówkiem `X-KSeF-NIP`. Parametr zapytania spoza kontraktu KSeF daje 400.

### Aktualizacja SDK

Kontrakt wszystkich odkrytych tras SDK (także ukrytych przez `KSEF_SDK_ENDPOINTS`) zapisano w `src/KSeFGateway.Api.Tests/Discovery/sdk-contract.approved.json`. Test `SdkContract_MatchesApprovedManifest` porównuje trasy, nazwy i typy argumentów, ich kolejność i wartości domyślne oraz typy zwrotne z wynikiem refleksji. Przy aktualizacji przypiętego SDK uruchom testy; różnica zapisuje `sdk-contract.actual.json` w katalogu wynikowym testów (`bin/Release/net11.0`). Porównaj pliki, oceń zgodność API, świadomie zastąp manifest zatwierdzony plikiem wygenerowanym, opisz zmianę w CHANGELOG i ponownie uruchom testy. Przy testach w Dockerze zachowaj kontener (bez `--rm`), aby skopiować plik przez `docker cp`.

Body JSON działa również przy transferze chunked. Brak wymaganego argumentu (także jawne `null`) zwraca 400 z jego nazwą; nieprawidłowy JSON lub typ argumentu również zwraca 400. Argumenty podawaj pod ich nazwami SDK; całe body może zastąpić argument tylko dla metody z dokładnie jednym złożonym parametrem biznesowym. Parametry opcjonalne zachowują wartości domyślne SDK.

## Wysyłanie Faktur

### Opcja 1: Przyjazny JSON (zalecane)

Prosty JSON z czytelnymi polami. Usługa buduje XML FA(3) i automatycznie liczy sumy VAT.

Ilość (`items[].quantity`) może mieć do 6 miejsc po przecinku, a cena (`items[].unitPrice`) do 8, i trafiają na fakturę bez zaokrąglania (np. 0,125 kg albo cena 0,004 zł); więcej miejsc to 400 z polem `items.N.quantity` / `items.N.unitPrice`.

**Płatność** (`payment`, opcjonalna): `paid` domyślnie `true` i wtedy wymagane jest `date` (YYYY-MM-DD); dla niezapłaconej faktury podaj `"paid": false`. `method`: `transfer` (domyślnie), `cash`, `card`, `other`, `bon`, `check`, `credit`, `mobile`; inna wartość to 400. `other` wymaga `methodDescription` (do 256 znaków), np. `{"paid": false, "method": "other", "methodDescription": "Kompensata"}`.

Netto każdej pozycji jest zaokrąglane do 2 miejsc po przecinku metodą kupiecką (połowy od zera). Dla każdej stawki sumujemy te kwoty netto (`P_13_x`) i od tej sumy liczymy VAT, również zaokrąglany kupiecko (`P_14_x`). Kwota brutto (`P_15`) to suma tych samych kwot netto i VAT z podsumowania stawek; np. dwie pozycje po 0,03 PLN netto przy 23% dają 0,06 PLN netto + 0,01 PLN VAT = 0,07 PLN brutto.

`vatRate: 0` oznacza wyłącznie krajową sprzedaż 0% z wyłączeniem WDT i eksportu (`P_13_6_1`, bez `P_14_6`; w pozycji `P_12 = 0 KR`). W formacie przyjaznym użyj `"0 WDT"` dla WDT lub `"0 EX"` dla eksportu.

Format przyjazny akceptuje liczbowe `vatRate: 23/8/5/0` oraz napisy:

| `vatRate` | Znaczenie / podsumowanie XML |
|---|---|
| `"0 WDT"` | WDT; `P_13_6_2`, wymagane `buyer.euVatNumber` |
| `"0 EX"` | Eksport towarów; `P_13_6_3` |
| `"zw"` | Sprzedaż zwolniona, `P_13_7`; wymagane `exemptionBasis` (podstawa w polskiej ustawie, `Zwolnienie/P_19=1`, `P_19A`) |
| `"np"` lub `"np I"` | Poza terytorium kraju z wyłączeniem art. 100 ust. 1 pkt 4 i OSS; `P_12=np I`, `P_13_8` |
| `"np II"` | Usługi z art. 100 ust. 1 pkt 4 ustawy; `P_13_9`, `P_18=1` |
| `"oo"` | Krajowe odwrotne obciążenie; `P_13_10`, `P_18=1`, wymagane `buyer.nip` |

Dla wszystkich stawek 0% oraz `zw`/`np`/`oo` nie powstają pola `P_14`; `P_15` nadal sumuje te same zaokrąglone podsumowania netto i VAT. `np` jest aliasem `np I`, nie oznacza WDT. Adnotację „odwrotne obciążenie” (`P_18=1`) brama ustawia sama dla `oo` i `np II`, bo podatek rozlicza nabywca; dla `np I` zostaje `P_18=2`. Inne adnotacje/procedury wymagają surowego XML.

#### Faktura w walucie obcej

W `currency` podaj kod z listy FA(3) (ISO 4217, trzy wielkie litery), np. `EUR`; każda inna wartość daje 400 z polem `currency`. Jeśli choć jedna pozycja ma stawkę 23%, 8% lub 5%, dodaj `exchangeRate` na poziomie faktury. To liczba złotych za jedną jednostkę waluty faktury, większa od zera, z maksymalnie 6 miejscami po przecinku. Za wybór kursu odpowiada wystawca. Brama nie pobiera go automatycznie; robią to [szablony n8n dla Sellfa i WooCommerce](examples/n8n/README.md), z NBP. Przy samych stawkach 0%, `zw`, `np` lub `oo` kurs jest opcjonalny. Dla `PLN` (waluta domyślna) pomiń kurs.

W [przykładzie w EUR](examples/invoice-foreign-currency.json) przy `"exchangeRate": 4.5005` podatek od 13 560 EUR netto wynosi 3 118,80 EUR (`P_14_1`) i 14 036,16 zł (`P_14_1W`). Brama przelicza VAT osobno dla każdej stawki i zaokrągla do grosza. Pozycje i sumy pozostają w walucie faktury.

Dla `ZAL` kurs dotyczy wpłaty, dla `ROZ` kwoty pozostałej po zaliczkach, a dla `KOR` różnicy ze znakiem. Jeśli faktura wymaga kilku kursów, wyślij surowy XML przez `POST /ksef/send`.

#### Identyfikacja nabywcy

`buyer` wymaga dokładnie jednego wariantu: `nip` (10 cyfr ASCII, dotychczasowa walidacja), `euVatNumber` (prefiks z FA(3) i 1–12 wielkich liter, cyfr, `+` lub `*`), `taxId` (1–50 znaków) albo `noId: true`. Brak lub kilka wariantów zwraca HTTP 400 z nazwą pola. `noId: false` nie wybiera wariantu. `name` i `address` nadal są wymagane; `address.country` domyślnie wynosi `PL` i musi należeć do słownika `KodyKrajow` FA(3).

`euVatNumber: "DE123456789"` emituje `KodUE=DE` i `NrVatUE=123456789`; dla Grecji prefiks VAT to `EL` (adres `GR`), dla Irlandii Północnej `XI` (np. adres `GB`). Lista XSD zawiera też `PL`. `taxId` emituje `KodKraju` z `address.country` oraz `NrID`, a `noId: true` — `BrakID=1`. XSD nie wymaga adresu poza Polską dla żadnego z tych wariantów ani zgodności prefiksu VAT z krajem adresu; brama nie dodaje takich ograniczeń. `JST` i `GV` pozostają równe `2`.

Przykład nabywcy:

```json
{"euVatNumber":"DE123456789","name":"TEST Beispiel GmbH","address":{"street":"Teststrasse 1","city":"10115 Berlin","country":"DE"}}
```

Pełne dane testowe: [nabywca UE i np II](examples/invoice-foreign-buyer.json), [WDT](examples/invoice-wdt.json). Wyślij plik do `POST /ksef/invoice` tak jak pozostałe przykłady. Dane identyfikacyjne są demonstracyjne. `0 WDT` wymaga `euVatNumber`; pozostałe warunki prawne doboru stawki i procedury leżą po stronie wystawcy. Walidacja schematu nie potwierdza uprawnienia do stawki ani aktywnego numeru VAT UE. Nabywca bez NIP nie zmienia wyboru ani uprawnień kontekstu — kontrolowany jest NIP sprzedawcy.

Korekta wymaga `type: "KOR"`, niepustego `correctionReason` oraz `correctedInvoice`: `issueDate` (YYYY-MM-DD), `invoiceNumber` i dokładnie jednego wariantu: `ksefNumber` albo `outsideKsef: true`. Pozycje zawierają **różnice**, nie pełne wartości po korekcie: `quantity × unitPrice` to zmiana netto. W KOR ilość może być ujemna (lecz nie zerowa), a cena ujemna; dla zwykłych faktur ilość pozostaje dodatnia i cena nieujemna. Np. ilość 1 i cena -10 przy 23% oznacza -10 netto, -2,30 VAT, -12,30 brutto. Zmianę stawki można zapisać jako ujemną pozycję starej stawki i dodatnią nowej. Builder nie emituje `StanPrzed`, bo korzysta z wariantu różnicowego dopuszczonego w dokumentacji `FaWiersz` schematu FA(3).

**Faktura zaliczkowa** (`type: "ZAL"`): `items` to pozycje **całego zamówienia** (trafiają do `Zamowienie`), a `advance` to otrzymana wpłata brutto, jeden wpis na stawkę: `"advance": [{"vatRate": 23, "gross": 2460}]`. Brama liczy z niej VAT „w stu” (kwota × stawka / (100 + stawka)), a `P_15` to suma wpłat. W `saleDate` podaj datę otrzymania wpłaty. Przy zamówieniu z kilkoma stawkami sam podajesz, której stawki dotyczy wpłata. `items[].discount` nie jest tu dostępny (FA(3) nie ma rabatu w zamówieniu): podaj cenę po rabacie. Ostatnią z kilku zaliczek, która domyka 100% zamówienia, wyślij surowym XML: musi wskazywać numery poprzednich zaliczek (art. 106f ust. 4 ustawy o VAT), a prosty format ich przy `ZAL` nie przyjmuje.

**Faktura rozliczeniowa** (`type: "ROZ"`): `items` to pełne wartości, a `advanceInvoices` to wystawione zaliczki z ich kwotami: `[{"ksefNumber": "…", "amounts": [{"vatRate": 23, "net": 2000, "vat": 460}]}]`. Zaliczka spoza KSeF: `"outsideKsef": true` i `"invoiceNumber"` zamiast `ksefNumber`. Przepisz `net` i `vat` z faktury zaliczkowej: `vat` niezgodny ze stawką o więcej niż 0,05 oraz zaliczka podana dwa razy zwracają 400. Podsumowania i `P_15` pokazują kwotę pozostałą po odjęciu zaliczek. Korekty tych faktur (`KOR_ZAL`, `KOR_ROZ`) wymagają surowego XML. Przykłady: [zaliczka](examples/invoice-advance.json), [rozliczenie](examples/invoice-settlement.json).

Opcjonalne `items[].discount` to nieujemna **kwota netto rabatu całej pozycji**, nieuwzględniona w `unitPrice` (nie procent). Maksymalnie 2 miejsca po przecinku; kwota nie może przekraczać `quantity × unitPrice`. Błędne wartości zwracają 400 z polem `items.N.discount`. Brak, `null` lub 0 pomija `P_10`. Dodatni rabat trafia do `P_10`; `P_11 = round(quantity × unitPrice − discount, 2)` i podsumowania netto/VAT/brutto uwzględniają rabat (zaokrąglanie AwayFromZero). W KOR obowiązuje ten sam wzór i wariant różnicowy bez `StanPrzed`; na ujemnej pozycji użyj braku/0 rabatu i zapisz obniżkę jako ujemną różnicę netto.

Przykład: `{"name":"Usługa z rabatem","quantity":3,"unitPrice":33.33,"discount":0.10,"vatRate":23}` daje `P_10=0.10`, netto 99,89, VAT 22,97 i brutto 122,86 PLN. Pełny plik: [faktura z rabatem](examples/invoice-discount.json). PDF pokazuje kolumnę „Rabat”.

Pełne przykłady: [zw](examples/invoice-exempt.json), [rabat](examples/invoice-discount.json), [nabywca zagraniczny](examples/invoice-foreign-buyer.json), [WDT](examples/invoice-wdt.json) i [korekta](examples/invoice-correction.json). Przykłady używają NIP demo środowiska TEST (`3202004132`); zastąp go własnym NIP-em (`$KSEF_NIP`, patrz [Szybki Start](#4-wyślij-pierwszą-fakturę)) przed wysłaniem. Pomocnik dla pierwszych czterech:

```bash
send() { jq --arg nip "$KSEF_NIP" --arg nr "FV/$(date +%s)" '.seller.nip=$nip | .invoiceNumber=$nr' "$1" |
  curl -s -X POST http://localhost:8080/ksef/invoice -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" -d @-; }
send examples/invoice-discount.json
send examples/invoice-foreign-buyer.json
send examples/invoice-wdt.json
send examples/invoice-exempt.json

# korekta wymaga numeru KSeF faktury korygowanej - wpisz go w pliku
curl -X POST http://localhost:8080/ksef/invoice \
  -H "X-Api-Key: $GATEWAY_API_KEY" -H "Content-Type: application/json" \
  -d @examples/invoice-correction.json
```


```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/invoice \
  -H "Content-Type: application/json" \
  -d '{
  "invoiceNumber": "FV/EXAMPLE/001/2026",
  "issueDate": "2026-03-24",
  "issuePlace": "Warszawa",
  "saleDate": "2026-03-24",
  "currency": "PLN",
  "type": "VAT",
  "seller": {"nip": "3202004132", "name": "Przykładowa Firma sp. z o.o.", "address": {"street": "ul. Sprzedawcy 10", "city": "00-001 Warszawa", "country": "PL"}, "email": "firma@example.com", "phone": "123456789"},
  "buyer": {"nip": "3202004132", "name": "Klient Testowy sp. z o.o.", "address": {"street": "ul. Kupiecka 5", "city": "30-001 Kraków", "country": "PL"}},
  "items": [{"name": "Usługa konsultingowa IT", "unit": "godz.", "quantity": 10, "unitPrice": 80.0, "vatRate": 23}, {"name": "Konfiguracja serwera", "unit": "szt.", "quantity": 1, "unitPrice": 200.0, "vatRate": 23}],
  "payment": {"paid": true, "date": "2026-03-24", "method": "transfer"}
}'
```

### Opcja 2: Surowy XML FA(3)

Dla systemów, które już generują XML KSeF (oprogramowanie księgowe, ERP):

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/send \
  -H "Content-Type: application/xml" \
  --data-binary @examples/invoice.xml
```

### Opcja 3: JSON odzwierciedlający XML (format xml-js)

Reprezentacja JSON 1:1 XML-a FA(3) w [formacie compact xml-js](https://www.npmjs.com/package/xml-js#compact-notation). Po zmianie XSD trzeba dostosować dane wejściowe i ponownie sprawdzić zgodność XML. Pełny przykład w [`examples/invoice.json`](examples/invoice.json). Konwerter przyjmuje jeden obiekt `Faktura`, nazwy elementów/atrybutów zgodne z `^[A-Za-z_][A-Za-z0-9._-]*$` (bez prefiksów namespace; domyślne `xmlns` jest dozwolone) oraz metadane `_text` i `_attributes`. DOCTYPE, instrukcje, deklaracje, komentarze i CDATA są odrzucane kodem 400. Limit wynosi 100 poziomów zagnieżdżenia JSON i 100 000 wartości (łącznie z obiektami, tablicami, atrybutami i tekstem); atrybuty są escapowane.

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/ksef/send/json \
  -H "Content-Type: application/json" \
  -d @examples/invoice.json
```

### Odpowiedź (wszystkie opcje)

```json
{
  "success": true,
  "data": {
    "ksefNumber": "1234567890-20260326-5EC118800000-05",
    "status": "accepted",
    "statusDescription": "Sukces"
  }
}
```

Wysyłka (`/ksef/send`, `/ksef/send/json`, `/ksef/invoice`) odpytuje status co 2 sekundy przez maksymalnie 60 sekund. Sukces wymaga kodu 200 i numeru KSeF, a odmowę oznaczają kody 405, 410, 415, 430, 435, 440, 450, 500 i 550; przy każdym innym kodzie (np. 100/150) brama czeka dalej. Chwilowy błąd odpytywania (sieć, 429, 5xx, otwarty wyłącznik SDK) nie kończy czekania; po 429 brama czeka co najmniej `Retry-After`, a gdy wykracza on poza te 60 sekund, odpowiada od razu.

Gdy faktura została przekazana do KSeF, a wynik nie jest sukcesem, odpowiedź 502 ma obok `error` także `data`:

```json
{
  "success": false,
  "error": "KSeF invoice status timeout after 60 seconds; acceptance is unknown. Check status before resending.",
  "data": { "status": "unknown", "sessionReferenceNumber": "...", "invoiceReferenceNumber": "..." }
}
```

- `status: "unknown"` — KSeF mógł przyjąć fakturę. **Nie wysyłaj jej ponownie przed sprawdzeniem wyniku.** Gdy błąd wystąpił przy samym wysłaniu, `invoiceReferenceNumber` ma wartość `null`.
- `status: "rejected"` — KSeF odrzucił fakturę jednym z powyższych kodów odmowy; `data.code` to ten kod. Przy kodzie 440 (duplikat) `originalKsefNumber` i `originalSessionReferenceNumber` wskazują oryginał, jeśli KSeF je poda.

Wynik sprawdzisz po numerach z `data` (trasy z domyślnego zestawu `safe`; przy wielu firmach dodaj `X-KSeF-NIP` sprzedawcy):

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" \
  "http://localhost:8080/ksef/v2/sessions/$SESSION_REFERENCE_NUMBER/invoices/$INVOICE_REFERENCE_NUMBER"
```

W odpowiedzi `status.code` 200 i `ksefNumber` oznaczają przyjętą fakturę, a kody odmowy wymienione wyżej odrzuconą; przy każdym innym kodzie wynik nie jest jeszcze znany. Bez numeru faktury użyj `GET /ksef/v2/sessions/{referenceNumber}/invoices` i szukaj faktury w `invoices`. Pusta lista tuż po błędzie nie dowodzi, że KSeF jej nie otrzymał — sprawdź ponownie później.

### Odpowiedzi błędów

Każdy endpoint zwraca ten sam kształt przy błędzie: `{"success": false, "data": null, "error": "..."}` (`data` wypełnia tylko wysyłka, jak opisano wyżej). Kod statusu HTTP mówi, czy ponowić próbę i jak:

| Status | Znaczenie | Co zrobić |
|--------|---------|------------|
| `400` | Złe dane wejściowe (brak NIP, nieprawidłowy XML, źle sformowane ciało) | Popraw żądanie, nie ponawiaj bez zmian |
| `401` | Brakujący lub zły nagłówek `X-Api-Key` - patrz [Bezpieczeństwo](#bezpieczeństwo) | Wyślij poprawny klucz API usługi |
| `429` | Zaraz przekroczysz (albo przekroczyłeś) limit żądań KSeF | Poczekaj tyle, ile mówi nagłówek `Retry-After` (sekundy), potem ponów |
| `502` | API KSeF odrzuciło żądanie albo nie ma połączenia z KSeF lub usługą PDF (nazwa usługi w `error`) | Sprawdź `error` po kod/wiadomość błędu KSeF, a przy wysyłce także `data.status`; nie zawsze bezpiecznie ponowić bez zastanowienia |
| `504` | KSeF lub usługa PDF nie odpowiedziały w czasie (nazwa usługi w `error`) | Odczyt ponów później; po wysyłce najpierw sprawdź, czy KSeF przyjął fakturę |
| `503` | Jedno z: `GATEWAY_API_KEY` w ogóle nie skonfigurowany na usłudze, wyłącznik obwodu SDK KSeF jest otwarty albo usługa czeka na klucze publiczne KSeF (oba mają nagłówek `Retry-After` - poczekaj i ponów), albo usługa nie jest jeszcze uwierzytelniona dla tego NIP-u (`TokenPool` wciąż startuje - brak `Retry-After`, ponów wkrótce) | Sprawdź wiadomość `error`, żeby wiedzieć który przypadek |
| `500` | Nieoczekiwany błąd w samej usłudze | Sprawdź logi usługi; proszę zgłoś issue |

Odpowiedzi `429` oraz `503` z wyłącznika obwodu i z czekania na klucze zawierają nagłówek `Retry-After` (sekundy) - uszanuj go zamiast ponawiać natychmiast, szczególnie przy [endpointach odbierania z limitem żądań](#odbieranie-faktur).

---

## Generowanie PDF

```bash
# Pobierz PDF z kodem QR po numerze KSeF (jedno wywołanie - wewnętrznie pobiera XML z KSeF)
curl -H "X-Api-Key: $GATEWAY_API_KEY" -o faktura.pdf "http://localhost:8080/ksef/invoice/$KSEF_NUMBER/pdf"

# Wygeneruj PDF bezpośrednio z XML
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST http://localhost:8080/pdf/invoice \
  -H "Content-Type: application/xml" \
  --data-binary @examples/invoice.xml -o faktura.pdf

# Wygeneruj PDF z kodem QR
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST "http://localhost:8080/pdf/invoice?nrKSeF=$KSEF_NUMBER" \
  -H "Content-Type: application/xml" \
  --data-binary @examples/invoice.xml -o faktura.pdf
```

PDF-y są generowane przy użyciu oficjalnej biblioteki [CIRFMF/ksef-pdf-generator](https://github.com/CIRFMF/ksef-pdf-generator) (FA(1), FA(2), FA(3), polskie tłumaczenia; wersja przypięta w submodule `pdf-service/lib`, zmiany w [CHANGELOG.md](CHANGELOG.md)). Kody QR zawierają URL weryfikacyjny KSeF z hashem SHA-256 - skanowalny i weryfikowany przez KSeF.

### Konfiguracja usługi PDF (`PDF_SERVICE_URL` / `PDF_SERVICE_SECRET`)

Generowanie PDF to osobna usługa (`ksef-pdf`), którą brama woła po HTTP. Jak ją wskazać, zależy od tego, gdzie stoi:

- **Lokalnie (docker compose) albo płatny Render (private networking):** zostaw domyślne - brama woła ją po sieci prywatnej (`http://ksef-pdf:3000`, a na Render `fromService … hostport`). Bez sekretu. `PDF_SERVICE_URL` bez schematu (`host:port`) jest OK - brama sama dostawia `http://`.
- **Darmowy Render:** darmowe web services **nie mogą przyjmować ruchu po sieci prywatnej**, więc bramy nie dobijesz do usługi PDF wewnętrznie. Ustaw `PDF_SERVICE_URL` na **publiczny adres** usługi PDF (`https://<twoja-usluga-pdf>.onrender.com`) i ustaw **ten sam** `PDF_SERVICE_SECRET` na obu usługach (Blueprint z `render.yaml` generuje go sam i przekazuje do usługi PDF). Brama wysyła go jako nagłówek `X-Pdf-Secret`, a usługa PDF odrzuca żądania bez niego (`403`) - dzięki temu publiczny endpoint PDF nie jest otwarty. Wygeneruj: `openssl rand -hex 32`.

Gdy `PDF_SERVICE_SECRET` jest pusty, usługa PDF jest otwarta (do użytku w sieci prywatnej). `GET /health` zawsze pomija ten check.

---

## Odbieranie Faktur

KSeF nie wysyła powiadomień e-mail/webhook - faktury wystawione na Ciebie po prostu leżą w systemie. Te endpointy pozwalają je znaleźć bez wcześniejszej znajomości ich numeru KSeF.

Oba endpointy szukają faktur, gdzie **Twój NIP jest nabywcą** (`Podmiot2`), zgodnie z tym, jak KSeF rozwiązuje kontekst wywołującego - patrz [Tryb Multi-NIP](#tryb-multi-nip), jeśli prowadzisz usługę dla więcej niż jednej firmy: przekaż `X-KSeF-NIP`, żeby wybrać, w skrzynce którego NIP-u szukać. Wymaga tokenu z uprawnieniem `InvoiceRead` - patrz uwaga w [Token Produkcyjny](#token-produkcyjny-krok-po-kroku).

### Przeglądaj to, co odebrałeś

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" "http://localhost:8080/ksef/invoices/received?from=2026-06-01&to=2026-07-01" \
  -H "X-KSeF-NIP: $KSEF_NIP"
```

```json
{
  "success": true,
  "data": {
    "invoices": [
      {
        "ksefNumber": "8094031464-20260701-3EA2E3400000-26",
        "invoiceNumber": "FV/DOSTAWCA/2026/042",
        "issueDate": "2026-07-01T00:00:00+00:00",
        "permanentStorageDate": "2026-07-01T06:54:30.083815+00:00",
        "sellerNip": "8094031464",
        "sellerName": "Dostawca Testowy sp. z o.o.",
        "netAmount": 555, "grossAmount": 682.65, "vatAmount": 127.65,
        "currency": "PLN",
        "hasAttachment": false
      }
    ],
    "hasMore": false
  }
}
```

Pobierz PDF tak samo, jak dla faktury, którą wysłałeś - `GET /ksef/invoice/{ksefNumber}/pdf` działa dla obu ról, żaden dodatkowy endpoint nie jest potrzebny.

| Parametr zapytania | Domyślnie | Uwagi |
|---|---|---|
| `from` | 30 dni temu | Data/data-czas ISO 8601 |
| `to` | teraz | Data/data-czas ISO 8601. **KSeF ogranicza zakres `from`-`to` do 3 miesięcy na wywołanie** - przechodź przez starszą historię kilkoma wywołaniami |
| `page` | `0` | Offset strony liczony od zera |
| `pageSize` | `50` | Max faktur na stronę |

### Odpytuj o nowe faktury (synchronizacja / powiadomienia)

```bash
# Pierwsze wywołanie - jeszcze bez checkpointu
curl -H "X-Api-Key: $GATEWAY_API_KEY" "http://localhost:8080/ksef/invoices/received/new" -H "X-KSeF-NIP: $KSEF_NIP"
# → {"invoices": [...], "nextSince": "2026-07-01T07:00:00Z"}

# Zapisz nextSince samodzielnie, przekaż z powrotem następnym razem - wrócą tylko naprawdę nowe faktury
curl -H "X-Api-Key: $GATEWAY_API_KEY" "http://localhost:8080/ksef/invoices/received/new?since=2026-07-01T07:00:00Z" -H "X-KSeF-NIP: $KSEF_NIP"
```

Podłącz to do workflow cron/n8n odpytującego co 15-30 minut, żeby dostawać powiadomienia (e-mail/Slack/webhook), gdy coś nowego się pojawi - sama usługa pozostaje bezstanowa, Twój workflow trzyma checkpoint.

Endpoint `query/metadata` KSeF (który to opakowuje) jest ograniczony do **20 żądań/godzinę** - własny limiter żądań usługi egzekwuje to proaktywnie (429 z `Retry-After`, zanim żądanie w ogóle dotrze do KSeF). Nie odpytuj częściej niż co 15 minut, zgodnie z zaleceniem samego KSeF. Przy bardzo dużym wolumenie faktur użyj zamiast tego surowego endpointu `invoice-download/export-invoices` (asynchroniczny eksport wsadowy) - jeszcze nie opakowanego tutaj w przyjazny endpoint.

Limiter nalicza każdą rzeczywistą próbę HTTP klienta SDK: każdą stronę pollingu, otwarcie/wysłanie/zamknięcie sesji, odpytanie statusu i ponowienie. Przyjazne i surowe endpointy współdzielą budżet operacji niezależnie od wielkości liter trasy. Chronione operacje mają osobne liczniki per NIP i kategoria (dla jednego wychodzącego IP); operacje anonimowe współdzielą limit per IP. `/health`, `/ksef/status` i `/ksef/contexts` nie zużywają budżetu KSeF. Gateway respektuje również `Retry-After` otrzymany z KSeF.

Liczniki są przechowywane **w pamięci jednej repliki**, zerują się po restarcie i nie synchronizują z innymi instancjami ani klientami korzystającymi z tego samego NIP-u/IP. Stosowane są domyślne limity produkcyjne MF (w tym osobne limity zamknięcia sesji z API 2.8.0); indywidualnie zmieniony profil KSeF może mieć inne wartości. Przyszły globalny limit per IP jest według changeloga MF 2.8.0 wyłączony. Przy odmowie w środku workflow wcześniejsze operacje mogły już zostać wykonane; przed ponowną wysyłką sprawdź stan sesji/faktury.

**Gotowy do zaimportowania przykład n8n:** [`examples/n8n/receive-invoices.json`](examples/n8n/receive-invoices.json) ([wersja polska](examples/n8n/receive-invoices-PL.json)) - odpytuje `/ksef/invoices/received/new` co 20 minut, trzyma checkpoint we własnych danych statycznych workflow, pobiera PDF każdej nowej faktury na dysk i wysyła jeden mail SMTP na fakturę z PDF-em w załączniku. Ustaw `notifyEmailFrom`/`notifyEmailTo` i wybierz credential SMTP w `Send Email`; checkpoint zapisuje się dopiero po udanej wysyłce całej partii, a ponowienie po błędzie może powtórzyć maile.

---

## Faktury, Które Wystawiłeś

`GET /ksef/invoices/issued` przegląda faktury, gdzie **Twój NIP jest sprzedawcą** (`Podmiot1`) - lustrzane odbicie [Odbierania Faktur](#odbieranie-faktur) powyżej, na sytuację gdy już wiesz, że coś wysłałeś, ale nie masz pod ręką numeru KSeF (np. zgubiłeś odpowiedź, albo budujesz ekran "moje faktury"). Ta sama autoryzacja, te same limity żądań, ten sam wybór multi-NIP przez `X-KSeF-NIP`.

```bash
curl "http://localhost:8080/ksef/invoices/issued?from=2026-06-01&to=2026-07-01" \
  -H "X-Api-Key: $GATEWAY_API_KEY" \
  -H "X-KSeF-NIP: $KSEF_NIP"
```

```json
{
  "success": true,
  "data": {
    "invoices": [
      {
        "ksefNumber": "8094031464-20260701-3EA2E3400000-26",
        "invoiceNumber": "FV/2026/001",
        "issueDate": "2026-07-01T00:00:00+00:00",
        "permanentStorageDate": "2026-07-01T06:54:30.083815+00:00",
        "buyerIdentifierType": "Nip",
        "buyerIdentifierValue": "5265877635",
        "buyerName": "Klient Testowy sp. z o.o.",
        "netAmount": 555, "grossAmount": 682.65, "vatAmount": 127.65,
        "currency": "PLN",
        "hasAttachment": false
      }
    ],
    "hasMore": false
  }
}
```

Tożsamość nabywcy to `buyerIdentifierType`/`buyerIdentifierValue` zamiast płaskiego pola NIP - KSeF dopuszcza nabywców identyfikowanych czymś innym niż NIP (np. `VatUe` dla numerów VAT UE), w przeciwieństwie do sprzedawców, którzy zawsze są identyfikowani przez NIP.

Te same parametry zapytania `from`/`to`/`page`/`pageSize` i limit 3-miesięcznego zakresu co w [Odbieraniu Faktur](#odbieranie-faktur). Pobierz PDF tym samym endpointem `GET /ksef/invoice/{ksefNumber}/pdf` używanym wszędzie indziej. Nie ma tu wariantu odpytywania/`new` - w przeciwieństwie do faktur odebranych od kogoś innego, już wiesz, kiedy coś wysłałeś, więc nie ma o czym być powiadamianym.

---

## Integracja z E-Commerce (Sellf, WooCommerce itd.)

KSeF Gateway to samodzielna usługa - wdróż ją osobno i wywołuj jej API ze swojej platformy e-commerce. Żadnych wtyczek, żadnego SDK, tylko HTTP.

### Przepływ

```
Klient płaci → Webhook platformy → (opcjonalnie: transformacja n8n) → POST /ksef/invoice → numer KSeF
```

### Opcja 1: Integracja bezpośrednia

Dodaj wywołanie `POST /ksef/invoice` w handlerze udanej płatności:

```bash
curl -H "X-Api-Key: $GATEWAY_API_KEY" -X POST https://twoj-serwer-ksef.onrender.com/ksef/invoice \
  -H "Content-Type: application/json" \
  -d '{
  "invoiceNumber": "FV/EXAMPLE/001/2026",
  "issueDate": "2026-03-24",
  "issuePlace": "Warszawa",
  "saleDate": "2026-03-24",
  "currency": "PLN",
  "type": "VAT",
  "seller": {"nip": "3202004132", "name": "Przykładowa Firma sp. z o.o.", "address": {"street": "ul. Sprzedawcy 10", "city": "00-001 Warszawa", "country": "PL"}, "email": "firma@example.com", "phone": "123456789"},
  "buyer": {"nip": "3202004132", "name": "Klient Testowy sp. z o.o.", "address": {"street": "ul. Kupiecka 5", "city": "30-001 Kraków", "country": "PL"}},
  "items": [{"name": "Usługa konsultingowa IT", "unit": "godz.", "quantity": 10, "unitPrice": 80.0, "vatRate": 23}, {"name": "Konfiguracja serwera", "unit": "szt.", "quantity": 1, "unitPrice": 200.0, "vatRate": 23}],
  "payment": {"paid": true, "date": "2026-03-24", "method": "transfer"}
}'
```

### Opcja 2: n8n jako pośrednik (no-code, zalecane)

Większość platform wysyła webhooki we własnym formacie, nie w formacie KSeF. Użyj [n8n](https://n8n.io/), żeby to przetłumaczyć:

1. **Węzeł Webhook** - odbiera webhook płatności z Twojej platformy (Sellf, WooCommerce, Stripe itd.)
2. **Węzeł Transform** - mapuje JSON platformy na format faktury KSeF (sprzedawca, nabywca, pozycje)
3. **Węzeł HTTP Request** - wysyła `POST /ksef/invoice` do Twojej usługi

Zero zmian kodu w Twojej platformie e-commerce. Skonfiguruj URL webhooka w ustawieniach platformy, resztą zajmie się n8n.

Gotowe do zaimportowania workflow w [`examples/n8n/`](examples/n8n/):
- **Sellf → KSeF** (`sellf-ksef.json`) - produkty cyfrowe, identyfikator i stawka według kraju nabywcy: PL → NIP i `defaultVatRate`, UE → VAT UE i `euB2bVatRate` (`np II`), poza UE → taxId i `exportVatRate` (`np I`). Brak lub błędny identyfikator kończy się pominięciem z powodem, bez wysyłki. Zagraniczny B2C/OSS jest poza zakresem; [szczegóły konfiguracji](examples/n8n/README.md#sellf-buyer-country-and-identifier--fields-and-rate).
- **WooCommerce → KSeF** (`woocommerce-ksef.json`) - zamówienia WooCommerce, identyfikator nabywcy według kraju; VAT z pozycji dla PL, konfigurowalne stawki dla firm zagranicznych (domyślnie `0 WDT` / `0 EX` dla towarów), pomijanie brakujących lub niespójnych identyfikatorów
- Oba szablony sklepowe wystawiają faktury za zamówienia w walucie obcej z polskim VAT po kursie średnim NBP z ostatniego dnia roboczego przed dniem zapłaty.
- **Odbieranie i Pobieranie Faktur** (`receive-invoices.json`) - odpytuje o faktury wystawione *na Ciebie* co 20 minut, pobiera PDF-y, z checkpointem, żeby nic nie zostało pominięte ani zeskanowane ponownie - patrz [Odbieranie Faktur](#odbieranie-faktur)
- **Alert e-mail o błędzie** ([`error-alert.json`](examples/n8n/error-alert.json), [PL](examples/n8n/error-alert-PL.json)) - alert SMTP po awarii workflow; [konfiguracja Error Workflow](examples/n8n/README.md#error-alert-e-mail).

Szablony Sellf/WooCommerce wymagają credentiala Header Auth, sekretu podpisu (preferowana zmienna środowiskowa, z fallbackiem do `webhookSecret` w Configuration) i sekwencyjnych wykonań. Sekret w Configuration jest widoczny w eksporcie workflow — nie udostępniaj go. Przed aktywacją przeczytaj [konfigurację i ograniczenia deduplikacji](examples/n8n/README.md#commercial-workflow-safety-sellf-and-woocommerce).

### Wdróż usługę

Potrzebujesz działającej instancji KSeF Gateway. Wybierz jedną:

- **[Wdróż na Render](https://render.com/deploy?repo=https://github.com/jurczykpawel/ksef-gateway)** (jednym kliknięciem, darmowy tier)
- **StackPilot**: `./local/deploy.sh ksef-gateway --ssh=vps` ([github.com/jurczykpawel/stackpilot](https://github.com/jurczykpawel/stackpilot))
- **Docker Compose**: `docker compose up` (self-hosted)

---

## Jak Działa Generator Tokenów

Generator tokenów automatyzuje to, co normalnie wymaga kwalifikowanego podpisu elektronicznego. Działa **tylko w środowisku TEST**, używając certyfikatu samopodpisanego.

```
Krok 1: Wygeneruj losowy NIP z poprawną sumą kontrolną
Krok 2: POST /auth/challenge → pobierz jednorazowe wyzwanie z KSeF
Krok 3: Utwórz certyfikat X.509 samopodpisany (akceptowany tylko na TEST)
Krok 4: Zbuduj XML AuthTokenRequest, podpisz XAdES
Krok 5: POST /auth/xades-signature → wyślij podpisane żądanie autoryzacji
Krok 6: Odpytuj GET /auth/{ref} aż status = 200 (autoryzacja zakończona)
Krok 7: POST /auth/token/redeem → dostań accessToken + refreshToken
Krok 8: POST /tokens → wygeneruj token KSeF z InvoiceRead + InvoiceWrite
Krok 9: Odpytuj aż status tokenu = Active
```

Wynik: `KSEF_TOKEN`, `KSEF_NIP`, `KSEF_ENV` - wklej do `.env`.

Token żyje aż do unieważnienia. Usługa używa go codziennie: szyfruje go kluczem publicznym KSeF, dostaje JWT, auto-odświeża przed wygaśnięciem.

### Jak Działa Generator Certyfikatów

`docker compose --profile tools run --rm cert-generator` robi certyfikatowy odpowiednik - też **tylko TEST**, używając jednorazowego certyfikatu samopodpisanego:

```
Krok 1: Wygeneruj losowy NIP z poprawną sumą kontrolną
Krok 2: Utwórz certyfikat X.509 samopodpisany (akceptowany tylko na TEST)
Krok 3: POST /auth/challenge → pobierz jednorazowe wyzwanie z KSeF
Krok 4: Zbuduj XML AuthTokenRequest, podpisz XAdES
Krok 5: POST /auth/xades-signature → wyślij podpisane żądanie autoryzacji
Krok 6: Odpytuj GET /auth/{ref} aż status = 200 (autoryzacja zweryfikowana)
Krok 7: Wyeksportuj certyfikat + klucz prywatny jako PEM do ./output
```

Wynik: `test-cert.crt`, `test-cert.key`, `test-cert.nip` w `./output` - te same pliki, które dostajesz pobierając prawdziwy certyfikat produkcyjny z portalu, tylko samopodpisane zamiast wydanego przez MF. W przeciwieństwie do generatora tokenów, zatrzymuje się po zweryfikowaniu, że autoryzacja się powiodła - dowodzi, że kod ładowania certyfikatu w usłudze działa, nie tworzy długo żyjących poświadczeń.

### KSeF wchodzi obowiązkowo — etapami

Obowiązek e-fakturowania przez KSeF jest w Polsce wprowadzany etapami i obejmuje zarówno **wystawianie**, jak i **odbieranie** faktur — kolejne grupy firm są nim stopniowo obejmowane. Dokładne terminy i zwolnienia bywają aktualizowane, więc to, co dotyczy Twojej firmy, sprawdź w oficjalnym źródle: [podatki.gov.pl/ksef](https://www.podatki.gov.pl/ksef/).

Wniosek jest prosty: prędzej czy później integracja z KSeF przestaje być opcjonalna. Lepiej mieć ją gotową i przetestowaną wcześniej, niż wdrażać na ostatnią chwilę — poniższa konfiguracja produkcyjna właśnie to umożliwia.

### Test vs Produkcja

| Krok | TEST | PRODUKCJA |
|------|------|------------|
| Dowód tożsamości | Certyfikat samopodpisany (automatyczny) | Profil Zaufany (darmowy), kwalifikowany podpis elektroniczny, albo kwalifikowana pieczęć elektroniczna |
| NIP | Losowy, dowolna wartość | Prawdziwy, zarejestrowany w urzędzie skarbowym |
| Generowanie tokenu | Ten sam przepływ | Ten sam przepływ |
| Kto to robi | Skrypt (jedna komenda) | Właściciel firmy albo upoważniony przedstawiciel (jednorazowo) |

### Token Produkcyjny (krok po kroku)

Uzyskanie tokenu produkcyjnego zajmuje około 10 minut i dla większości firm **nic nie kosztuje**. **Profil Zaufany jest darmowy** (prawdopodobnie masz go już przez logowanie do banku albo mObywatel) i wystarcza do wygenerowania tokenu - **nie** musisz kupować kwalifikowanego podpisu elektronicznego.

> **Jednoosobowa działalność gospodarcza (JDG):** Zaloguj się bezpośrednio, żadna wcześniejsza rejestracja nie jest potrzebna.
> **Spółki (sp. z o.o., SA, fundacje):** Przed pierwszym logowaniem złóż formularz **ZAW-FA** w urzędzie skarbowym - jednorazowa formalność - chyba że firma ma już kwalifikowaną pieczęć elektroniczną przypisaną do swojego NIP-u, która to zastępuje.

**Przez Aplikację Podatnika KSeF 2.0:**

1. Wejdź na [ap.ksef.mf.gov.pl](https://ap.ksef.mf.gov.pl/)
2. Kliknij **Zaloguj** i uwierzytelnij się jednym z:
   - **Profil Zaufany** (ePUAP / mObywatel / logowanie bankiem) - darmowe, bez wcześniejszej konfiguracji, najłatwiejsza ścieżka dla JDG
   - Podpis kwalifikowany (SimplySign, Certum, Szafir)
   - Pieczęć kwalifikowana (tylko firmy - też zastępuje wymóg ZAW-FA powyżej)
   - e-Dowód (elektroniczny dowód osobisty z NFC)
3. Wpisz **NIP** swojej firmy i kliknij **Uwierzytelnij**
4. Przejrzyj i podpisz żądanie uwierzytelnienia
5. Przejdź do zakładki **Tokeny**
6. Kliknij **Generuj token**
7. Wpisz opisową **nazwę** tokenu (np. "ksef-gateway API")
8. Wybierz uprawnienia:
   - **Wystawianie faktur** (InvoiceWrite) - wysyłanie faktur
   - **Odczyt faktur** / **Przeglądanie faktur** (InvoiceRead) - pobieranie faktur (**wymagane** też dla [Odbierania Faktur](#odbieranie-faktur) i [Faktur, Które Wystawiłeś](#faktury-które-wystawiłeś) - `/ksef/invoices/received`, `/ksef/invoices/issued` i `/ksef/invoice/{ksefNumber}` wszystkie tego potrzebują, nie tylko `/ksef/send`)
9. Potwierdź swoją metodą uwierzytelniania
10. **Skopiuj token natychmiast** - jest wyświetlany tylko raz
11. Ustaw w swoim `.env`:
    ```
    KSEF_TOKEN=<token, który właśnie skopiowałeś>
    KSEF_NIP=<NIP Twojej firmy>
    KSEF_ENV=PRODUCTION
    ```
12. Zrestartuj usługę. Żadnych zmian kodu, żadnego przebudowywania - tylko zmienne środowiskowe powyżej.

Musisz to zrobić tylko raz. Jeśli zgubisz token, unieważnij go w portalu i wygeneruj nowy.

> **Kto może wygenerować token?** Tylko osoba upoważniona do reprezentowania firmy (właściciel, członek zarządu wpisany w KRS, albo ktoś z uprawnieniem KSeF nadanym przez nich).

### Autoryzacja Certyfikatem (Alternatywa dla Tokenów)

Zamiast tokenu usługa może uwierzytelniać się **certyfikatem KSeF** - parą certyfikat + klucz prywatny wydaną przez portal KSeF. Każde (ponowne) logowanie jest podpisywane certyfikatem (XAdES) zamiast prezentowania statycznego sekretu. To oficjalnie wspierana ścieżka autoryzacji.

**Wypróbuj najpierw na TEST:**

```bash
docker compose --profile tools run --rm cert-generator
```

Jedna komenda generuje jednorazowy certyfikat samopodpisany, weryfikuje że faktycznie uwierzytelnia się w żywym API KSeF TEST i zapisuje `test-cert.crt` + `test-cert.key` do `./output`, plus losowy NIP, którym się zarejestrował. Wskaż `KSEF_CERT_PATH`/`KSEF_KEY_PATH`/`KSEF_NIP` na te pliki z `KSEF_ENV=TEST`, żeby wypróbować cały przepływ przed dotknięciem prawdziwego certyfikatu. Certyfikaty samopodpisane działają tylko na TEST - produkcja potrzebuje prawdziwego z portalu, poniżej.

**Uzyskanie certyfikatu produkcyjnego:**

1. Zaloguj się na [ap.ksef.mf.gov.pl](https://ap.ksef.mf.gov.pl/) tak samo jak dla tokenu (Profil Zaufany, podpis kwalifikowany itd.)
2. Przejdź do **Certyfikaty** → **Wnioskuj o certyfikat**
3. Nazwij certyfikat i ustaw hasło chroniące klucz prywatny (portal egzekwuje własne zasady dla obu - postępuj zgodnie z tym, o co aktualnie pyta formularz)
4. Pobierz dwa wygenerowane pliki: certyfikat (`.crt`) i klucz prywatny (`.key`), oba w formacie PEM

**Używanie go w usłudze:**

```
KSEF_CERT_PATH=/app/certs/company.crt
KSEF_KEY_PATH=/app/certs/company.key
KSEF_KEY_PASSWORD=<tylko jeśli klucz prywatny jest chroniony hasłem>
KSEF_NIP=<NIP Twojej firmy>
KSEF_ENV=PRODUCTION
```

Albo per-kontekst w `contexts.json`:

```json
{
  "nip": "1234567890",
  "certificatePath": "/app/certs/company.crt",
  "privateKeyPath": "/app/certs/company.key",
  "privateKeyPassword": "tylko-jesli-zaszyfrowany",
  "label": "Firma A (certyfikat)"
}
```

Zamontuj pliki cert/klucz tylko do odczytu, tak samo jak `contexts.json`:

Kontenery działają bez roota: API jako `app` (UID 1654, dodatkowa grupa 1000 dla Render Secret Files), PDF jako `node` (UID 1000). Montowane `contexts.json`, certyfikaty i klucze muszą być czytelne dla użytkownika API; zachowaj montowanie `:ro`. Na hoście Linux możesz nadać plikom właściciela UID 1654 i tryb `0400` (katalogom `0500`) albo grupę GID 1000 i tryb `0440` (katalogom `0550`). Nie dawaj kluczom odczytu dla wszystkich. Uprawnienia bind mountów ustawia host; obraz nie może zmienić plików zamontowanych tylko do odczytu.

```yaml
volumes:
  - ./certs:/app/certs:ro
```

Kontekst potrzebuje dokładnie jednego z: `token`, `certificatePath` + `privateKeyPath`, albo `certificateContent` + `privateKeyContent`. Wszystko inne (endpointy, limity żądań, multi-NIP) działa identycznie niezależnie od tego, którego używa kontekst.

**Brak dostępnych montowań plików (Lambda, Container Apps)?** Użyj zamiast tego `certificateContent`/`privateKeyContent` (albo `KSEF_CERT_CONTENT`/`KSEF_KEY_CONTENT`) - surowego tekstu PEM zamiast ścieżki. Preferuj formę opartą na ścieżce wszędzie, gdzie montowanie pliku jest praktyczne (bind mount Docker Compose, Render Secret Files) - plik pozostaje poza zwykłymi zrzutami zmiennych środowiskowych (`docker inspect`, listy procesów) w sposób, w jaki sekret oparty na treści nie może. Patrz [Wdrożenie w Chmurze](#wdrożenie-w-chmurze), jak to jest podłączone na każdej platformie.

---

## Konfiguracja

| Zmienna | Wymagana | Domyślnie | Opis |
|----------|----------|---------|-------------|
| `GATEWAY_API_KEY` | Tak | - | Współdzielony sekret, który wywołujący muszą wysyłać jako `X-Api-Key` - patrz [Bezpieczeństwo](#bezpieczeństwo). Usługa zawodzi domknięta (503), jeśli nieustawiona |
| `KSEF_TOKEN` | Tak* | - | Token autoryzacji KSeF |
| `KSEF_CERT_PATH` | Tak* | - | Ścieżka do certyfikatu KSeF (PEM) - alternatywa dla `KSEF_TOKEN`, patrz [Autoryzacja Certyfikatem](#autoryzacja-certyfikatem-alternatywa-dla-tokenów) |
| `KSEF_KEY_PATH` | Tak* | - | Ścieżka do klucza prywatnego certyfikatu (PEM) - wymagana razem z `KSEF_CERT_PATH` |
| `KSEF_CERT_CONTENT` | Tak* | - | Certyfikat KSeF jako surowa treść PEM - alternatywa dla `KSEF_CERT_PATH` na platformach bez montowania plików |
| `KSEF_KEY_CONTENT` | Tak* | - | Klucz prywatny jako surowa treść PEM - wymagany razem z `KSEF_CERT_CONTENT` |
| `KSEF_KEY_PASSWORD` | Nie | - | Hasło do klucza prywatnego, jeśli jest zaszyfrowany (działa z formą ścieżki albo treści) |
| `KSEF_NIP` | Tak | - | NIP dla kontekstu autoryzacji |
| `KSEF_ENV` | Nie | `TEST` | Środowisko API i PDF: `TEST`, `DEMO`, `PRODUCTION` (aliasy: `PRD`, `PROD`). Wielkość liter i skrajne białe znaki są ignorowane; pusta wartość oznacza `TEST`. Nieznana wartość zatrzymuje start bramki. |
| `KSEF_SDK_ENDPOINTS` | Nie | `safe` | Wystawione trasy SDK: `safe`, `all` lub lista grup / `grupa/metoda`; błędna wartość zatrzymuje start. |
| `KSEF_API_PORT` | Nie | `8080` | Port API usługi |
| `KSEF_API_BIND` | Nie | `127.0.0.1` | Interfejs hosta, na którym Docker Compose wystawia API. Domyślnie tylko ta maszyna; `0.0.0.0` przyjmuje połączenia z innych hostów. |
| `KSEF_QR_URL` | Nie | Z `KSEF_ENV` | Bazowy URL weryfikacji QR: TEST → `https://qr-test.ksef.mf.gov.pl`, DEMO → `https://qr-demo.ksef.mf.gov.pl`, PRODUCTION/PRD → `https://qr.ksef.mf.gov.pl`. Jawna wartość w serwisie PDF ma pierwszeństwo; brak/nieznane środowisko → TEST (nieznane: jednorazowe ostrzeżenie). |
| `KSEF_CONTEXTS_FILE` | Nie | `/app/contexts.json` | Ścieżka do pliku konfiguracji multi-NIP |
| `GATEWAY_LICENSE` | Nie | - | Klucz licencji multi-NIP - potrzebny tylko dla więcej niż 1 NIP, patrz [Licencjonowanie Multi-NIP](#licencjonowanie-multi-nip) |

\* Podaj dokładnie jedno: `KSEF_TOKEN`, `KSEF_CERT_PATH` + `KSEF_KEY_PATH`, albo `KSEF_CERT_CONTENT` + `KSEF_KEY_CONTENT`.

### Tryb Multi-NIP

Żeby obsługiwać faktury dla wielu firm, stwórz plik `contexts.json`:

```json
[
  {
    "nip": "1234567890",
    "token": "token-ksef-dla-firmy-a",
    "label": "Firma A",
    "apiKeys": ["sha256:0000000000000000000000000000000000000000000000000000000000000000"]
  },
  {
    "nip": "0987654321",
    "certificatePath": "/app/certs/firma-b.crt",
    "privateKeyPath": "/app/certs/firma-b.key",
    "label": "Firma B (certyfikat)"
  }
]
```

`GATEWAY_API_KEY` jest kluczem **administracyjnym**: obejmuje wszystkie aktywne NIP-y i wszystkie włączone endpointy. Klientom udostępniaj osobne, losowe klucze. Opcjonalne `apiKeys` przypisuje ich skróty do kontekstów; bez tego pola dotychczasowe zachowanie pozostaje bez zmian. Powyższe zera to placeholder, zastąp je rzeczywistym skrótem. Nigdy nie zapisuj jawnych kluczy w repozytorium.

```bash
KEY=$(openssl rand -hex 32)
printf '%s' "$KEY" | shasum -a 256
# wpisz do apiKeys: "sha256:<64 cyfry szesnastkowe z wyniku>"
# klient wysyła oryginalny KEY w X-Api-Key
```

Klucz klienta działa wyłącznie dla NIP-ów zawierających jego skrót. Można przypisać ten sam skrót wielu NIP-om i wiele skrótów jednemu NIP-owi. Dla jednego NIP-u jest on domyślny; dla kilku wymagany jest `X-KSeF-NIP` (brak: **400**). Cudzy NIP w nagłówku lub treści sprzedawcy oznacza **403** `{ "success": false, "error": "API key is not authorized for NIP ..." }`, niezależnie od istnienia kontekstu. Odczyt faktury po numerze KSeF (XML, PDF, trasy SDK) używa tokena NIP-u wybranego dla klucza, a o dostępie do faktury decyduje KSeF; klucz klienta pobiera więc także faktury zakupowe, których numer zaczyna się od NIP-u sprzedawcy. Uprawnienia nie omijają ograniczeń licencji multi-NIP.

`/ksef/contexts` i `/ksef/status` pokazują klientowi tylko jego konteksty; status nie zawiera informacji administracyjnych ani licencji. Klucz klienta korzysta z tras SDK wyłącznie z domyślnego zestawu `safe`; pozostałe zwracają **404**, nawet przy `KSEF_SDK_ENDPOINTS=all`. Klucz administracyjny nadal korzysta ze wszystkich tras włączonych przez `KSEF_SDK_ENDPOINTS`.

Dozwolony format to wyłącznie `sha256:` i 64 cyfry szesnastkowe (małe lub wielkie). Skróty są porównywane w stałym czasie. Niepoprawny format blokuje start z komunikatem o `apiKeys`; zmiana list wymaga restartu. Brak `GATEWAY_API_KEY` nadal blokuje wszystkie chronione żądania (**503**), również klucze klientów.

Konteksty mogą dowolnie mieszać tokeny i certyfikaty - patrz [Autoryzacja Certyfikatem](#autoryzacja-certyfikatem-alternatywa-dla-tokenów) powyżej. Każdy kontekst autoryzuje się niezależnie, więc to pokrywa też konfigurację w stylu biura rachunkowego - **jeden certyfikat reprezentujący kilka NIP-ów klientów** (wypisz ten sam `certificatePath`/`certificateContent` pod wieloma kontekstami, po jednym na NIP). Sama usługa jest niezależna od NIP-u co do tego, który certyfikat stoi za którym kontekstem; to, czy dany certyfikat faktycznie może uwierzytelnić się w NIP-ie, do którego formalnie nie należy, zależy od autoryzacji samego KSeF po stronie tego NIP-u (nadanie praw reprezentacji/`ProxyEntity` posiadaczowi certyfikatu) - to prawdziwy krok w portalu KSeF, wykonywany per firma, poza kontrolą usługi, i coś, czego własne narzędzia TEST tego projektu nie sprawdzają (`CertGenerator` zawsze tworzy certyfikat ograniczony do jednego NIP-u, którym się rejestruje).

Zamontuj go w Docker Compose (już skonfigurowane w `docker-compose.yml`):

```yaml
volumes:
  - ./contexts.json:/app/contexts.json:ro
```

Usługa automatycznie wykrywa, którego NIP-u użyć, na podstawie:
1. Nagłówka `X-KSeF-NIP` (jawny)
2. NIP-u sprzedawcy z ciała faktury
3. Kontekstu domyślnego (pierwszy na liście albo ze zmiennej środowiskowej `KSEF_NIP`)

Nagłówek `X-KSeF-NIP` musi zawierać dokładnie jedną wartość: 10 cyfr ASCII, bez spacji (bez sprawdzania sumy kontrolnej). Błędny format, pusta wartość lub wiele wartości oznacza HTTP **400** z `{ "success": false, "error": "..." }`, przed zużyciem limitu żądań. Dla klucza administracyjnego NIP poprawny formatem, ale bez aktywnego kontekstu w `ContextProvider`, oznacza HTTP **404** z błędem `No context configured for NIP ...`; dotyczy to również NIP-u sprzedawcy wybranego z treści faktury. Odrzucone NIP-y nie tworzą stanu uwierzytelniania.

Sprawdź uwierzytelnione konteksty: `GET /ksef/contexts`

> **Uwaga:** Zmienne środowiskowe `KSEF_TOKEN` + `KSEF_NIP` nadal działają w trybie single-NIP. Jeśli obecne są jednocześnie zmienne środowiskowe i `contexts.json`, kontekst ze zmiennych środowiskowych jest dodawany do listy.

### Licencjonowanie Multi-NIP

Jeden NIP jest darmowy, zawsze - żadnej licencji, żadnego limitu czasowego. Prowadzenie **więcej niż jednego NIP-u** (biura rachunkowe, grupy holdingowe, agencje obsługujące kilku klientów) wymaga licencji multi-NIP - jednorazowa opłata, odblokowuje nielimitowane NIP-y na tej instancji na zawsze.

**[👉 Kup licencję multi-NIP](https://sellf.techskills.academy/p/ksef-gateway-multi-nip)**

Ustaw klucz licencji jako `GATEWAY_LICENSE`. Podpis ECDSA jest sprawdzany lokalnie; publiczne klucze JWKS i lista odwołań CRL są pobierane przez HTTPS (limit czasu 10 s na żądanie). Token licencji nigdy nie opuszcza Twojego serwera.

Wszystkie skonfigurowane konteksty pozostają w pamięci. Bieżąca licencja rozstrzyga dostęp przy każdym użyciu: domyślny NIP (lub pierwszy, jeśli nie wybrano domyślnego) jest zawsze dostępny. Po utracie licencji dodatkowe NIP-y zwracają 404 „No context configured…” z informacją o licencji; odzyskanie licencji przywraca je bez restartu. Sprawdź `GET /ksef/status` po `license: {licensed, maxNips, activeNips, email, expiresAt}` (`email` jest tylko dla Twojej własnej informacji - do jakiego zakupu należy ta licencja - nie jest sprawdzane wobec niczego). Brama weryfikuje podpis, nazwę produktu, datę wygaśnięcia i listę unieważnionych - domena zapisana na licencji **nie** jest sprawdzana. Zmiana `GATEWAY_LICENSE` na Renderze wymaga nowego **deployu**: samo zapisanie zmiennej (albo zwykły restart) jej nie wczytuje.

| Sytuacja | Zachowanie |
|---|---|
| `GATEWAY_LICENSE` nieustawiony | Darmowy tier - tylko pierwszy skonfigurowany NIP |
| Ważna licencja | Nielimitowane NIP-y |
| Licencja wygasła/unieważniona/źle sformowana | Powrót do darmowego tieru (1 NIP) - nigdy nie crashuje usługi |
| Serwer licencji Sellf chwilowo nieosiągalny | JWKS: używa kluczy z RAM do 7 dni od pobrania; bez użytecznego cache przechodzi do darmowego tieru. CRL: używa cache do 7 dni; bez niego awaria nie odwołuje ważnej licencji (fail-open). |

Licencja jest odświeżana co 6 godzin (gdy nie da się pobrać kluczy JWKS: co minutę, aż do skutku): odwołanie lub wygaśnięcie ogranicza dostęp po najbliższym odświeżeniu (opóźnienie do 6 h przy dostępnej CRL). Cache JWKS/CRL istnieje wyłącznie w RAM i nie przetrwa restartu; start bez dostępnego JWKS oznacza darmowy tier do udanego odświeżenia. Świeży cache ma TTL 5 minut. Zmiany poziomu są logowane jako `Multi-NIP license state changed: free -> licensed` lub `licensed -> free`.

Zaawansowana konfiguracja: `GATEWAY_LICENSE_JWKS_URL` i `GATEWAY_LICENSE_REVOCATION_URL` nie są obsługiwane. Adresy HTTPS Sellf są stałe; testy wstrzykują klientów HTTP bez sieci. Własny JWKS oznaczałby własny korzeń zaufania i możliwość podpisania własnej licencji.

---

## Architektura

```
docker compose up
       |
  ksef-api:8080            ksef-pdf:3000
  (ASP.NET 11)              (Node.js + tsx)
       |                        |
  CIRFMF C# SDK           CIRFMF ksef-pdf-generator
  (NuGet, GitHub Pkgs)     (submoduł git)
       |
  API KSeF (MF)
  TEST / DEMO / PROD
```

Dwa kontenery, bez bazy danych, bez Redis. Stan autoryzacji w pamięci (restart = ponowna autoryzacja w sekundy).

### Kluczowe Komponenty

| Komponent | Rola |
|-----------|------|
| **SdkReflector** | Odkrywa interfejsy SDK przez refleksję .NET przy starcie |
| **EndpointMapper** | Rejestruje każdą metodę jako `POST /ksef/{grupa}/{metoda}` |
| **TokenPool** | Usługa w tle: autoryzacja KSeF per-NIP (token albo certyfikat/XAdES) + auto-odświeżanie |
| **WorkflowEndpoints** | Wysokopoziomowe: `/ksef/send`, `/ksef/send/json`, `/ksef/invoice/{nr}/pdf` |
| **InvoiceDownloadEndpoints** | Wysokopoziomowe: `/ksef/invoices/received`, `/ksef/invoices/received/new`, `/ksef/invoices/issued` |
| **EndpointErrorHandling** | Współdzielony `Guard()` - pozwala błędom limitu żądań/wyłącznika obwodu/API KSeF wypłynąć jako poprawne 429/503/502 (z `Retry-After`) zamiast płaskiego 500 |
| **Usługa PDF** | XML do PDF przez bibliotekę CIRFMF + generowanie kodu QR |
| **JSON-do-XML** | `js2xml()` - konwersja JSON/XML odzwierciedlający XML |

### Zasady Projektowe
- **Cienki wrapper** - zero logiki biznesowej, tłumaczenie HTTP-na-SDK
- **Auto-adaptacyjny** - refleksja odkrywa endpointy przypiętej wersji SDK; zmiany wymagają świadomej aktualizacji zależności
- **Przejrzysta kryptografia** - wywołujący wysyłają plaintext, usługa szyfruje
- **JSON odzwierciedlający XML** - odzwierciedla XML 1:1, brak kodu mapującego
- **Odporny** - błędy autoryzacji nie crashują, ponawiają automatycznie

---

## Stack Technologiczny

| Technologia | Rola |
|------------|------|
| [ASP.NET 11 Minimal API](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis) | Warstwa HTTP usługi |
| [CIRFMF KSeF.Client](https://github.com/CIRFMF/ksef-client-csharp) | Oficjalne SDK KSeF (Ministerstwo Finansów) |
| [CIRFMF ksef-pdf-generator](https://github.com/CIRFMF/ksef-pdf-generator) | Oficjalne generowanie PDF z XML FA(3) |
| [xml-js](https://www.npmjs.com/package/xml-js) | Dwukierunkowa konwersja JSON/XML |
| [pdfmake](http://pdfmake.org/) | Renderowanie PDF z natywnym wsparciem QR |
| [Scalar](https://scalar.com/) | UI dokumentacji API |
| [Docker Compose](https://docs.docker.com/compose/) | Orkiestracja |

---

## Wdrożenie w Chmurze

### Render (jednym kliknięciem)

[![Deploy to Render](https://render.com/images/deploy-to-render-button.svg)](https://render.com/deploy?repo=https://github.com/jurczykpawel/ksef-gateway)

Kliknij przycisk, ustaw `GATEWAY_API_KEY`, `KSEF_TOKEN` i `KSEF_NIP`, gotowe. Obie usługi (API + PDF) wdrażają się automatycznie z `render.yaml`, a `PDF_SERVICE_SECRET` powstaje sam i trafia do obu. Wolisz certyfikat? Zostaw `KSEF_TOKEN` puste, wgraj cert/klucz jako [Secret Files](https://render.com/docs/configure-environment-variables) w dashboardzie i ustaw `KSEF_CERT_PATH`/`KSEF_KEY_PATH` na `/etc/secrets/<nazwapliku>` zamiast tego.

**Produkcja na Render (zalecane): wdróż podpisany obraz zamiast budować.** Utwórz każdą usługę z [istniejącego obrazu](https://render.com/docs/deploying-an-image) (`ghcr.io/jurczykpawel/ksef-gateway-api` i `-pdf`, publiczne, `linux/amd64`) przypiętego do digestu wydania, który zweryfikowałeś przez `cosign verify` (zob. [Weryfikacja obrazów](#weryfikacja-obrazów) niżej). Na Renderze działa dokładnie ten artefakt, który przeszedł CI i smoke test opublikowanego obrazu, a nowe wydanie wchodzi na produkcję dopiero po zmianie digestu (jednoklikowy wariant z gita wdraża się przy każdym pushu do śledzonej gałęzi). W obu wariantach ustaw `healthCheckPath` na `/health`.

**Multi-NIP z kilkoma certyfikatami na Render:** Secret Files nie są ograniczone do jednej pary - wgraj tyle plików cert/klucz, ile masz firm (np. `firma-a.crt`/`firma-a.key`, `firma-b.crt`/`firma-b.key`, ...), *plus* sam `contexts.json` jako kolejny Secret File, gdzie `certificatePath`/`privateKeyPath` każdego wpisu wskazuje na odpowiedni `/etc/secrets/<nazwapliku>`. Potem ustaw `KSEF_CONTEXTS_FILE=/etc/secrets/contexts.json` (zmienna środowiskowa) zamiast `KSEF_TOKEN`/`KSEF_CERT_PATH`. Wymaga [licencji multi-NIP](#licencjonowanie-multi-nip) dla więcej niż jednego NIP-u.

### Mikrus / dowolny VPS (jedną komendą)

Najtańsza droga do własnej instancji. Jedno polecenie na świeżym serwerze stawia całą bramę (API + PDF), samo generuje klucz `GATEWAY_API_KEY` i sekret usługi PDF, pobiera gotowe obrazy i podnosi stack:

```bash
curl -fsSL https://stackpilot.techskills.academy/ksef-gateway | bash
```

Albo z własnego komputera, od razu z domeną i certyfikatem SSL (Cloudflare, w pełni automatycznie):

```bash
git clone https://github.com/jurczykpawel/stackpilot && cd stackpilot
./local/deploy.sh ksef-gateway --ssh=TWÓJ_VPS --domain-type=cloudflare --domain=ksef.twojafirma.pl
```

Brama wstaje od razu; KSeF podłączasz dopisując `KSEF_TOKEN` + `KSEF_NIP` do `/opt/stacks/ksef-gateway/.env` i robiąc `docker compose up -d`. Zero baz danych, zero konfiguracji — reszta sekretów robi się sama.

> **Nie masz jeszcze VPS-a?** [Mikrus](https://mikr.us/?r=pavvel) to polski VPS od ~5 zł/mies., idealny pod tę bramę (amd64, Docker, ~1 GB RAM w zupełności wystarcza). Postawisz KSeF Gateway w kilka minut, taniej niż jakikolwiek abonament za e-fakturowanie.

### AWS Lambda

Wdróż jako funkcję serverless Lambda z Function URL (bez API Gateway - unika timeoutu 29s).

```bash
cd deploy/aws
sam build
sam deploy --guided
```

Szczegóły w [`deploy/aws/README.md`](deploy/aws/README.md).

### Azure Container Apps

Szablon Azure domyślnie wybiera wydanie `v0.7.1`; parametry `apiImage` i `pdfImage` pozwalają wskazać nowsze wydanie lub zweryfikowane digesty.

Wdróż jako zarządzane kontenery - odzwierciedla Docker Compose, zero zmian kodu.

```bash
az deployment group create \
  --resource-group ksef-gateway \
  --template-file deploy/azure/main.bicep \
  --parameters gatewayApiKey="$GATEWAY_API_KEY" ksefToken="$KSEF_TOKEN" ksefNip="$KSEF_NIP"
```

Szczegóły w [`deploy/azure/README.md`](deploy/azure/README.md).

| | Docker Compose | Render | AWS Lambda | Azure Container Apps |
|---|---|---|---|---|
| Konfiguracja | `docker compose up` | Przycisk jednym kliknięciem | SAM CLI | Azure CLI + Bicep |
| Cold start | Brak | ~30s (darmowy tier) | ~3-5s | ~5-10s (albo 0 z minReplicas=1) |
| Koszt (mały ruch) | Koszt serwera | Dostępny darmowy tier | Prawie zero | ~40-60 zł/miesiąc |
| Usługa PDF | Wliczona | Wliczona | Osobne wdrożenie | Wliczona (kontener wewnętrzny) |
| Multi-NIP | Montowanie `contexts.json` | Zmienne środowiskowe | Zmienne środowiskowe (single-NIP) | Zmienne środowiskowe albo Azure Files |
| Autoryzacja certyfikatem | Montowanie pliku (`certificatePath`) | Secret Files (`certificatePath`) | Treść (`certificateContent`, bez montowania plików) | Treść (`certificateContent`, bez montowania plików) |

---

## Weryfikacja obrazów

Obrazy zbudowane przez nowy proces publikacji przechodzą CI dla tego samego commita,
mają atestacje SPDX SBOM i provenance `mode=min`, a ich digesty podpisuje keyless cosign.
Starsze obrazy mogą nie mieć podpisu. Zainstaluj [cosign](https://docs.sigstore.dev/cosign/system_config/installation/).
Dla wybranego wydania ustaw `TAG` i digest API (`DIGEST`) z załącznika
`image-digests.txt`, a następnie zweryfikuj podpis przed wdrożeniem:

```bash
# TAG=vX.Y.Z
# DIGEST=sha256:... (image-digests.txt)
cosign verify "ghcr.io/jurczykpawel/ksef-gateway-api@${DIGEST}" \
  --certificate-identity "https://github.com/jurczykpawel/ksef-gateway/.github/workflows/docker-publish.yml@refs/tags/${TAG}" \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
```

Dla PDF użyj `ksef-gateway-pdf` i jego digestu. Przy obrazach gałęzi zmień końcówkę
tożsamości na `@refs/heads/main` lub `@refs/heads/dev`. Wdrażaj zweryfikowany digest,
ponieważ tag może wskazać później inny obraz. Nie wyłączaj sprawdzania tożsamości,
issuera ani logu transparentności.

Wydania zawierają `api.spdx.json`, `pdf.spdx.json` i `image-digests.txt` (jeżeli wydanie
jeszcze nie istnieje, workflow przygotowuje draft z załącznikami). Każdy przebieg
publikacji zachowuje je też jako artefakt `image-sboms`. SBOM jest ponadto dołączony
do indeksu OCI podpisanego obrazu — można go odczytać po zweryfikowanym digescie:

```bash
docker buildx imagetools inspect "ghcr.io/jurczykpawel/ksef-gateway-api@${DIGEST}" \
  --format '{{ json .SBOM.SPDX }}' > api.spdx.json
```

Licencje i notices znajdują się w obrazach w `/app/licenses/`.
Zasady zgłaszania podatności: [SECURITY.md](SECURITY.md).

## Plan Rozwoju

- [x] Automatyczne odkrywanie 60+ endpointów SDK przez refleksję
- [x] Autoryzacja tokenem z odświeżaniem w tle
- [x] `POST /ksef/send` - wysyłanie faktury jednym wywołaniem (XML)
- [x] `POST /ksef/send/json` - wysyłanie faktury w JSON (format odzwierciedlający XML)
- [x] `GET /ksef/invoice/{nr}/pdf` - PDF ze zweryfikowanym kodem QR
- [x] Generowanie PDF oficjalną biblioteką CIRFMF
- [x] Generator tokenów dla środowiska TEST
- [x] Dokumentacja API Scalar
- [x] Konfiguracja jedną komendą Docker
- [x] Limitowanie żądań po stronie klienta (proaktywne, zgodnie z oficjalnymi limitami MF)
- [x] `POST /ksef/invoice` - przyjazny JSON z automatycznym liczeniem VAT
- [x] Testy jednostkowe/integracyjne — aktualne wyniki w badge CI powyżej (SdkReflector, RateLimiter, InvoiceXmlBuilder, walidacja XSD, KSeF E2E)
- [x] GitHub Actions CI + skanowanie sekretów TruffleHog
- [x] Tryb multi-NIP / multi-tenant
- [x] Kolekcja Bruno do testowania ręcznego i automatycznego
- [x] Wsparcie wdrożenia na AWS Lambda
- [x] Wsparcie wdrożenia na Azure Container Apps

---

## Współpraca

Wkład mile widziany! Zobacz [CONTRIBUTING.md](CONTRIBUTING.md) po szczegóły.

---

## Wsparcie

KSeF Gateway jest darmowy i open source. Jeśli zaoszczędził Ci setki godzin czytania
dokumentacji Ministerstwa — możesz postawić mi kawę:

[![☕ Postaw mi kawę](https://img.shields.io/badge/☕_Postaw_mi_kawę-FFDD00)](https://sellf.techskills.academy/checkout/tip-ksef-gateway?utm_source=github&utm_medium=readme&utm_campaign=tip-jar)

## Licencja

AGPL-3.0 - zobacz [LICENSE](LICENSE)

Jeśli modyfikujesz KSeF Gateway i oferujesz go jako usługę, AGPL-3.0 wymaga, żebyś udostępnił zmodyfikowany kod źródłowy swoim użytkownikom.

---

## Podziękowania

- **[CIRFMF](https://github.com/CIRFMF)** (Centrum Informatyki Resortu Finansów) - oficjalne SDK KSeF, generator PDF i dokumentacja
- **[Dokumentacja KSeF](https://github.com/CIRFMF/ksef-docs)** - przewodnik integracji z KSeF 2.0
- **[Scalar](https://scalar.com/)** - UI dokumentacji API

### Błędy i granice żądań

Gdy KSeF odrzuci token dostępu (401), brama go usuwa. Odczyt faktury i listy faktur loguje się od nowa i jest powtarzany raz; wysyłka i trasy SDK nie są powtarzane, a następne żądanie loguje się samo.

Błędy API mają kopertę `{"success":false,"data":null,"error":"…","correlationId":"…"}`. Identyfikator jest taki sam jak nagłówek odpowiedzi `X-Correlation-Id` i identyfikator w logu. Gateway nadaje go dla każdego żądania; błędy 500 zwracają wyłącznie `Internal server error`, a pełny wyjątek trafia do logu. Kody KSeF oraz `Retry-After` pozostają zachowane. Niepoprawny JSON zwraca 400.

`POST /ksef/invoice` waliduje dane przed uwierzytelnieniem w KSeF i wywołaniem SDK: wymagane strony, adresy, pozycje, numer, daty `YYYY-MM-DD`, NIP sprzedawcy (10 cyfr ASCII), dokładnie jeden identyfikator nabywcy, ilość > 0 i cena >= 0 (z wyjątkami dla KOR) oraz obsługiwane stawki VAT z tabeli powyżej. Odpowiedź 400 zawiera `error: "Validation failed"` i `errors: [{"field":"items.0.quantity","message":"Must be greater than zero"}]`. Brakujące pola tekstowe i obiekty wskazują konkretne pole. Błędy składni JSON, typów lub brak wymaganych pól liczbowych podczas deserializacji wskazują pole `body`.

`PDF_SERVICE_TIMEOUT_SECONDS` ogranicza wysłanie i odczyt odpowiedzi PDF (domyślnie 60 s, timeout → 504). Rozłączenie klienta anuluje pobieranie faktury z KSeF i żądanie PDF. Serwis PDF dopuszcza `PDF_MAX_CONCURRENT_RENDERS` równoczesnych renderów (domyślnie 2); nadmiar zwraca 503 z `Retry-After: 1`. Slot zwalnia się po zakończeniu renderowania, również po błędzie; rozłączenie nie przerywa synchronicznej pracy generatora.

## Troubleshooting i utrzymanie

| Objaw | Co sprawdzić |
|---|---|
| `400` przy fakturze | Odczytaj błędy pól; użyj pełnego DTO z `examples/invoice-simple.json`. |
| `401` | Wyślij `X-Api-Key` identyczny z `GATEWAY_API_KEY` serwera; token KSeF nie zastępuje klucza bramki. |
| `403` | Sprawdź allowlistę i nadpisywanie nagłówka `TRUSTED_PROXY_HEADER` w proxy; origin wymaga poprawnego sekretu. |
| `429` | Poczekaj co najmniej `Retry-After`, dodaj backoff i jitter. Limiter działa w pamięci jednej instancji; repliki nie współdzielą budżetu. |
| `503` | Brak `GATEWAY_API_KEY`, nieudane uwierzytelnienie KSeF lub otwarty circuit breaker: sprawdź logi, `/ksef/status` i `Retry-After`, jeśli obecny. `/health` nie dowodzi gotowości KSeF/PDF. |
| PDF/Render: timeout lub `502` | Usługa PDF może się budzić niezależnie od API. Sprawdź jej `/health`, `PDF_SERVICE_URL`, zgodność `PDF_SERVICE_SECRET` po obu stronach i `PDF_SERVICE_TIMEOUT_SECONDS` (domyślnie 60 s). Na Render free użyj publicznego HTTPS PDF; wewnętrzna sieć nie obsłuży tej usługi. |
| Multi-NIP wrócił do 1 NIP | Sprawdź licencję i dostęp HTTPS do Sellf JWKS/CRL. Cache jest w RAM, restart go usuwa; bez JWKS start działa jako free. Awaria CRL sama nie odwołuje poprawnej licencji. |
| Złe środowisko lub brak trasy SDK | Ustaw `KSEF_ENV` zgodny z poświadczeniami: `TEST`, `DEMO`, `PRODUCTION`. Skonfiguruj go także w PDF (QR); opcjonalny `KSEF_QR_URL` nadpisuje bazę QR. `KSEF_SDK_ENDPOINTS=safe` ukrywa administrację; wybierz jawną listę niezbędnych metod. Błędna konfiguracja zatrzymuje start. |

`PdfServiceUrl` w AWS mapuje się na `PDF_SERVICE_URL`: podaj osiągalny adres HTTP(S) serwisu PDF. Pusta wartość **nie wyłącza tras** — wywołania konwersji/PDF kończą się błędem. W Azure szablon ustawia adres wewnętrznego serwisu PDF. Przy publicznym serwisie ustaw ten sam `PDF_SERVICE_SECRET` w API i PDF (AWS: parametr `PdfServiceSecret` dla API; Azure: `pdfServiceSecret` dla obu).

### Upgrade i rollback

Przed zmianą zapisz używane digesty **obu** obrazów oraz kopię konfiguracji. W pliku Compose override ustaw `image: ghcr.io/jurczykpawel/ksef-gateway-api@sha256:…` i odpowiedni `ksef-gateway-pdf@sha256:…`, używając pełnych, rzeczywistych digestów sprawdzonego wydania. Wdróż `docker compose pull ksef-api ksef-pdf` i `docker compose up -d --no-build ksef-api ksef-pdf`; sprawdź `/health`, autoryzowany `/ksef/status` i kontrolny PDF. W Azure przekaż te same przypięte referencje przez `apiImage`/`pdfImage`; w Lambda przypnij wdrażany obraz w ECR. Rollback: przywróć poprzednie digesty i zgodną konfigurację, ponownie wdróż i sprawdź gotowość. Nie ponawiaj automatycznie wysyłki faktury po timeout — najpierw ustal, czy KSeF ją przyjął.

### Rotacja i backup

Bramka przyjmuje jedną wartość każdego sekretu. Zaplanuj krótkie okno, wstrzymaj automatyzacje i wygeneruj nowe wartości poza logami. Zmień `GATEWAY_API_KEY` w usłudze i credentials klientów; `PDF_SERVICE_SECRET` jednocześnie w API i PDF; `TRUSTED_PROXY_SECRET` w origin i regule nadpisującej nagłówek proxy. Odtwórz kontenery lub wykonaj nowy deploy, aby wczytać środowisko. Sprawdź poprawny klucz (200 na `/ksef/status`), odrzucenie starego (401), ochronę origin (403) i PDF, potem wznów klientów. Zmiana certyfikatu: najpierw uzyskaj nowy certyfikat dla właściwego środowiska i uprawnień, podmień certyfikat/klucz/hasło jako komplet, zrestartuj usługę i potwierdź uwierzytelnienie w `/ksef/status`; następnie jawnie unieważnij stary certyfikat w KSeF. Samo wygenerowanie nowego nie unieważnia starego.

Przechowuj szyfrowany backup `.env`/sekretów wdrożenia, `contexts.json`, konfiguracji proxy, digestów obrazów oraz certyfikatów i kluczy (z hasłami przechowywanymi bezpiecznie). Gateway nie ma bazy do backupu. W n8n eksportuj workflow i wykonuj backup jego danych trwałych/credentials wraz z kluczem szyfrowania; sam eksport JSON nie zachowuje checkpointu pollingu w static data. Przy odtworzeniu potwierdź checkpoint i deduplikację przed włączeniem harmonogramu. Okresowo sprawdzaj odtworzenie na TEST.

## Development

Pełna regresja: `./scripts/test-full.sh --all` (jednostkowe i integracyjne KSeF TEST, PDF, n8n, build landing). Domyślne `./scripts/test-full.sh` w hooku pre-push pozostaje bez zmian. Wymagane: Docker, Node 22.23.4+ i dane TEST w `.env`. Macierz pokrycia, jawne luki, limity KSeF oraz warstwy CI: [CONTRIBUTING.md — Testy i regresja](CONTRIBUTING.md#testy-i-regresja). Workflow nocny uruchamia regresję raz dziennie; publikowane obrazy przechodzą test dymny przed promocją tagów wydania.
