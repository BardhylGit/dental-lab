# DentalLab — MVP Development Backlog

Versioni 1.4 \| GitHub Issues / Claude Code \| Zhvillim nga zero

> Vendimet përfundimtare të T01 ndodhen në `docs/decisions/T01-business-rules.md` (D001–D032) dhe në ADR-të `docs/adr/0001`–`0005`. Në rast mospërputhjeje, vendimi i dokumentuar në decision log ka përparësi derisa backlog-u të korrigjohet. Ndryshimet e v1.1–v1.4 janë në §8.

## 1. Scope dhe vendimet

**Të konfirmuara:** një laborator, disa punonjës, server lokal, funksionim pa internet në LAN, një rol për user me permissions të konfigurueshme, ALL/EUR, produkte, materiale, porosi, preventiv dhe faturim PDF individual ose i përmbledhur, editim çmimi në preventiv, pa fiskalizim në MVP, workflow minimalist. Prodhimi: **Windows + IIS**.

**Vendimet e miratuara në T01:**

- **Stack:** .NET 9 (`net9.0`, STS), ASP.NET Core 9 Web API, EF Core 9, PostgreSQL me Npgsql EF Core provider 9.x, EF Core tools 9.x, ASP.NET Core Identity, Serilog; React/TypeScript/Vite, Ant Design, TanStack Query, React Hook Form/Zod, react-i18next. Një repository me dy aplikacione të pavarura: `backend/` (modular monolith me katër projekte `DentalLab.Domain/Application/Infrastructure/Api` në `backend/DentalLab.sln`, me një DbContext, vetëm REST API) dhe `frontend/` (React SPA me `package.json`, dev server dhe build të vetin; Node.js vetëm për zhvillim/build). Ambienti i zhvillimit: Visual Studio 2022 17.14 ose më i ri (linja VS 2022) me .NET 9 SDK; i verifikuar me VS 17.14.45 dhe SDK 9.0.321. Libraria PDF vendoset në T19 (QuestPDF nëse licenca lejon, përndryshe PDFsharp/MigraDoc).
- **Prodhimi:**
  - Windows me dy site IIS të pavarura në të njëjtin server:
    - frontend si static files me SPA fallback përmes IIS URL Rewrite (p.sh. `https://dentallab.lan`);
    - backend ASP.NET Core me .NET 9 Hosting Bundle, in-process (p.sh. `https://api.dentallab.lan`, endpoint-et nën `/api`).
  - App pools të veçanta, deployment dhe rollback manual të pavarur.
  - Hostname-t janë të konfigurueshme por duhet të jenë subdomain-e të një domain-i privat (same-site).
  - Autentikim me cookie të ASP.NET Core Identity dhe CORS me origjina eksplicite.
  - PostgreSQL si Windows Service vetëm në localhost, HTTPS me CA private në LAN për të dy site-t.
  - Pa reverse proxy, API gateway ose BFF. Pa Docker, Docker Compose, Linux ose Nginx në prodhim; Docker përdoret vetëm për integration tests (Testcontainers).
  - PostgreSQL 17 native me një përdorues aplikacioni `dentallab` (jo superuser), pronar i databazës.
- **Biznesi:**
  - **Klientët dhe pacientët:** klienti i vetëm i faturimit (klinikë ose dentist i pavarur) me dentistë opsionalë; `PatientReference` opsional pa regjistër pacientësh.
  - **Porositë:** FDI dhëmbë të përhershëm + nofull opsionale (informative); pesë statuse porosie me rikthim Ready → InProgress dhe rihapje e audituar Delivered → Ready; sasi produkti integer, sasi materiali deri 3 shifra.
  - **Çmimet dhe monedha:** ALL me 0 shifra dhe EUR me 2 shifra, `MidpointRounding.AwayFromZero`; pa TVSH, pa zbritje.
  - **Preventivët:** direkt ose nga porosi.
  - **Faturimi:** individual, i përmbledhur dhe direkt i porosive Ready/Delivered të plota.
  - **Pagesat:** në monedhën e faturës, pa parapagime/mbipagesa/kredi.
  - **Inventari dhe bashkëngjitjet:** inventar manual; bashkëngjitje foto/PDF/skanime dentare.
- **Libraria PDF (D020, vendosur në T19 më 2026-12-14):** PDFsharp + MigraDoc 6.2.4 (MIT); jo QuestPDF.
- **Të shtyra (nuk bllokojnë T02):** edicioni i Windows dhe hardware (T33), destinacioni fizik i backup dhe kopja off-site (T34), verifikimi i licencës Docker Desktop (para përdorimit; Docker kërkohet për integration tests me PostgreSQL), konformiteti kontabël i dokumenteve jofiskale (para prodhimit).
- **Rrezik i pranuar i ciklit të jetës:**
  - .NET 9 nuk është LTS; mbështetja e Microsoft përfundoi më 2026-11-10, ndaj nuk merr më përditësime sigurie.
  - Përdoret patch-i i fundit 9.0.x.
  - Rekomandohet përmirësim në një version LTS të mbështetur (aktualisht .NET 10) sa më shpejt që të jetë praktike, mundësisht para prodhimit, si ndryshim i veçantë i miratuar; nuk bllokon task-et.

Përqindja e rritjes/uljes së çmimit sipas klientit shtyhet në fazën 2.

PDF-të e faturimit janë dokumente jofiskale, jo zëvendësim për faturën fiskale të kërkuar ligjërisht. Detyrimet tatimore dhe fiskale verifikohen me kontabilistin e laboratorit para përdorimit në prodhim. Funksionimi pa internet nuk nënkupton funksionim kur serveri ose LAN është jashtë shërbimit.

``` mermaid
flowchart LR
  A[Browser në LAN] -->|HTTPS| W["IIS site frontend: React SPA static files"]
  A -->|"HTTPS + cookie + CORS"| C["IIS site backend: ASP.NET Core REST API /api"]
  C --> E[(PostgreSQL Windows Service)]
  C --> F[PDF dhe skedarë lokalë]
  E --> G[Backup i enkriptuar]
  F --> G
```

## 2. Udhëzime të përbashkëta për Claude Code

- **Para çdo tasku:**
  - Lexo këtë backlog, CLAUDE.md, decision log-un e T01, ADR-të dhe kodin ekzistues.
  - Implemento vetëm scope-in e issue-s; mos implemento task-e të ardhshme paraprakisht.
- **Plani dhe vendimet:** në fillim jep plan të shkurtër, identifiko skedarët dhe paqartësitë. Nëse një vendim ndryshon kontratat ose rregullat financiare, kërko konfirmim. Mos ndrysho vendime të miratuara në heshtje.
- **Arkitektura:**
  - Modular monolith me katër projekte dhe module si folder/namespace, një DbContext i përbashkët, application services dhe mapping eksplicit.
  - Pa MediatR, AutoMapper, generic repository, microservices, broker, event bus ose abstraksione të panevojshme.
  - Domain nuk varet nga EF ose HTTP.
- **API:** REST, OpenAPI, ProblemDetails me kode të qëndrueshme; validim server-side, pagination/filtering server-side, cancellation tokens, UTC për timestamps dhe Europe/Tirane për datat e biznesit.
- **Paratë:**
  - Përdor decimal/numeric(18,2) për para; currency ISO ALL (0 shifra) dhe EUR (2 shifra).
  - Rounding `AwayFromZero` për çdo rresht para shumës, i njëjtë në backend/PDF/UI.
  - Backend është autoriteti për totalet. Mos përdor float/double për para; mos mblidh kurrë ALL me EUR.
- **Autorizimi dhe të dhënat sensitive:**
  - Autorizim në API për çdo operacion, default deny. Permissions lexohen nga DB në çdo kërkesë, pa cache. UI vetëm pasqyron permissions.
  - Mos ekspozo çmime, kosto ose të dhëna pacienti pa autorizim. Mos log-o sekrete apo të dhëna sensitive.
- **Integriteti i të dhënave:**
  - Çdo ndryshim financiar kritik në transaksion; constraints në DB, optimistic concurrency dhe locking vetëm aty ku duhet.
  - Idempotency e synuar vetëm për: krijim porosie, lëshim preventivi, konvertim preventiv → porosi, lëshim fature, regjistrim pagese, lëvizje inventari.
  - Mos fshi dokumente të finalizuara; mos ndrysho historikun kur ndryshon katalogu.
- **Konfigurimi dhe migrimet:**
  - Pa path-e të koduara; çdo path persistent është i konfigurueshëm.
  - Migrimet ekzekutohen vetëm në hapin eksplicit të deployment-it, kurrë në startup. Pa rollback automatik.
- **Testet:** unit, integration me PostgreSQL real të izoluar, UI sipas rastit. Mos përdor EF InMemory për të provuar constraints/transaksione. Mos ekzekuto migrime destruktive në DB reale.
- **Mbyllja e taskut:**
  - Në fund të çdo tasku jep: përmbledhje, skedarët, migrimet, komandat dhe rezultatet reale të testeve, kufizimet, checklist e acceptance criteria.
  - Mos deklaro teste të kaluara pa i ekzekutuar.
  - Një PR për task, pa refactoring jashtë scope-it.

## 3. Rrjedha e biznesit

``` mermaid
flowchart LR
  Q[Preventiv direkt] -->|konvertim një herë| O[Porosi]
  O -->|preventiv nga porosia, pa konvertim| Q2[Preventiv nga porosi]
  O --> R[Ready ose Delivered]
  R --> I[Faturë individuale ose e përmbledhur]
  X[Faturim direkt] --> I
  I --> P[Pagesë]
  Q --> PDF[PDF lokal jofiskal]
  Q2 --> PDF
  I --> PDF
```

## 4. Backlog

Varësitë tregojnë task-et që duhet të përfundojnë më parë. UI dhe backend ndahen aty ku ka kuptim; testet janë pjesë e çdo tasku, jo vetëm e fazës finale.

------------------------------------------------------------------------

### Indeksi i issue-ve

| ID  | Titulli                                            | Varësitë                |
|-----|----------------------------------------------------|-------------------------|
| T01 | Finalizo scope, ADR dhe rregullat e biznesit       | —                       |
| T02 | Inicializo repository dhe solution backend         | T01                     |
| T03 | PostgreSQL, EF Core dhe infrastruktura lokale dev  | T02                     |
| T04 | REST API conventions dhe error handling            | T02,T03                 |
| T05 | Inicializo React frontend dhe design system        | T02,T04                 |
| T06 | Identity dhe autentikimi lokal                     | T03,T04                 |
| T07 | Role dhe permissions në backend                    | T06                     |
| T08 | UI login, punonjës dhe role                        | T05,T07                 |
| T09 | Konfigurimet e laboratorit dhe audit log           | T07                     |
| T10 | Klientët dhe dentistët API                         | T07,T09                 |
| T11 | UI klientët                                        | T08,T10                 |
| T12 | Katalogu i produkteve dhe çmimet standarde API     | T07,T09                 |
| T13 | Çmime individuale dhe resolver                     | T10,T12                 |
| T14 | UI katalogu dhe çmimet individuale                 | T11,T12,T13             |
| T15 | Domain i porosive, numerimi dhe API bazë           | T10,T13                 |
| T16 | Statuset dhe rregullat e porosive                  | T15                     |
| T17 | UI porositë dhe përzgjedhja FDI                    | T08,T14,T15,T16         |
| T18 | Bashkëngjitjet e porosive                          | T15,T17                 |
| T19 | Infrastrukturë dokumentesh dhe PDF                 | T03,T09,T15             |
| T20 | Preventivët API dhe domain                         | T13,T15,T19             |
| T21 | Preventiv PDF dhe konvertim në porosi              | T20,T16                 |
| T22 | UI preventivët                                     | T17,T20,T21             |
| T23 | Faturimi API: individual, i përmbledhur dhe direkt | T16,T19                 |
| T24 | Fatura PDF dhe anulimet                            | T23,T19                 |
| T25 | UI faturimi                                        | T22,T23,T24             |
| T26 | Pagesat dhe detyrimet API                          | T24                     |
| T27 | UI pagesat dhe kartela financiare                  | T25,T26,T11             |
| T28 | Materialet dhe furnitorët API                      | T07,T09                 |
| T29 | Inventari dhe lëvizjet API                         | T28,T15                 |
| T30 | UI materialet dhe inventari                        | T28,T29,T08             |
| T31 | Dashboard dhe raporte bazë                         | T17,T27,T30             |
| T32 | Hardening i sigurisë dhe auditimit                 | T18,T22,T25,T27,T30,T31 |
| T33 | Deployment lokal në Windows/IIS dhe HTTPS          | T32                     |
| T34 | Backup, restore dhe operim                         | T33                     |
| T35 | Testim end-to-end dhe release MVP                  | T34                     |

------------------------------------------------------------------------

## T01 — Finalizo scope, ADR dhe rregullat e biznesit

**Varësitë:** —

### Objektivi dhe implementimi

- Dokumento vendimet e konfirmuara dhe të miratuara (D001–D032) në `docs/decisions/T01-business-rules.md`.
- Konfirmo klientët, FDI, statuset, faturimin direkt, pagesat, inventarin, monedhat; shëno libraria PDF si vendim të shtyrë në T19.
- Përcakto rounding (ALL 0 shifra, EUR 2 shifra, midpoint away from zero), numërimin dhe anulimet.
- Krijo CLAUDE.md dhe ADR për LAN/Windows/IIS, stack, siguri, para/numerim/dokumente, deployment/backup.

### Acceptance criteria dhe testet

- [x] Vendimet e hapura kanë përgjigje ose shënohen si të shtyra/blocker për task-un përkatës.

- [x] Asnjë funksionalitet i fazës 2 nuk hyn në MVP.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (N/A: T01 nuk ka kod).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T02 — Inicializo repository dhe solution backend

**Varësitë:** T01

**Statusi:** Përfunduar (2026-11-30).

### Objektivi dhe implementimi

- Krijo `backend/DentalLab.sln` (format tradicional, i përputhshëm me Visual Studio 2022 17.14+ dhe `dotnet` CLI), projektet `backend/src/` Domain/Application/Infrastructure/Api me target `net9.0` me folder-a modulesh, dhe projektet e testeve në `backend/tests/` (Domain, Application, Integration, Architecture).
- Backend-i është vetëm REST API: pa static files të frontend-it në `wwwroot`, pa SPA fallback; build/test/publish pa Node.js dhe pa frontend.
- Konfigurim nullable, analyzers, central package management, .gitignore, editorconfig, README.
- Health endpoint pa të dhëna sensitive.
- **Konfigurimi:**
  - Standard ASP.NET Core: `appsettings.json` dhe `appsettings.Production.json` pa sekrete.
  - `dotnet user-secrets` në zhvillim.
  - Skedar i jashtëm sekretesh në prodhim nën data root të konfigurueshëm, jashtë Git dhe webroot.
  - Çdo path persistent i konfigurueshëm; mos supozo asnjë shkronjë disku.
- Publish profile framework-dependent `win-x64` me `web.config` in-process.

### Acceptance criteria dhe testet

- [x] Build dhe test nga clone i pastër me .NET 9 SDK përmes `dotnet` CLI (SDK 9.0.321: 0 warnings, 0 errors; 22 teste kaluan).

- [x] Build dhe test në Visual Studio 2022 17.14.45: build i suksesshëm dhe 22 teste kaluan (verifikuar manualisht nga product owner-i më 2026-11-30).

- [x] Dependency direction verifikohet me architecture tests (13 teste; kontroll negativ: referenca e ndaluar në Domain dështon testin).

- [x] Health endpoint përgjigjet (`GET /health` → 200 `Healthy`, në test dhe me `dotnet run`).

- [x] Asnjë secret në repo; publish prodhon output me `web.config` in-process, pa skedarë frontend-i (publish u ekzekutua pa Node.js në PATH).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T03 — PostgreSQL, EF Core dhe infrastruktura lokale dev

**Varësitë:** T02

**Statusi:** Përfunduar (2026-11-30).

### Objektivi dhe implementimi

- DbContext i vetëm me skema sipas moduleve, migrations, konfigurim connection string jashtë Git, timestamps UTC, precizion decimal dhe concurrency token (`xmin`).
- **Një përdorues aplikacioni PostgreSQL** `dentallab` (jo superuser), pronar i databazës `dentallab`:
  - përdoret për aplikacionin, migrimet eksplicite dhe backup-in;
  - një connection string i vetëm `ConnectionStrings:DentalLab`;
  - procedurë minimale inicializimi (`backend/database/init-database.sql`, fjalëkalim me `\password`).
- **Migrimet:**
  - Strategji e kontrolluar me EF Core migration bundle (EF Core tools 9.x), e ekzekutuar në mënyrë eksplicite nga deployment-i, kurrë në startup.
  - Prefero migrime backward-compatible kur është praktike.
- **Integration tests vetëm me Testcontainers:**
  - Një kontejner PostgreSQL 17 i përbashkët, me databazë të izoluar për çdo klasë testesh dhe migrimet reale.
  - Pa kredenciale dhe pa lidhje me PostgreSQL-in e zhvilluesit; Docker kërkohet vetëm për këto teste.
- PostgreSQL native mbetet databaza e zhvillimit.

### Acceptance criteria dhe testet

- [x] Migrimi nga DB bosh funksionon përmes bundle (`efbundle.exe` mbi DB të përkohshme në PostgreSQL 17.2 native: migrimi u aplikua, skema `migrations` u krijua automatikisht, ekzekutimi i dytë pa ndryshime).

- [x] Constraints, rollback i transaksionit dhe precizioni testohen me Testcontainers (PostgreSQL 17, përdorues `dentallab` jo superuser; databazë e izoluar për çdo klasë testesh, e verifikuar me test).

- [x] Aplikacioni nuk migron dhe nuk krijon DB në startup (architecture test dhe test integrimi me Testcontainers).

- [x] Asnjë secret në repo dhe në paketën e publikuar (`DefaultConnection` u hoq nga `appsettings.json`; kredenciali lokal u ruajt në user-secrets të API-së).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (0 warnings, 0 errors; 43 teste kaluan në tre ekzekutime radhazi: 16 architecture, 27 integration, nga të cilat 13 me PostgreSQL në Testcontainers; kontejneri u pastrua pas çdo ekzekutimi; PostgreSQL native i paprekur).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T04 — REST API conventions dhe error handling

**Varësitë:** T02,T03

**Statusi:** Përfunduar (2026-11-30).

### Objektivi dhe implementimi

- ProblemDetails, validation, exception mapping, OpenAPI, pagination, correlation ID, Serilog me redaction (password, cookie, token, connection string, referencë pacienti).
- Standardizo 400/401/403/404/409.
- Endpoint health readiness.
- Rrugët e panjohura kthejnë 404 ProblemDetails (backend-i nuk ka SPA fallback).
- **CORS:**
  - Policy me origjina eksplicite nga konfigurimi (`Cors:AllowedOrigins`), `AllowCredentials`, metoda dhe header-a të nevojshëm (`Content-Type`, `X-XSRF-TOKEN`, `Idempotency-Key`, `X-Correlation-ID`).
  - Kurrë wildcard me credentials; startup dështon në Production nëse lista është bosh ose përmban `*`.

### Acceptance criteria dhe testet

- [x] Teste për gabime dhe pagination (ProblemDetails me `code` dhe `correlationId` për 400/401/403/404/405/409/500, validim FluentValidation, JSON i pavlefshëm, 409 concurrency; faqosje me kufij).

- [x] Stack trace nuk ekspozohet (as mesazhi i exception-it; verifikuar në Testing dhe Production).

- [x] Kontrata dokumentohet (OpenAPI 3 në `/openapi/v1.json` jashtë Production, me përgjigjet standarde 400/500 ProblemDetails; kodet e gabimeve në `ErrorCodes`).

- [x] Test për konvertimin Europe/Tirane në Windows (`BusinessCalendar`: kufijtë e ditës, DST 2026, ndryshimi i vitit; fallback te id-ja Windows kur .NET punon pa ICU, i verifikuar në modalitetin NLS).

- [x] Teste CORS: origjina e lejuar merr header-at me credentials; origjina e palejuar refuzohet; preflight funksionon; rregullat e konfigurimit (wildcard, Production bosh/HTTP) testohen.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (0 warnings, 0 errors; pas rishikimit final 136 teste kaluan dy herë radhazi: 17 architecture, 9 domain, 10 application, 100 integration).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T05 — Inicializo React frontend dhe design system

**Varësitë:** T02,T04

**Statusi:** Përfunduar (2026-12-02).

### Objektivi dhe implementimi

- Aplikacion i pavarur në `frontend/`: Vite/TS me `package.json`, dev server dhe production build të vetin; versioni i Node.js fiksohet këtu (vetëm zhvillim/build).
- Routing, Ant Design, TanStack Query, Zod, layout responsive (React Hook Form shtyhet te T08, me formën e parë).
- **API client:**
  - Base URL i API-së nga `config.json` në runtime, i njëjti build për çdo hostname.
  - `credentials: 'include'` për çdo kërkesë.
  - Token antiforgery i marrë nga API dhe i dërguar në `X-XSRF-TOKEN` për mutations.
- react-i18next me shqip si gjuhë e vetme fillestare; stringjet e centralizuara.
- Assets/fonts lokalë.
- `web.config` për IIS (në `public/`): URL Rewrite për SPA fallback te `index.html`, cache headers (`index.html` dhe `config.json` me `no-cache`, assets me hash të pandryshueshëm).
- Dev server me HTTPS në `https://localhost:5173` (certifikata dev e ASP.NET Core), pa dev proxy, që pasqyron sjelljen cross-origin të prodhimit.
- Frontend-i nuk kërkon build të backend-it; testet mock-ojnë API-në.
- Loading, empty, error states.
- Test runner dhe lint.

### Acceptance criteria dhe testet

- [x] Build offline në runtime pa CDN (verify:dist; kontroll në Edge headless: vetëm origjina e frontend-it dhe e API-së, asnjë kërkesë e jashtme).

- [x] Build-i i frontend-it dhe testet kalojnë pa backend; output-i përmban `web.config` me rregullin URL Rewrite dhe nuk ka `config.json` (asnjë vlerë zhvillimi në bundle).

- [x] Base URL i API-së lexohet nga `config.json` në runtime (validim, normalizim, HTTPS në prodhim; ekran gabimi në shqip kur mungon).

- [x] Navigimi dhe error handling testohen (rrugët, 404, error boundary, ErrorState sipas `code`, klienti i API-së, antiforgery, retry).

- [x] Menu pa funksione të rreme: vetëm hyrja funksionale Kreu; modulet shtohen kur implementohen.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (npm ci, lint, typecheck, 111 teste, build, verify:dist: të gjitha kaluan; pas rishikimit final).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T06 — Identity dhe autentikimi lokal

**Varësitë:** T03,T04

**Statusi:** Përfunduar (2026-12-04).
- **Verifikuar në Windows:** backend 194/194 teste kaluan në dy ekzekutime radhazi (përfshirë PostgreSQL me Testcontainers); build 0 warnings, 0 errors.
- **Transferuar te T33** (vendim planifikimi i miratuar, 2026-12-04): smoke test-i IIS me dy site dhe login-i pa internet. Kërkesat nuk hiqen; ato janë kritere të detyrueshme pranimi të T33 dhe **nuk janë verifikuar ende**.

### Objektivi dhe implementimi

- ASP.NET Core Identity, login/logout/me (pa JWT).
- **Cookie dhe CSRF cross-origin:**
  - Cookie HttpOnly, Secure, `SameSite=Strict`, host-only te API.
  - Antiforgery për mutations: endpoint që kthen token-in në body; header `X-XSRF-TOKEN`; rifreskim pas login/logout.
  - Komunikim cross-origin, same-site me CORS dhe credentials.
- Password hashing, lockout, session expiry.
- Bootstrap admin me secret dhe ndryshim password.
- User aktiv/joaktiv dhe `CanLogin` (punonjës pa akses në aplikacion).
- **Data Protection:**
  - Keys persistente në direktori të konfigurueshme jashtë direktorisë së deployment-it.
  - Application name fiks `DentalLab`; sjellje standarde për lifetime/rotation.
  - Pa DPAPI të detyrueshëm ose enkriptim custom.
- **Smoke test i hershëm në IIS me dy site:** **transferuar te T33** (vendim i miratuar, 2026-12-04), ku konfigurohet infrastruktura reale Windows/IIS. Procedura mbetet në `docs/runbooks/t06-windows-verification.md`, Pjesa B.

### Acceptance criteria dhe testet

- [ ] Login pa internet: **transferuar te T33** (vendim i miratuar, 2026-12-04; runbook kontrolli 21). Nuk është verifikuar ende në IIS. Aplikacioni nuk përdor asnjë shërbim të jashtëm.

- [x] Password i gabuar, user i panjohur, i çaktivizuar, me `CanLogin=false` dhe i bllokuar refuzohen me të njëjtin 401 `invalid_credentials`, pa cookie autentikimi (`LoginTests`, `SignInGateTests`, Testcontainers në Windows, 2026-12-04).
  - **Defekt i gjetur dhe i rregulluar:** useri joaktiv dhe ai me `CanLogin=false` hynin me sukses (200 në vend të 401). Shkaku: Identity e thërret `IUserConfirmation` (`ActiveUserConfirmation`) vetëm kur `SignIn.RequireConfirmedAccount = true`, ndërsa opsioni ishte `false`. Korrigjimi: `RequireConfirmedAccount = true` (konfirmimi i email-it mbetet joaktiv).
  - **Teste regresioni:** `SignInGateTests` (5 teste: opsioni aktiv dhe çdo kombinim `IsActive`/`CanLogin` mbi `SignInManager` real) dhe `LoginTests.EveryLoginFailureLooksTheSame` (401 i njëjtë, pa cookie autentikimi, `/api/auth/me` mbetet 401).

- [x] CSRF dhe session expiry testohen; kërkesë pa token, me token të pavlefshëm ose të një sesioni tjetër refuzohet; origjinë e palejuar refuzohet (ekzekutuar në container dhe në Windows më 2026-12-04: antiforgery, 60 min idle, 12 h absolute, CORS, Data Protection pas rinisjes).

- [ ] Smoke test IIS me dy origjina (login, logout, antiforgery, sesioni pas recycle dhe redeploy, deep link): **transferuar te T33** (vendim i miratuar, 2026-12-04). Nuk është ekzekutuar ende.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale: build 0 warnings/0 errors; backend 194 teste (përfshirë PostgreSQL me Testcontainers) kaluan dy herë radhazi në Windows (2026-12-04); frontend-i nuk u ndryshua në T06 (111 teste në T05).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T07 — Role dhe permissions në backend

**Varësitë:** T06

**Statusi:** Implementuar (2026-12-07), në pritje të miratimit. Backend 288/288 teste kaluan (përfshirë PostgreSQL me Testcontainers); build 0 warnings, 0 errors. Migrimi: `20261206205851_AddRolesAndPermissions`. Parametrat e implementimit: `docs/decisions/T01-business-rules.md`, seksioni "Roles, permissions and user management parameters (T07)".

### Objektivi dhe implementimi

- User ka saktësisht një RoleId.
- RolePermission many-to-many.
- Katalog permissions i seed-uar (§5) dhe role të konfigurueshme.
- Policy handlers.
- **Resolvimi i permissions:**
  - Statusi aktiv, `CanLogin`, roli dhe permissions lexohen nga DB në çdo kërkesë të autentikuar.
  - Pa cache permissions; mos u mbështet vetëm te SecurityStamp periodik.
- Mbrojtje nga heqja e administratorit të fundit.
- Default deny.
- **Kërkesa të mbetura nga T06:**
  - **Revokimi i aksesit për sesione aktive:** çdo kërkesë e autentikuar kontrollon në DB që useri ekziston, `IsActive = true` dhe `CanLogin = true`; përndryshe 401 dhe sesioni mbyllet (T06 i bllokon këta usera vetëm në login).
  - **Ndryshimi i detyrueshëm i password-it:** kur `MustChangePassword = true`, të gjitha endpoint-et e mbrojtura kthejnë 403 me kod të qëndrueshëm, përveç `GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout` dhe `GET /api/antiforgery/token`.
  - **Bootstrap atomik i administratorit:** `bootstrap-admin` krijon userin dhe i cakton rolin administrator me të gjitha permissions në një transaksion të vetëm; nëse njëri hap dështon, nuk mbetet asnjë user.

### Acceptance criteria dhe testet

- [x] API 403 pa permission: çdo endpoint i administrimit kthen 401 pa sesion dhe 403 `forbidden` pa permission (`AccessControlTests`, `RoleManagementTests`).
- [x] Ndryshimi i permissions, i rolit ose çaktivizimi zbatohet në kërkesën pasuese, edhe për sesione aktive (`AccessControlTests.PermissionChangesApplyOnTheNextRequestWithoutSigningInAgain`, `AccountChangesEndExistingSessions`).
- [x] Useri i çaktivizuar ose me `CanLogin = false` me sesion aktiv merr 401 në kërkesën pasuese, edhe kur ndryshimi bëhet direkt në DB (`AccessControlTests`, PostgreSQL me Testcontainers).
- [x] Me `MustChangePassword = true` endpoint-et e mbrojtura kthejnë 403 `password_change_required`, ndërsa `me`, `change-password`, `logout` dhe `antiforgery/token` funksionojnë; pas ndryshimit të password-it aksesi rikthehet (`AccessControlTests`).
- [x] `bootstrap-admin` krijon administratorin me rolin e tij dhe të gjitha permissions në një transaksion; dështimi nuk lë as user, as rol; dy ekzekutime paralele krijojnë vetëm një administrator (`BootstrapAdministratorTests`).
- [x] Administratori i fundit aktiv nuk mund të çaktivizohet, të humbasë `CanLogin`, rolin ose permissions administrative, edhe me kërkesa konkurruese (`LastAdministratorTests`, përfshirë dy teste konkurrence).
- [x] Role name nuk përdoret për business authorization (`AuthorizationPolicyTests.NothingAuthorizesByRoleName`, `LastAdministratorTests.EligibilityDependsOnPermissionsNotOnTheRoleName`).
- [x] Endpoint pa policy dështon në test (`AuthorizationPolicyTests.EveryActionDeclaresItsAuthorization`) dhe në runtime refuzohet (default deny: `DefaultDenyTests`).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale: build 0 warnings/0 errors; backend 288/288 teste (Domain 9, Application 10, Architecture 31, Integration 238), 0 skipped (2026-12-07). Frontend-i nuk u ndryshua.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

### Diagram

``` mermaid
erDiagram
 USER }o--|| ROLE : has
 ROLE ||--o{ ROLE_PERMISSION : grants
 PERMISSION ||--o{ ROLE_PERMISSION : defines
```

------------------------------------------------------------------------

## T08 — UI login, punonjës dhe role

**Varësitë:** T05,T07

**Statusi:** Miratuar (2026-12-08) me dy përmirësime të detyrueshme, të implementuara më 2026-12-08:
- **Rregulli i nënbashkësisë së lejeve (rregullim sigurie):** `Users.Manage` vetëm nuk cakton më role më të fuqishme, nuk krijon përdorues të privilegjuar dhe nuk rivendos fjalëkalimin e administratorit; `Roles.Manage` vetëm nuk i shton më vetes leje. 403 `permission_delegation_forbidden`; kontrolli bëhet nën të njëjtin advisory lock (`PermissionDelegationTests`, `LastAdministratorTests`). Parametrat: seksioni "Permission-subset rule".
- **Code splitting:** faqet e administrimit ngarkohen me `React.lazy` pas kontrollit të lejes; bundle-i kryesor 1 138,59 kB (365,38 kB gzip), më parë 1,44 MB.

Parametrat: `docs/decisions/T01-business-rules.md`, seksioni "Frontend authentication and administration parameters (T08)".

### Objektivi dhe implementimi

- Login/logout, session handling, lista user, krijim/çaktivizim/reset password, aktivizim/çaktivizim i `CanLogin`, role editor me permissions të grupuara.
- React Hook Form (format e para) dhe vendimi për gjenerimin e klientit TypeScript nga OpenAPI (shtyrë nga T05).
- Menu sipas aksesit.
- Mos ruaj token në localStorage.

### Acceptance criteria dhe testet

- [x] User pa akses nuk sheh menunë dhe nuk kalon API: menuja dhe rrugët filtrohen sipas permissions nga `GET /api/auth/me`; URL direkte tregon faqen "Nuk keni akses" pa thirrur API-në; 403 nga API-ja rifreskon permissions (`auth.test.tsx`, `users.test.tsx`). API-ja mbetet kufiri i sigurisë (T07).

- [x] Admin cakton një rol (forma e userit, me `version` për konkurrencën; `users.test.tsx`).

- [x] Punonjësi pa login mund të krijohet dhe të jetë i caktueshëm: `CanLogin = false`, pa fjalëkalim, mbetet aktiv në listë (`users.test.tsx`).

- [x] Gabimet paraqiten qartë: mesazhe shqip sipas `code` (përfshirë `last_administrator`, `role_in_use`, `role_name_taken`, `user_name_taken`, `concurrency_conflict` me "Ringarko", `password_change_required`), gabimet e validimit te fushat përkatëse, gabimi i rrjetit i dalluar nga sesioni i përfunduar.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale: `npm run lint`, `typecheck`, `npm test` (161 teste, 15 skedarë), `build`, `verify:dist`: të gjitha kaluan (2026-12-07). Backend-i nuk u ndryshua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

- Vendime të T08: React Hook Form 7.93.0 (MIT) për format; klienti TypeScript **nuk** gjenerohet nga OpenAPI (kontrata të shkruara me dorë për çdo modul; rishikohet kur API-ja të rritet).
- Kontrolli manual në IIS dhe pa internet mbetet te T33.

------------------------------------------------------------------------

## T09 — Konfigurimet e laboratorit dhe audit log

**Varësitë:** T07

**Statusi:** Miratuar (2026-12-08). Migrimi: `20261208071246_AddSettingsAndAudit`. Parametrat: `docs/decisions/T01-business-rules.md`, seksioni "Laboratory settings and audit parameters (T09)".

### Objektivi dhe implementimi

- **LaboratorySettings singleton:**
  - Emër, adresë, kontakte, logo, identifikues biznesi opsional.
  - Të dhëna bankare opsionale për ALL dhe EUR.
  - Dy cilësime të pavarura për printimin e referencës së pacientit në preventivë dhe në fatura.
- **Audit:**
  - Audit për ndryshime kritike me actor/time/entity/action dhe vlera të nevojshme.
  - Audit i mbrojtur nga editimi normal: pa API për editim/fshirje. Mbrojtja në nivel DB (p.sh. trigger që refuzon UPDATE/DELETE) vendoset këtu, sepse përdoruesi i vetëm i DB-së është pronar i tabelave.
- Logo me validim tipi/madhësie, ruajtur write-once nën data root të konfigurueshëm.

### Acceptance criteria dhe testet

- [x] Konfigurimi dhe logo ruhen lokalisht: rreshti i vetëm `settings.laboratory_settings` (me `xmin`); logoja PNG/JPEG ≤ 1 MiB ruhet write-once nën `{DataRoot}\files\settings` me SHA-256 (`SettingsTests`).

- [x] Audit nuk përmban password: as fjalëkalime, hash, security stamp, token apo emra të shtypur gabim në login (`AuditTrailTests`, përfshirë kontrollin e gjithë tabelës).

- [x] Regjistrimet e audit nuk mund të ndryshohen ose fshihen nga aplikacioni; mbrojtja e zgjedhur në DB testohet: trigger që refuzon `UPDATE`, `DELETE` dhe `TRUNCATE` (`AuditTrailTests.TheDatabaseRejectsChangingOrDeletingAuditRows`); asnjë endpoint shkrimi. Pronari i DB-së mund ta heqë trigger-in (kufizim i pranuar, D029).

- [x] Akses i kufizuar: `Settings.Manage` për konfigurimet dhe logon, `Audit.View` për auditin; 401/403 testohen në backend dhe në UI.

- [x] Test i ndryshimeve: auditi regjistrohet në të njëjtin transaksion me ndryshimin; ndryshimet e refuzuara (403, 409, validim) nuk lënë regjistrim; versioni i vjetër jep 409.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-08): backend build 0 warnings/0 errors, 341/341 teste (Application 25, Domain 9, Architecture 31, Integration 276), 0 skipped; frontend lint, typecheck, 179/179 teste, build dhe verify:dist kaluan.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T10 — Klientët dhe dentistët API

**Varësitë:** T07,T09

**Statusi:** Miratuar (2026-12-08). Migrimi: `20261208083151_AddCustomers`. Parametrat: `docs/decisions/T01-business-rules.md`, seksionet "Customer and dentist-contact parameters (T10)" dhe "Requirements for the document tasks (from T10)".

### Objektivi dhe implementimi

- Customer (klinikë ose dentist i pavarur) me emër, kontakte, adresë, NIPT opsional, DefaultCurrency ALL/EUR, aktiv/joaktiv.
- Disa Dentist kontaktues opsionalë për klient; dentistët nuk janë palë faturimi.
- Search/pagination.
- Mos fshi klient me histori.

### Acceptance criteria dhe testet

- [x] CRUD me permissions: `Customers.View` për leximin, `Customers.Manage` për ndryshimet; 401/403 për çdo endpoint, pa ndryshime dhe pa audit (`CustomerTests.CustomerEndpointsRequireTheirPermissions`). Dentistët arrihen vetëm përmes klientit të tyre (404 për klient tjetër).

- [x] Klient joaktiv nuk përdoret në dokument të ri: `CustomerService.CheckUsableForNewDocumentAsync` kthen 409 `customer_inactive`/`dentist_inactive` dhe refuzon dentistin e një klienti tjetër; modulet e dokumenteve (T15, T20, T23) e thërrasin (`CustomerTests.InactiveCustomersAndDentistsCantBeUsedOnNewDocuments`).

- [x] Historiku ruhet: çaktivizim në vend të fshirjes; `DELETE` lejohet vetëm pa referenca, përndryshe 409 `customer_has_history`/`dentist_has_history` (`CustomerTests.CustomersAndDentistsWithHistoryAreNeverDeleted`); çdo ndryshim auditohet në të njëjtin transaksion.

- [x] Validim currency: vetëm `ALL`/`EUR` (validator, check constraint në DB, filtri i listës), test unit dhe integrimi.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-08): backend build 0 warnings/0 errors; 385/385 teste (Domain 19, Application 39, Architecture 31, Integration 296), 0 skipped. Frontend-i nuk u ndryshua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T11 — UI klientët

**Varësitë:** T08,T10

**Statusi:** Miratuar (2026-12-08). Pa ndryshime në backend. Parametrat: `docs/decisions/T01-business-rules.md`, seksioni "Customer management UI (T11)".

### Objektivi dhe implementimi

- Listë, kërkim, formë, detaje dhe dentistë sipas modelit të miratuar (D001).
- Placeholder vetëm për seksionet financiare që vijnë më pas.

### Acceptance criteria dhe testet

- [x] CRUD funksional: `/customers` (listë me kërkim, filtër statusi dhe monedhe, faqosje në server), `/customers/new`, `/customers/:id` (formë, aktivizim/çaktivizim, fshirje me konfirmim) dhe dentistët kontaktues brenda klientit (shto, ndrysho, çaktivizo, fshi me konfirmim). `Customers.View` sheh gjithçka vetëm për lexim; veprimet e ndryshimit kërkojnë `Customers.Manage`; URL direkte mbrohen (`customers.test.tsx`).

- [x] Validim dhe error states: kontrolle në formë, gabimet e serverit te fushat (NIPT i zënë te fusha NIPT), mesazhe shqip për `customer_has_history`/`dentist_has_history` (këshillon çaktivizimin), `concurrency_conflict` me "Ringarko" pa ripërsëritur ndryshimin, gabime ngarkimi me "Provo përsëri".

- [x] Klientët joaktivë dallohen: etiketa "Joaktiv" në listë dhe te dentistët, filtri i statusit, njoftim në faqen e klientit që historiku ruhet.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale: shih raportin e T11 (2026-12-08). Backend-i nuk u ndryshua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Seksioni financiar është vetëm placeholder; etiketat shqip të auditimit për `customer.*`/`dentist.*` u shtuan.

------------------------------------------------------------------------

## T12 — Katalogu i produkteve dhe çmimet standarde API

**Varësitë:** T07,T09

**Statusi:** Miratuar (2026-12-08), me dy korrigjime të detyrueshme të implementuara më 2026-12-08 (fshehja e çmimeve në përgjigjet e auditimit pa `Prices.View`; përjashtimi i skedarëve lokalë të konfigurimit nga build/publish). Migrimi: `20261208152138_AddProductCatalog`. Parametrat: `docs/decisions/T01-business-rules.md`, seksionet "Product catalog and standard price parameters (T12)" dhe "Requirements for the pricing and document tasks (from T12)". Pa ndryshime në frontend.

### Objektivi dhe implementimi

- ProductCategory, Product me code unik, emër, njësi, aktiv.
- ProductPrice unik për ProductId/Currency.
- Çmime ALL/EUR të pavarura, pa konvertim; validim sipas shkallës së monedhës (ALL 0, EUR 2 shifra).
- Çmim i munguar nuk trajtohet si zero.
- Ndarje permissions Products/Prices.

### Acceptance criteria dhe testet

- [x] Constraints për çmime jo negative dhe unikësi: check constraints `Amount >= 0`, ALL pa decimale, monedha vetëm `ALL`/`EUR`; çelës primar (`ProductId`, `Currency`); kod produkti unik (indeks unik, ruajtur me shkronja të mëdha); emër kategorie unik pa dallim shkronjash. Validatori refuzon vlera negative dhe jashtë shkallës (ALL 0, EUR 2) pa rrumbullakim (`CatalogTests.TheDatabaseEnforcesPriceConstraints`, `PricesOutsideTheCurrencyScaleOrNegativeAreRejected`, `ProductCodesAreUniqueIgnoringCase`).

- [x] Çmimet nuk dalin te user pa akses: pa `Prices.View` fusha `prices` mungon plotësisht në listë, detaje dhe përgjigjet e ndryshimit; çmimet vendosen vetëm me `Prices.Manage` (`Products.Manage` nuk mjafton); 401/403 për çdo endpoint (`CatalogTests.PricesAreNeverReturnedWithoutPricesView`, `CatalogEndpointsRequireTheirPermissions`). Çmimi që mungon kthehet `null`, kurrë zero.

- [x] Historiku i dokumenteve nuk preket: ndryshimet e katalogut nuk prekin rreshtat ekzistues (test me tabelë zëvendësuese me FK restrictive dhe snapshot); produkt me histori nuk fshihet (409 `product_has_history`), çaktivizohet; produkt joaktiv nuk përdoret në dokument të ri (`CatalogService.CheckUsableForNewDocumentAsync`, 409 `product_inactive`).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-08): backend build 0 warnings/0 errors; 434/436 teste kaluan (Domain 33, Application 57, Integration 315, Architecture 29/31), 0 skipped. Dy dështimet (`LocalSettingsPolicyTests` për `appsettings.Local.example.json`) vinin nga ndryshimi i `DentalLab.Api.csproj` në commit `c15dcbf`; u korrigjuan me T13 (shih raportin e T13). Frontend-i nuk u ndryshua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Etiketat shqip të auditimit për `product_category.*`/`product.*` u shtuan me T14.

------------------------------------------------------------------------

## T13 — Çmime individuale dhe resolver

**Varësitë:** T10,T12

**Statusi:** Miratuar (2026-12-08). Migrimi: `20261208173208_AddCustomerPrices`. Parametrat: `docs/decisions/T01-business-rules.md`, seksionet "Customer-specific prices and price resolution (T13)" dhe "Requirements for the document tasks (from T13)". Pa ndryshime në frontend.

### Objektivi dhe implementimi

- CustomerProductPrice unik Customer/Product/Currency.
- Override i përhershëm opsional.
- Resolver individual pastaj standard.
- Manual override vetëm me Prices.Override.
- Snapshot standard/suggested/final/source (Standard/Customer/Manual).
- Pa përqindje dhe pa zbritje në MVP.

### Acceptance criteria dhe testet

- [x] Teste për fallback, monedhë të munguar, zero të qëllimshme, override të paautorizuar: `PriceResolver` (çmim individual → standard në të njëjtën monedhë → `price_missing`, kurrë zero, kurrë monedha tjetër ose monedha e paracaktuar e klientit); override manual pa `Prices.Override` → 403 `price_override_forbidden` (`CustomerPricingTests`, `PricingTests`).
- [x] Ndryshimi i çmimit nuk prek snapshot: `PriceSnapshot` (standard/suggested/final/source) i ruajtur në tabelë zëvendësuese mbetet i pandryshuar pas ndryshimit/fshirjes së çmimit individual dhe ndryshimit të çmimit standard (`CustomerPricingTests.PriceChangesNeverTouchExistingSnapshots`).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-08): backend build 0 warnings/0 errors; 486/486 teste (Domain 44, Application 73, Architecture 37, Integration 332), 0 skipped; publish Release i verifikuar pa skedarë lokalë/shembull. Frontend-i nuk u ndryshua.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Etiketat shqip të auditimit për `customer_price.*` u shtuan me T14.

### Diagram

``` mermaid
flowchart TD
 A[Çmim manual i autorizuar?] -->|Po| B[Manual]
 A -->|Jo| C[Çmim individual ekziston?]
 C -->|Po| D[Individual]
 C -->|Jo| E[Standard]
 E --> F[Gabim nëse mungon]
```

------------------------------------------------------------------------

## T14 — UI katalogu dhe çmimet individuale

**Varësitë:** T11,T12,T13

**Statusi:** Miratuar (2026-12-10). Pa ndryshime në backend. Parametrat: `docs/decisions/T01-business-rules.md`, seksioni "Catalog and customer pricing UI (T14)". Paralajmërimet e Ant Design dhe optimizimi i performancës së frontend-it shtyhen në T32.

### Objektivi dhe implementimi

- Lista/kategori/produkt, çmime ALL/EUR.
- Seksion çmimesh në kartelën e klientit vetëm për produktet e personalizuara.
- Heqja e override rikthen standardin.
- Permission për editim.

### Acceptance criteria dhe testet

- [x] CRUD dhe fallback të dukshme: `/products` (kërkim, filtër kategorie dhe statusi, faqosje në server), `/products/new`, `/products/:id` (formë, aktivizim/çaktivizim, fshirje me konfirmim; `product_has_history` këshillon çaktivizimin), dialogu i kategorive (krijim, riemërtim, fshirje; `category_name_taken`, `category_in_use`), çmimet standarde ALL/EUR si veprim i veçantë. Në kartelën e klientit: çmimet individuale (shto, ndrysho, hiq) me çmimin standard krahas; "Pa çmim standard" kur mungon; konfirmimi i heqjes shpjegon se rikthehet çmimi standard (`catalog.test.tsx`, `customerPrices.test.tsx`).

- [x] Përdorues pa Prices.View nuk merr vlera nga API: UI nuk shfaq kolona, karta ose seksione çmimesh dhe nuk thërret API-në e çmimeve individuale; vlerat e fshehura dhe ato që mungojnë nuk shfaqen kurrë si 0; pas heqjes së `Prices.View` çmimet e ruajtura në cache zhduken. Kombinimet e pazakonta (`Prices.Manage` ose `Prices.ManageCustomerPrices` pa `Prices.View`) tregojnë vetëm njoftim. Etiketat e auditimit tregojnë ndryshimet e fshehura si "u ndryshua", pa vlerë.

- [x] Pa konvertim automatik: ALL dhe EUR redaktohen dhe shfaqen veç e veç; UI nuk llogarit e nuk konverton shuma; vlerat jashtë shkallës refuzohen, nuk rrumbullakohen; fusha bosh = pa çmim (`null`), 0 = çmim (`money.test.ts`).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-09): lint pa gabime, typecheck OK, 256/256 teste frontend (202 ekzistuese + 54 të reja), build OK, `verify:dist` OK. Backend-i nuk u ndryshua dhe nuk u riekzekutua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Etiketat shqip të auditimit për `product_category.*`, `product.*` dhe `customer_price.*` u shtuan.

------------------------------------------------------------------------

## T15 — Domain i porosive, numerimi dhe API bazë

**Varësitë:** T10,T13

**Statusi:** Miratuar (2026-12-10). Migrimi: `20261209235246_AddOrdersAndDocumentNumbering`. Parametrat: `docs/decisions/T01-business-rules.md`, seksioni "Orders, numbering and idempotent creation (T15)". Pa ndryshime në frontend.

### Objektivi dhe implementimi

- **Order/OrderItem:**
  - Klient, dentist opsional i klientit, `PatientReference` opsional, datë marrjeje/dorëzimi, shënime, monedhë.
  - Produkte me sasi integer dhe çmime snapshot.
  - FDI (dhëmbë të përhershëm 11–48) dhe nofull opsionale Upper/Lower/Both, informative; shade opsional.
- Një ose disa punonjës me OrderAssignment (users aktivë, edhe pa login).
- **DocumentSequence gjenerik:**
  - Për tip/vit biznesi (Europe/Tirane), numër atomik me row lock brenda transaksionit, unique index.
  - Porosia merr `ORD-YYYY-NNNNN` në krijim.
  - Mekanizmi ripërdoret nga T19/T20/T23 dhe është i pavarur nga PDF.
- Idempotency për krijimin e porosisë.
- Concurrency për editim.

### Acceptance criteria dhe testet

- [x] Krijim dhe editim me permissions: `Orders.View`/`Create`/`Edit`/`Assign`; krijimi dhe ndryshimi i rreshtave kërkojnë edhe `Prices.View`; çmimi manual kërkon `Prices.Override`; pa `Prices.View` përgjigjet nuk kanë shuma (`OrderTests`).

- [x] Sasi pozitive: integer > 0 (validim + check në DB); sasia, kur mungon, merr numrin e dhëmbëve (`OrderContractTests`, `OrderTests`).

- [x] Monedhë unike: `ALL`/`EUR` për porosi; rreshtat referojnë `(OrderId, Currency)`, pa konvertim dhe pa monedhën e paracaktuar të klientit.

- [x] Çmime të verifikuara server-side: `PriceResolver` + `Finalize`, snapshot standard/suggested/final/source, totale `Money` (D007); totalet e klientit nuk pranohen; ndryshimet e çmimeve nuk prekin snapshot-et.

- [x] Klient/produkt joaktiv refuzohet për shtesa të reja: edhe dentist dhe punonjës joaktiv; kontrollet bëhen me `FOR SHARE` brenda transaksionit (test me çaktivizim konkurrent); FK restrictive (fshirja bllokohet).

- [x] Teste concurrent për numra unikë; retry me të njëjtin idempotency key nuk krijon porosi të dyfishtë: 12 krijime paralele → `ORD-YYYY-00001…00012` pa boshllëqe; inicializim konkurrent i tipit/vitit të ri; rollback nuk konsumon numër; sekuenca të pavarura për tip/vit; retry dhe 6 dublikata paralele me të njëjtin key → një porosi, një numër, një audit; key i njëjtë me kërkesë/përdorues tjetër → 409 `idempotency_key_reused` (`OrderTests`).

- [x] Referenca e pacientit nuk shfaqet në log ose error response (test me log-et e API-së dhe përgjigjet 400/409); në audit ruhet vetëm "changed".

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-10): backend build 0 warnings/0 errors; 569/569 teste (Domain 77, Application 96, Architecture 37, Integration 359; 83 të reja), 0 failed, 0 skipped; integration 1 min 27 s (PostgreSQL 17 me Testcontainers). Frontend-i nuk u ndryshua dhe nuk u riekzekutua.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Etiketat shqip të auditimit për `order.*` mbeten për T17.

------------------------------------------------------------------------

## T16 — Statuset dhe rregullat e porosive

**Varësitë:** T15

### Objektivi dhe implementimi

- **Statuset dhe tranzicionet:**
  - Pending/InProgress/Ready/Delivered/Cancelled (D005).
  - Transitions eksplicite, timestamps dhe audit.
  - Ready → InProgress për ripunim.
  - Delivered → Ready (rihapje) vetëm me Orders.Reopen dhe arsye të detyrueshme.
- **Vlerat financiare:** editim financiar vetëm kur porosia nuk është Delivered, Cancelled ose e lidhur me faturë aktive të lëshuar.
- **Lidhja me faturat:**
  - T16 implementon rregullat e tranzicioneve të disponueshme në këtë fazë.
  - Kufizimet për porositë me faturë aktive të lëshuar plotësohen në T23.
  - Pa entitete placeholder faturash, tabela të përkohshme ose abstraksione të panevojshme.
  - Faturimi nuk ndryshon statusin automatikisht.
- Pa production tasks.

### Acceptance criteria dhe testet

**Statusi:** Miratuar (2026-12-10). Pa migrim (historia = audit log).

- [x] Teste për transitions të lejuara/refuzuara, rihapje me/pa permission dhe arsye, konkurrencë, anulim dhe histori: matrica e plotë 5×5×3 (`OrderLifecycleTests` në Domain) dhe 35 operacione nëpërmjet API-së; leje të veçanta `Orders.UpdateStatus`/`Cancel`/`Reopen` (403 pa to, pa nevojë për `Prices.View`, pa shuma në përgjigje); arsye bosh/mungon/> 500 → 400; version i vjetër → 409; gara të detyruara me row lock (dorëzim vs editim rreshtash, dorëzim vs anulim, dy tranzicione, tranzicion vs caktime/detaje) → vetëm njëra kalon; numri dhe snapshot-et ruhen; histori në audit me status nga → në dhe arsye (`OrderLifecycleTests` në Integration).
- [x] Statusi financiar nuk ndryshohet manualisht: porosia nuk ka status financiar; endpoint-i i përgjithshëm nuk ka fushë statusi; rreshtat (vlerat financiare) editohen vetëm në Pending/InProgress/Ready (409 `order_not_editable` në Delivered/Cancelled).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-10): backend build 0 warnings/0 errors; 683/683 teste (Domain 165, Application 107, Architecture 37, Integration 374; 114 të reja), 0 failed, 0 skipped; integration 3 min 13 s (PostgreSQL 17 me Testcontainers). Frontend-i nuk u ndryshua dhe nuk u riekzekutua.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Etiketat shqip dhe UI mbeten për T17; kufizimet e faturës aktive për T23.

### Diagram

``` mermaid
stateDiagram-v2
 [*] --> Pending
 Pending --> InProgress
 InProgress --> Ready
 Ready --> InProgress : ripunim
 Ready --> Delivered
 Delivered --> Ready : rihapje (Orders.Reopen + arsye)
 Pending --> Cancelled
 InProgress --> Cancelled
 Ready --> Cancelled
```

------------------------------------------------------------------------

## T17 — UI porositë dhe përzgjedhja FDI

**Varësitë:** T08,T14,T15,T16

### Objektivi dhe implementimi

- Listë me filtra status/klient/afat/punonjës.
- **Forma:**
  - Rreshta produktesh.
  - FDI e thjeshtë (dhëmbë të përhershëm) me nofull opsionale.
  - Shade, sasi e editueshme në mënyrë të pavarur.
  - Çmim i sugjeruar dhe manual vetëm me permission.
- Veprime statusi (përfshirë rihapjen me arsye), assignment.
- Pamje detajesh.

### Acceptance criteria dhe testet

**Statusi:** Miratuar (vendimet e T17 të miratuara nga përdoruesi; korrigjimet e T17 — filtri i afatit, idempotenca pas rezultatit të pasigurt, ringarkimi pas konfliktit — të verifikuara më 2026-12-14). Pa migrim.

- [x] Krijim me pak klikime: një faqe (klient → produkt → dhëmbë → ruaj); monedha propozohet nga klienti, sasia nga numri i dhëmbëve, data e marrjes sot (Europe/Tirane); lookup-e në server me faqe.
- [x] Totalet verifikohen nga API: para ruajtjes shumat janë "paraprake" (preview nga `GET /api/orders/price-preview`, aritmetikë e saktë në njësi minimale); pas ruajtjes shfaqen snapshot-et dhe totali i ruajtur; kërkesat nuk dërgojnë totale, burime ose snapshot-e.
- [x] 409 trajtohet pa humbur input: konflikti shpjegohet (një veprim tjetër ndryshoi porosinë) dhe input-i mbetet; "Ringarko" paralajmëron se ndryshimet e paruajtura hidhen, merr porosinë aktuale dhe rinis editorin me vlerat dhe versionin aktual (korrigjim 2026-12-14), pa ripërsëritje automatike dhe pa i bashkëngjitur version të ri payload-it të vjetër; `order_not_editable`/`order_transition_not_allowed` rifreskojnë porosinë; krijimi me rezultat të pasigurt ruan payload-in dhe çelësin në memorie, bllokon dërgimin e të dhënave të ndryshuara me çelës të ri, ofron riprovim të qartë me çelësin origjinal dhe paralajmëron para braktisjes ose largimit (korrigjim 2026-12-14).
- [x] Filtri i afatit (korrigjim 2026-12-14): `dueDateFrom`/`dueDateTo` opsionale, gjithëpërfshirëse, në server para faqosjes; interval i kundërt → 400; porositë pa afat përjashtohen kur jepet një kufi.
- [x] Çmimet e fshehura sipas permission: pa `Prices.View` nuk shfaqet asnjë shumë (as 0), krijimi dhe editimi i rreshtave kërkojnë `Prices.View`, çmimi manual `Prices.Override`; query-t e çmimeve kanë gjendjen e `Prices.View` në key dhe `gcTime` 0.
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-12): frontend lint, typecheck, 290/290 teste (34 të reja), build, `verify:dist`; backend build 0 warnings/0 errors, 687/687 teste (4 të reja), 0 skipped. Pas korrigjimeve (2026-12-14, bashkë me T18): shih raportin e T18.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (README frontend/backend, decision log T17).

------------------------------------------------------------------------

## T18 — Bashkëngjitjet e porosive

**Varësitë:** T15,T17

### Objektivi dhe implementimi

- Foto (JPG/PNG), dokumente PDF dhe skanime dentare (STL/PLY/OBJ), të miratuara në T01.
- **Ruajtja:**
  - File storage nën data root të konfigurueshëm jashtë webroot, emra të gjeneruar.
  - Write-once: temp + rename para commit të referencës në DB.
- **Validimi:**
  - Limit madhësie i konfigurueshëm si në IIS (`maxAllowedContentLength`) ashtu edhe në aplikacion.
  - Allowlist, kontroll tipi.
- Upload/download i autorizuar me Attachments.Manage/Attachments.View, metadata.
- Fshirje fizike e shtyrë jashtë dritares së backup-it.

### Acceptance criteria dhe testet

**Statusi:** Miratuar (2026-12-14). Migrimi `20261214002257_AddOrderAttachments` (verifikuar vetëm me Testcontainers). Vendimet e miratuara: shih decision log T18.

- [x] Path traversal dhe akses pa permission refuzohen: emri i klientit është vetëm metadata (pastrohet, nuk bëhet kurrë path), emri i ruajtjes gjenerohet nga serveri; çdo endpoint kërkon `Orders.View` + `Attachments.View`/`Attachments.Manage` (403 të testuara); një bashkëngjitje arrihet vetëm përmes porosisë së saj (404 për porosi tjetër).
- [x] Upload mbi limitin refuzohet qartë (413 `payload_too_large`, i numëruar gjatë streaming, pa i besuar Content-Length; limit i konfigurueshëm `Attachments:MaxFileSizeBytes`, IIS `maxAllowedContentLength` në `web.config` pak mbi të); skedari nuk arrihet nga URL statike (testuar).
- [ ] Backup përfshin skedarët (verifikohet në T34). Skedarët janë write-once nën `{DataRoot}/files/attachments`, publikohen para commit-it dhe nuk fshihen kurrë nga aplikacioni.
- [x] Upload/download testohen (backend: 11 teste integrimi + teste të formateve; frontend: 11 teste).
- [x] Pa preview 3D në MVP: STL/PLY/OBJ vetëm shkarkohen; preview vetëm për JPG/PNG.
- [x] Fshirja është logjike (skedari mbetet); fshirja fizike e skedarëve të hequr dhe jetimë pas dritares së backup-it **shtyhet në T34** (miratuar 2026-12-14; shih decision log T18).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-14, bashkë me korrigjimet e T17): backend build 0 warnings/0 errors, 743 teste kalojnë (Domain 165, Application 151, Architecture 37, Integration 390; 56 të reja), 0 skipped. Ekzekutimi i parë i plotë kishte 2 dështime integrimi me 401 (`OrderTests`, `OrderLifecycleTests`); të dyja klasat kaluan më pas veçmas (42/42) dhe i gjithë projekti i integrimit kaloi në riekzekutim (390/390, 1 min 42 s). Një kërcim i orës së host-it është shpjegim i mundshëm, jo shkak i vërtetuar; hetohet vetëm nëse përsëritet; frontend lint, typecheck, 306/306 teste (16 të reja), build (chunk-u kryesor 1 171 kB), `verify:dist`.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (README backend/frontend, decision log T18).

------------------------------------------------------------------------

## T19 — Infrastrukturë dokumentesh dhe PDF

**Varësitë:** T03,T09,T15

### Objektivi dhe implementimi

- Ripërdor DocumentSequence nga T15 për `QUO-YYYY-NNNNN` dhe `INV-YYYY-NNNNN` (numër në lëshim, draft pa numër).
- UUID/idempotency për issue.
- **Libraria PDF:**
  - Vendos libraria PDF: PDFsharp + MigraDoc (MIT) — vendim përfundimtar i D020 (2026-12-14); QuestPDF nuk vlerësohet.
  - Implemento pas `IPdfRenderer`.
- **Template PDF:**
  - Font lokal që mbështet ë/ç, logo nga snapshot, pagination.
  - "Dokument jofiskal" dhe version i template-it i ruajtur.
- Storage write-once me checksum.
- **Rikuperimi i PDF-ve:**
  - Claim/lease persistent.
  - Shërbim në background në startup dhe periodik, plus gjenerim on-demand me të njëjtin claim.
  - Pa transaksion ose lock gjatë renderimit; rimarrje e claim-it të skaduar.
  - Publikim atomik.

**Statusi:** Miratuar (2026-12-15); licenca MIT e PDFsharp-MigraDoc 6.2.4 u verifikua me tag-un upstream `v6.2.4`, dhe politika e përditësimit u zëvendësua (D020). Idempotenca reale e lëshimit: T20 (preventivë) dhe T23 (fatura). Migrimi `20261214215407_AddDocumentPdfs` (tabela `documents.document_pdfs` + trigger imutabiliteti). Detajet: decision log "Document PDF infrastructure (T19)". Integrimi me lëshimin e preventivëve/faturave dhe endpoint-et e shkarkimit mbeten në T20/T21/T23/T24.

### Acceptance criteria dhe testet

- [x] PDF pa internet dhe pa remote assets: fontet Noto Sans të ngulitura në assembly, logo nga snapshot-i (bytes të verifikuara me SHA-256); testet verifikojnë fontet e ngulitura dhe mungesën e link-eve/veprimeve të jashtme.

- [x] Dokumentet e lëshuara nuk ndryshojnë kur ndryshon logoja: snapshot-i ruan skedarin dhe hash-in e logos; test me ndryshim logoje pas lëshimit; logo e ndryshuar në disk → dështim i regjistruar, kurrë logo tjetër.

- [x] Ndërprerja e procesit ose recycle gjatë gjenerimit jep saktësisht një PDF të vlefshëm pas rinisjes: teste për claim të skaduar para dhe pas publikimit (adoptim i skedarit), fshirje e temp-eve të vjetra, rikuperim në startup të API-së.

- [x] Përpjekje konkurruese nuk publikojnë skedarë konfliktues; dështimi i PDF nuk ndryshon të dhënat financiare: 8 përpjekje paralele → një skedar; përpjekja me claim të skaduar nuk mbishkruan; dështimi lë snapshot-in, numrin dhe sekuencën të pandryshuara; trigger-i refuzon ndryshimin/fshirjen.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-14): build 0 warnings/0 errors; 794 teste kalojnë (Domain 165, Application 179, Architecture 37, Integration 413; 51 të reja), 0 skipped, integrimi 4 min 42 s; publish Release (IIS-win-x64) përmban PDFsharp/MigraDoc, fontet e ngulitura dhe `licenses\`. Frontend i pandryshuar (nuk u riekzekutua).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (D020, ADR 0002/0004, decision log T19, README backend, CLAUDE.md).

------------------------------------------------------------------------

## T20 — Preventivët API dhe domain

**Varësitë:** T13,T15,T19

### Objektivi dhe implementimi

- Quotation/Items, Draft/Issued/Cancelled.
- **Krijimi:**
  - Krijim direkt, ose nga porosi ekzistuese me kopjim rreshtash dhe snapshot.
  - Editimi i preventivit nuk ndryshon porosinë burim.
- Çmime snapshot dhe manual override.
- **Lëshimi:**
  - Finalizim atomik me Quotations.Issue, numerim, audit, idempotency.
  - Draft editueshëm, issued immutable.
- Anulim i kontrolluar me Quotations.Cancel dhe arsye.
- `ValidUntil` informative.

**Statusi:** Miratuar (2026-12-16), me korrigjimin e implementuar: preventivi nuk krijohet nga porosi e anuluar (409 `quotation_source_order_cancelled`, amendamenti i D011). Migrimi `20261215211807_AddQuotations` (verifikuar vetëm me Testcontainers). Detajet: decision log "Quotations (T20)".

### Acceptance criteria dhe testet

- [x] Teste për totals/rounding (ALL 0, EUR 2 shifra, away-from-zero për rresht), permissions (401/403 për çdo endpoint, fshehja e çmimeve pa `Prices.View`), retry (idempotency e lëshimit, kërkesa paralele), status, klient (joaktiv, dentist i klientit tjetër) dhe currency (pa konvertim).

- [x] Ndryshimi i katalogut nuk prek issued: snapshot-i, rreshtat dhe skedari PDF mbeten të pandryshuar pas ndryshimit të klientit, produktit, çmimit dhe laboratorit.

- [x] Preventivi nga porosi nuk modifikon porosinë: porosia (JSON dhe version) identike para/pas krijimit, editimit dhe lëshimit të preventivit; snapshot-et kopjohen pa riçmim.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-15): build 0 warnings/0 errors; 834 teste kalojnë (Domain 169, Application 199, Architecture 37, Integration 429; 40 të reja), 0 skipped, integrimi 2 min 12 s. Frontend i pandryshuar (nuk u riekzekutua).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (decision log T19/T20 dhe D020, ADR 0002/0004, README backend, CLAUDE.md).

------------------------------------------------------------------------

## T21 — Preventiv PDF dhe konvertim në porosi

**Varësitë:** T20,T16

### Objektivi dhe implementimi

- PDF me të dhëna laborator/klient (snapshot), numër, datë, rreshta, total, monedhë, referencë pacienti sipas cilësimit dhe vlefshmëri opsionale.
- Ruaj snapshot dhe PDF origjinal.
- **Konvertimi:**
  - Vetëm preventivi direkt i lëshuar konvertohet, një herë në porosi me çmime të trashëguara, idempotent.
  - Preventivi nga porosi nuk konvertohet.
  - Preventivi i konvertuar nuk anulohet.
- Recovery sipas mekanizmit të T19 nëse gjenerimi PDF dështon pas commit.

**Statusi:** Miratuar (2026-12-16). Historiku i verifikimit: ekzekutimi i parë i plotë u ndërpre nga një 401 në testin e konkurrencës së lëshimit (kohëzgjatja e raportuar 12 h 38 m; gjumë i makinës ose kërcim i orës është shpjegim i mundshëm, jo shkak i konfirmuar); riekzekutimi i projektit të integrimit: 439/439 në 2 min 19 s. Migrimi `20261216082837_AddQuotationConversion` (verifikuar vetëm me Testcontainers). Detajet: decision log "Quotation conversion and PDF download (T21)".

### Acceptance criteria dhe testet

- [x] PDF shumëfaqësh dhe ë/ç: renderimi i T19 (140 rreshta, fonte Noto të ngulitura, ë/ç) ripërdoret pa ndryshim; PDF-ja e shkarkuar është skedari origjinal (bytes identike).

- [x] Retry nuk krijon porosi/dokument të dyfishtë: 8 kërkesa paralele me të njëjtin çelës → një porosi; retry i mëvonshëm → e njëjta porosi; 6 çelësa të ndryshëm → një porosi; një numër `ORD` dhe një rresht PDF.

- [x] Konvertimi i dytë dhe konvertimi i preventivit nga porosi refuzohen (409 `quotation_already_converted`, `quotation_created_from_order`), edhe pas anulimit të porosisë; preventivi i konvertuar nuk anulohet; gara konvertim/anulim → vetëm njëri sukses.

- [x] PDF download i autorizuar: `Quotations.View` + `Prices.View`; 401/403/404/409; `attachment`, `nosniff`, `no-store`; origjinali mbetet pas anulimit; PDF në pritje → gjenerim on-demand ose 503 `document_pdf_unavailable` me `Retry-After`.

- [x] Test pa internet: gjenerimi dhe shkarkimi nuk përdorin asete të jashtme (testet e T19 për fontet/link-et); verifikimi manual në LAN pa WAN mbetet në T33.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-16): build 0 warnings/0 errors; 857 teste kalojnë (Domain 181, Application 200, Architecture 37, Integration 439; 23 të reja), 0 skipped, integrimi 2 min 19 s. Frontend i pandryshuar (nuk u riekzekutua).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (D011, decision log T20/T21, ADR 0004, README backend, CLAUDE.md).

------------------------------------------------------------------------

## T22 — UI preventivët

**Varësitë:** T17,T20,T21

### Objektivi dhe implementimi

- **Lista dhe format:**
  - Listë, formë direkte dhe "krijo nga porosi".
  - Klient/monedhë/produkte, editim çmimi me permission, total.
- **Veprimet:**
  - Draft/finalizo/anulo, shkarko PDF.
  - Konverto në porosi vetëm për preventiv direkt të lëshuar dhe të pakonvertuar.
- Pa workflow aprovimi.

**Statusi:** Miratuar (2026-12-18). Shtesat e backend-it (pa migrim): `sourceQuotation` {id, number} në `GET /api/orders/{id}` vetëm me `Quotations.View`, dhe `GET /api/quotations/price-preview` (`Quotations.Manage` + `Prices.View`). Detajet dhe vendimet e miratuara: decision log "Quotation UI (T22)" dhe "T22 approval (2026-12-18)". Kriteri E2E mbetet **i hapur** deri në T35: testet Vitest + MSW dhe testet e veçanta të integrimit të backend-it nuk janë test E2E kundër site-ve të vendosura.

### Acceptance criteria dhe testet

- [ ] E2E preventiv me çmim individual dhe manual: **pjesërisht.** Rrjedha e plotë në UI (çmim individual 0, çmim manual 0, pa çmim, lëshim, konvertim, PDF) mbulohet me teste Vitest + MSW. Shtresa e backend-it mbulohet me testet e integrimit të T20/T21/T22. Testi Playwright kundër dy site-ve të vendosura në IIS mbetet në T35 (nuk ka ende infrastrukturë E2E).

- [x] PDF i njëjtë me snapshot: UI shkarkon vetëm skedarin origjinal përmes API-së së autentikuar (Blob, emër i sigurt nga numri, URL e revokuar, pa ruajtje). Identiteti i bytes me origjinalin verifikohet në backend (T21).

- [x] Gabimi i gjenerimit nuk nxit finalizim të dyfishtë: 503 `document_pdf_unavailable` shfaqet si "PDF-ja po përgatitet", jo si dështim i preventivit, dhe rishkarkimi lejohet vetëm pas `Retry-After`, pa polling. Lëshimi dhe konvertimi me rezultat të pasigurt ruajnë çelësin dhe versionin dhe provohen përsëri vetëm me veprim të qartë, me të njëjtin çelës. 401/403 në riprovim nuk e zgjidh përpjekjen.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-17): backend build 0 warnings/0 errors; 859 teste kalojnë (Domain 181, Application 200, Architecture 37, Integration 441; 2 të reja), 0 skipped, integrimi 2 min 16 s, pa dështime 401. Frontend: lint, typecheck, 331/331 teste (25 të reja), build (chunk-u kryesor 1 180,67 kB, 376,88 kB gzip; kufiri 1 200 kB i pandryshuar), `verify:dist`.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it (decision log T22, README backend/frontend, CLAUDE.md).

------------------------------------------------------------------------

## T23 — Faturimi API: individual, i përmbledhur dhe direkt

**Varësitë:** T16,T19

### Objektivi dhe implementimi

- Invoice/InvoiceItem dhe lidhje me Order/OrderItem.
- Draft/Issued/Cancelled.
- **Porositë dhe rreshtat:**
  - Porosi Ready ose Delivered të të njëjtit klient/currency; faturim i plotë i porosisë.
  - Faturim direkt me resolver dhe override të autorizuar.
  - Trashëgo çmimet; rreshtat nga porosia nuk editohen.
- **Lëshimi:**
  - Unique constraint për lidhjet aktive të faturimit dhe transaksion.
  - Lock i porosive dhe rivalidim në lëshim i të dhënave të faturimit dhe eligibility: klient, currency, produkte dhe sasi, snapshot dhe totale, status eligible, lidhje aktive ekzistuese.
  - 409 vetëm nëse ndryshojnë të dhënat e faturimit; ndryshimet jofinanciare (përfshirë Ready → Delivered) nuk e invalidojnë draft-in.
  - Pa infrastrukturë shtesë concurrency; detajet finalizohen këtu.
  - Draft nuk rezervon punimin.
  - Datë lëshimi Europe/Tirane, pa due date.
  - Idempotency.
- **Lidhja me rregullat e porosisë:**
  - Faturimi nuk ndryshon statusin e porosisë.
  - Plotëso rregullat e T16 për porositë me faturë aktive të lëshuar: i vetmi tranzicion i lejuar është Ready → Delivered; Ready → InProgress, Delivered → Ready, anulimi dhe editimi financiar ndalohen.
  - Pas anulimit të faturës zbatohen sërish rregullat normale të porosisë.

**Statusi:** Miratuar (2026-12-18), me kushtin që anulimi real dhe lirimi i porosive të verifikohen në T24 (u verifikuan në T24, shih më poshtë). Migrimi `20261218062709_AddInvoices` (verifikuar vetëm me Testcontainers). Pa ndryshime në UI (vetëm etiketat e lejeve të preventivëve në `sq.json`, korrigjim terminologjie i T22). Detajet dhe vendimet e miratuara: decision log "Invoices (T23)". Historiku i verifikimit: një ekzekutim i fokusuar dha 401 pas 2 h 56 m, njëkohësisht me Modern Standby të Windows-it 18:08:55–21:06:22 (skadimi i sesionit është shpjegim i besueshëm); riekzekutimi 22/22 në 23 s.

### Acceptance criteria dhe testet

- [x] Dy kërkesa konkurruese nuk faturojnë dy herë: lock i porosive (sipas id) + indeksi unik i pjesshëm `IX_invoice_orders_OrderId_active`; teste: 8 kërkesa me të njëjtin çelës, 6 me çelësa të ndryshëm, dy fatura të përmbledhura që mbivendosen, dy draft-e për një porosi.
- [x] Klient/currency të përzier dhe porosi Pending/InProgress/Cancelled refuzohen (409 `invoice_orders_mismatch` / `invoice_order_not_eligible`), në krijim dhe në lëshim.
- [x] Retry idempotent (`Idempotency-Key` UUID, replay me të njëjtin përdorues dhe kërkesë; përndryshe 409 `idempotency_key_reused`).
- [x] Faturë e lëshuar immutable (409 `invoice_not_editable`; kontrolle DB për numrin, PDF-në, totalet).
- [x] Integration tests: porosia me faturë aktive lejon vetëm Ready → Delivered dhe refuzon Ready → InProgress, rihapjen, anulimin dhe editimin financiar (409 `order_invoiced`); pas anulimit të faturës rregullat normale rikthehen — në T23 me anulim të simuluar me SQL (verifikim paraprak); në T24 testet përdorin anulimin real përmes API-së (`POST /api/invoices/{id}/cancel`).
- [x] Ndryshim i të dhënave të faturimit pas draft-it jep 409 `invoice_billing_data_changed`; Ready → Delivered ose ndryshim jofinanciar (detaje, caktime, dhëmbë/ngjyrë, rend rreshtash, rework i kthyer) nuk e bllokon lëshimin.
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-18): backend build 0 warnings/0 errors; 911/911 teste (Domain 193, Application 219, Architecture 37, Integration 462), 0 skipped, integrimi 3 min 58 s. Frontend: lint, typecheck, 331/331, build (chunk-u kryesor 1 180,70 kB), `verify:dist`. Incidentet e mjedisit (standby i makinës, një test frontend-i i paqëndrueshëm pas zgjimit) janë dokumentuar në raport.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

### Diagram

``` mermaid
flowchart LR
 A[Porosi A] --> D[Faturë]
 B[Porosi B] --> D
 C[Porosi C] --> D
 D --> E[PDF jofiskal]
```

------------------------------------------------------------------------

## T24 — Fatura PDF dhe anulimet

**Varësitë:** T23,T19

### Objektivi dhe implementimi

- **PDF:**
  - PDF me snapshot, numër, rreshta, referenca porosish, referencë pacienti sipas cilësimit dhe të dhëna bankare opsionale.
  - Shënim i qartë Dokument jofiskal.
- **Anulimi:**
  - Anulim me Invoices.Cancel, arsye dhe audit.
  - Ndalo anulim me pagesa aktive derisa të kthehen me reversal.
  - Liro lidhjet e faturimit atomikisht pas anulimit.
  - Korrigjimi bëhet me faturë të re me numër të ri; pa credit note.
- Ruaj PDF origjinal.

**Statusi:** Miratuar (2026-12-18), përfshirë katër vendimet e raportit (kodi `invoice_not_issued`, anulimi pa `Prices.View`, lidhjet e draft-it të anuluar mbeten si histori `Cancelled`, fushat e auditimit `releasedOrderCount` dhe `orderNumbers`). Mbrojtja e anulimit me pagesa aktive mbetet e detyrueshme në T26. Pa migrim. Endpoint-et: `POST /api/invoices/{id}/cancel` (`Invoices.Cancel`) dhe `GET /api/invoices/{id}/pdf` (`Invoices.View` + `Prices.View`). Detajet: decision log "Invoice cancellation and PDF download (T24)".

### Acceptance criteria dhe testet

- [x] Teste për PDF, anulim, rifaturim të kontrolluar, retry dhe konkurrencë: anulim draft-i dhe fature të lëshuar (direkte, një porosi, e përmbledhur), lirim atomik i lidhjeve (përfshirë rollback të detyruar), rikthim i rregullave të porosisë me endpoint-et reale, rifaturim me numër të ri, anulime konkurruese, anulim kundër lëshimit, kundër lëshimit të faturës që mbivendoset dhe kundër rework-ut; shkarkim PDF, 503 + `Retry-After`, gjenerim sipas kërkesës pas anulimit.
- [x] **Ndalo anulim me pagesa aktive derisa të kthehen me reversal:** i shtyrë nga T24, implementuar dhe verifikuar në T26 (2026-12-19): 409 `invoice_has_active_payments` nën lock-un e faturës, plus kontroll në databazë; teste me pagesë, reversal dhe gara pagesë/anulim.
- [x] Dokumenti i anuluar mbetet në histori (numri, data, rreshtat, totalet, PDF-ja origjinale byte për byte, lidhjet me porositë si histori).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-18): backend 926/926 (Domain 194, Application 223, Architecture 37, Integration 472), 0 skipped, build 0/0, integrimi 7 min 31 s. Frontend: lint, typecheck, 331/331 (pas një riekzekutimi: testi ekzistues i T22 "shows the source quotation on order details…" dështoi njëherë nën ngarkesë), build (chunk-u kryesor 1 180,72 kB), `verify:dist`.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T25 — UI faturimi

**Varësitë:** T22,T23,T24

### Objektivi dhe implementimi

- Listë faturash, formë direkte, nga një porosi ose përzgjedhje shumë porosish.
- Filtro vetëm eligible (Ready/Delivered, të pafaturuara), klient/currency.
- Preview total, finalizim, PDF dhe anulim.
- Trajto konfliktin 409.

**Statusi:** Miratuar (2026-12-19), përfshirë të pesë grupet e vendimeve të raportit (shtesat e kontratës së backend-it, ndryshimet e përbashkëta të frontend-it, totali paraprak në klient, ndryshimet e testeve ekzistuese, etiketat shqipe). Rezultatet e pranuara: backend 928/928, frontend 359/359, chunk-u kryesor 1 191,65 kB. E2E i vendosur mbetet në T35; optimizimi i bundle-it, nëse duhet, shtyhet në T27. Pa migrim, pa leje ose status të ri, pa varësi të reja. Shtesat e backend-it: `invoiced` në çdo përgjigje porosie, `activeInvoice {id, number}` në `GET /api/orders/{id}` vetëm me `Invoices.View`, dhe `GET /api/invoices/price-preview` (`Invoices.Create` + `Prices.View`). Detajet: decision log "Invoice UI (T25)".

### Acceptance criteria dhe testet

- [ ] **E2E faturë individuale, e përmbledhur dhe direkte: E2E i vendosur shtyhet në T35.** Rrjedhat janë mbuluar me teste Vitest + MSW (krijim nga një porosi, nga disa porosi me përzgjedhje nëpër faqe, direkt, lëshim, anulim, PDF) dhe me teste integrimi në backend; këto nuk janë E2E kundër dy site-ve të vendosura.
- [x] Dokument jofiskal: shënimi në listë dhe në detajet e faturës; PDF-ja mbetet ajo e T19/T24.
- [x] Double click nuk dyfishon: krijimi i draftit (pa çelës, kërkesë e dytë e injoruar gjatë pritjes, pa riprovim automatik) dhe lëshimi (një `Idempotency-Key` për përpjekje, riprovim vetëm i qartë me të njëjtin çelës), të testuara.
- [x] Pa përzierje monedhash: porosia e parë e zgjedhur fikson klientin dhe monedhën si filtra në server; totali paraprak vetëm në një monedhë; backend-i e kontrollon sërish (`invoice_orders_mismatch`).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-19): backend 928/928 (Domain 194, Application 223, Architecture 37, Integration 474), 0 skipped, build 0/0, integrimi 4 min 42 s, TRX në `.tmp/t25-trx-2`. Ekzekutimi i parë kishte 3 dështime në teste ekzistuese të faturave që krahasonin JSON-in e plotë të porosisë (fusha e re e derivuar `invoiced`); u korrigjuan duke krahasuar të gjitha fushat e ruajtura dhe duke verifikuar veçmas gjendjen e faturimit. Frontend: lint, typecheck, 359/359, build (chunk-u kryesor 1 191,65 kB < 1 200 kB), `verify:dist`.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T26 — Pagesat dhe detyrimet API

**Varësitë:** T24

### Objektivi dhe implementimi

- Payment/PaymentAllocation.
- **Rregullat e pagesës:**
  - Pagesa e pjesshme ose e plotë, për një ose disa fatura të të njëjtit klient dhe monedhë.
  - Metodat Cash/BankTransfer/Other; datë pagese që mund të jetë në të kaluarën.
  - Amount pozitiv, alokimi nuk tejkalon detyrimin.
- Korrigjim me reversal (Payments.Reverse, arsye, audit), jo delete.
- Transaksion, concurrency dhe idempotency për regjistrimin.
- Status pagese i derivuar.
- Pa FX, parapagime, mbipagesa ose kredi klienti.

**Statusi:** Miratuar (2026-12-19), përfshirë skemën, rregullat e biznesit, lejet, auditimin dhe ndryshimet e testeve të raportuara. Rezultatet e pranuara: backend 974/974, frontend 359/359 (pas ndërprerjes së dokumentuar nga Modern Standby). Migrimi `20261219084018_AddPayments` (verifikuar vetëm me Testcontainers). Pa leje të reja, pa UI (T27). Endpoint-et: `GET /api/payments`, `GET /api/payments/{id}`, `GET /api/payments/outstanding-invoices`, `GET /api/payments/balances`, `POST /api/payments` (`Idempotency-Key`), `POST /api/payments/{id}/reverse`; gjendja e derivuar e pagesës në `GET /api/invoices[/{id}]`. Mbrojtja e anulimit nga T24 është plotësuar. Detajet: decision log "Payments (T26)".

### Acceptance criteria dhe testet

- [x] Teste për pagesë të pjesshme, shumë fatura, overpayment, anulim, retry, konkurrencë dhe ndarje ALL/EUR: pagesë e pjesshme dhe e plotë me status të derivuar; një pagesë për disa fatura (atomike); mbipagesë (edhe me një lek); klient/monedhë të ndryshme, draft dhe faturë e anuluar; anulim i refuzuar me pagesa aktive dhe i lejuar pas reversal-it; retry me të njëjtin çelës, çelës i ripërdorur, pesë kërkesa identike njëkohësisht; pagesa konkurruese në një faturë; pagesë/reversal kundër anulimit; rollback i detyruar; bilance ALL/EUR të ndara; mbrojtjet e databazës; leje (403) dhe fshehja e shumave pa `Prices.View`, edhe në audit.
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-19): backend 974/974 (Domain 205, Application 248, Architecture 37, Integration 484), 0 skipped, build 0/0, integrimi 3 min 13 s, TRX në `.tmp/t26-trx`. Ekzekutimi i parë i fokusuar kishte 3 dështime në teste ekzistuese të faturave që krahasonin përgjigjen e mutacionit me `GET` (fusha e re e derivuar `payment`); u korrigjuan duke krahasuar të gjitha fushat e ruajtura dhe duke verifikuar veçmas statusin e pagesës. Frontend (pa ndryshime kodi): lint, typecheck, build (chunk-u kryesor 1 191,65 kB), `verify:dist`; `npm test` 359/359 (26 skedarë) në ekzekutimin e dytë. Ekzekutimi i parë kishte 11 dështime nga 359, të shkaktuara nga një Modern Standby 22-minutësh (një test në ekzekutim për çdo skedar, rreth 1 300 s secili); u ripërsëritën vetëm testet.
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

### Diagram

``` mermaid
erDiagram
 PAYMENT ||--o{ PAYMENT_ALLOCATION : distributes
 INVOICE ||--o{ PAYMENT_ALLOCATION : receives
```

------------------------------------------------------------------------

## T27 — UI pagesat dhe kartela financiare

**Varësitë:** T25,T26,T11

### Objektivi dhe implementimi

- Regjistro pagesë, alokim, histori dhe reversal me permission.
- Kartelë klienti me faturuar/paguar/detyrim veçmas ALL/EUR.
- Lista faturash të papaguara.
- Status i derivuar.

**Statusi:** Miratuar (2026-12-19), përfshirë të shtatë vendimet e raportit. Rezultatet e pranuara: backend 974/974 (nga T26), frontend 384/384, chunk-u kryesor 1 193,69 kB. Pas miratimit (para T28): detajet e faturës ringarkohen automatikisht pas lëshimit të suksesshëm (gjendja e pagesës shfaqet pa ringarkim manual), testet ekzistuese të klientëve kanë handler për `GET /api/payments/balances` (pa kërkesa MSW të patrajtuara) dhe CLAUDE.md sqaron llogaritjet e sakta të input-it në UI. Vetëm frontend: pa ndryshim backend-i, pa migrim, pa leje ose varësi të reja. Faqet `/payments` (lista dhe "Faturat e papaguara"), `/payments/new` (regjistrim me alokime nëpër faqe, "Paguaj plotësisht", shuma e pagesës = totali i alokimeve), `/payments/:paymentId` (detaje dhe kthim me arsye dhe version); karta "Pagesa e faturës" te detajet e faturës, kolona "Pagesa" te lista e faturave, "Kartela financiare" te klienti (ALL dhe EUR veçmas). Tekstet e pagesave janë në skedarin më vete `sq.payments.json`, i ngarkuar me chunk-un e pagesave. Detajet: decision log "Payments UI (T27)".

### Acceptance criteria dhe testet

- [ ] **E2E pagesë e pjesshme dhe e plotë: E2E i vendosur shtyhet në T35.** Rrjedhat janë mbuluar me teste Vitest + MSW (pagesë e pjesshme dhe e plotë, alokime nëpër faqe, rezultat i pasigurt me riprovim me të njëjtin çelës, mbipagesë konkurruese, kthim), dhe me testet e integrimit të T26 në backend; këto nuk janë E2E kundër dy site-ve të vendosura.
- [x] Totalet përputhen me API: çdo shumë e shfaqur (totali, paguar, detyrimi, bilancet) vjen nga API; shuma e pagesës është shuma e saktë e alokimeve të shkruara (njësi të vogla, pa float), dërgohet si e tillë dhe backend-i e kontrollon sërish.
- [x] Asnjë total i përzier ALL/EUR: pagesa fikson një monedhë nga fatura e parë (filtër në server); kartela financiare tregon ALL dhe EUR në seksione të ndara, pa total të përbashkët (testuar).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-19): frontend lint, typecheck, 384/384 (27 skedarë), build (chunk-u kryesor 1 193,69 kB < 1 200 kB), `verify:dist`. Backend i pandryshuar (nuk u riekzekutua; 974/974 në T26).
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T28 — Materialet dhe furnitorët API

**Varësitë:** T07,T09

### Objektivi dhe implementimi

- Material/MaterialCategory/Supplier, code unik, njësi, minimum, aktiv, kosto opsionale me currency (e mbrojtur me Materials.ViewCost).
- MaterialBatch me lot/skadencë kur materiali ka gjurmim batch-i.
- Mos fshi me histori.

**Statusi:** Miratuar (2026-12-19), përfshirë të gjashtë grupet e vendimeve të raportuara dhe korrigjimet e përfunduara të T27. Rezultatet e pranuara: backend 1 047/1 047, frontend 385/385. Migrimi `20261219214052_AddMaterials` (skema `inventory`: `material_categories`, `suppliers`, `materials`, `material_batches`; verifikuar vetëm me Testcontainers). Pa leje të reja (`Materials.View`, `Materials.Manage`, `Materials.ViewCost`), pa UI (T30), pa stok ose lëvizje (T29). Endpoint-et: `/api/material-categories`, `/api/suppliers`, `/api/materials`, `PUT /api/materials/{id}/cost` (`Materials.Manage` + `Materials.ViewCost`), `/api/materials/{materialId}/batches`. Çdo material ka `quantityDecimals` (0–3, sipas njësisë) dhe minimum opsional `numeric(18,3)`. Detajet: decision log "Materials and suppliers (T28)".

### Acceptance criteria dhe testet

- [x] CRUD dhe validim: kategori, furnitorë, materiale dhe batch-e me krijim, ndryshim (me `version`), çaktivizim dhe fshirje vetëm pa histori; kode/emra/lote unikë; minimumi sipas decimaleve të njësisë; kufizime në databazë; 403 pa leje.
- [x] Kosto e mbrojtur: `cost` mungon në çdo përgjigje pa `Materials.ViewCost`; ndryshohet vetëm me `Materials.Manage` + `Materials.ViewCost`; `material.cost_updated` fshihet në audit pa `Materials.ViewCost` (edhe me `Audit.View` + `Prices.View`); veprimet e tjera të materialit nuk përmbajnë kosto.
- [x] Lot/skadencë të ruajtura: batch-e vetëm për materiale me gjurmim, lot unik për material, skadencë opsionale (`date`); gjurmimi nuk çaktivizohet kur ka batch-e (testuar edhe me kërkesa konkurruese).
- [x] Pa BOM: asnjë lidhje me produkte ose porosi, asnjë kolonë stoku; vetëm katër tabelat (testuar).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-19): backend build 0/0, 1 047/1 047 (Domain 224, Application 284, Architecture 37, Integration 502), 0 skipped; `has-pending-model-changes` pa ndryshime. Frontend i pandryshuar në T28 (pas ndjekjeve të T27: 385/385, chunk-u kryesor 1 193,69 kB).
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T29 — Inventari dhe lëvizjet API

**Varësitë:** T28,T15

### Objektivi dhe implementimi

- StockIn/StockOut/Adjustment, sasi decimal deri 3 shifra sipas njësisë, lot kur kërkohet, lidhje opsionale porosie.
- Ledger i pandryshueshëm, korrigjim me lëvizje të re.
- Mos lejo stok negativ, as total as për batch.
- Transaksion/concurrency/idempotency.
- Minimum stock.
- Lexim me Inventory.View, veprime me Inventory.Manage.
- Pa konsum automatik dhe pa vlerësim stoku.

**Statusi:** Miratuar (2026-12-19), përfshirë të dhjetë vendimet e raportuara, trigger-at e databazës dhe ndryshimet e testeve. Rezultatet e pranuara: backend 1 106/1 106, frontend 385/385. Migrimi `20261219221030_AddInventoryMovements` (tabela `inventory.inventory_movements`, çelësi alternativ `AK_material_batches_Id_MaterialId`, trigger-a SQL për pandryshueshmërinë e ledger-it, stokun jo-negativ, gjurmimin e batch-it, decimalet dhe ndryshimet e materialit; verifikuar vetëm me Testcontainers). Pa leje të reja (`Inventory.View`, `Inventory.Manage`), pa UI (T30). Endpoint-et: `GET/POST /api/inventory/movements`, `GET /api/inventory/movements/{id}`, `GET /api/inventory/stock`, `GET /api/inventory/stock/{materialId}`. Stoku nuk ruhet: është shuma e lëvizjeve (dalja ruhet negative). Detajet: decision log "Inventory movements (T29)".

### Acceptance criteria dhe testet

- [x] Teste për hyrje/dalje/korrigjim, stok negativ (material dhe batch), dy dalje konkurruese (material dhe batch), lot (i detyrueshëm, i materialit tjetër, joaktiv), retry (i njëjti çelës, çelës i ripërdorur, 5 kërkesa identike njëkohësisht), rollback pa konsumuar çelësin, dhe audit.
- [x] Gjendja përputhet me ledger: stoku i materialit dhe i çdo batch-i llogaritet nga lëvizjet; trigger-at e databazës refuzojnë stok negativ, ndryshim/fshirje të lëvizjeve dhe ndryshime të materialit që bien ndesh me historinë (testuar edhe me SQL direkt).
- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-19): backend build 0/0, 1 106/1 106 (Domain 256, Application 299, Architecture 37, Integration 514), 0 skipped; `has-pending-model-changes` pa ndryshime. Frontend i pandryshuar (385/385 nga T28).
- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

### Diagram

``` mermaid
flowchart LR
 A[StockIn] --> D[Ledger]
 B[StockOut] --> D
 C[Adjustment] --> D
 D --> E[Gjendja aktuale]
```

------------------------------------------------------------------------

## T30 — UI materialet dhe inventari

**Varësitë:** T28,T29,T08

### Objektivi dhe implementimi

- Lista materiale, furnitorë, gjendje, minimum, lot/skadencë.
- Formë hyrje/dalje/korrigjim me arsye.
- Histori dhe filtra.
- Pa urdhra blerjeje apo konsum automatik.

**Statusi:** Miratuar (2026-12-20), përfshirë të dhjetë vendimet e raportuara. Rezultatet e pranuara: backend 1 106/1 106 (T29), frontend 404/404, main chunk 1 198,95 kB. Korrigjimet e kërkuara me miratimin u bënë para T31: përkthimet e auditimit në `sq.audit.json` (ngarkohen me faqen e auditimit), kërkim furnitorësh në server (pa kufirin 100) dhe filtri `excludeCancelled` për zgjedhjen e porosisë (pa fshehje në shfletues). Vetëm frontend në T30: pa ndryshim backend-i, pa migrim, pa leje të reja dhe pa varësi të reja. Menuja "Inventari" me katër seksione (Gjendja, Lëvizjet, Materialet, Furnitorët), secili me lejen e vet. Formë e thjeshtë lëvizjeje me saktësi sasie sipas shifrave dhjetore të materialit, me dërgim idempotent (`useIdempotentSubmission`). Nën minimum dhe lotet e skaduara vetëm shënohen (pa njoftime, pa bllokim). Historiku vetëm për lexim. Etiketat e auditimit për pagesat, materialet, furnitorët, lotet dhe lëvizjet. Lëvizjet me datë të kaluar kontrollohen ndaj gjendjes aktuale, jo ndaj gjendjes së rindërtuar në atë datë. Detajet: decision log "Inventory UI (T30)".

### Acceptance criteria dhe testet

- [ ] E2E lëvizje dhe stok i pamjaftueshëm. Testet Vitest (API e simuluar me MSW) mbulojnë regjistrimin, `insufficient_stock` me gjendjen e rifreskuar dhe riprovimin me të njëjtin çelës. E2E Playwright kundrejt dy site-ve të vendosura mbetet për T35.

- [x] Permissions respektohen: menuja, seksionet, rrugët dhe veprimet sipas `Inventory.View`/`Inventory.Manage`/`Materials.View`/`Materials.Manage`/`Materials.ViewCost`; kosto nuk kërkohet dhe nuk shfaqet pa `Materials.ViewCost` (testuar).

- [x] Gjendja rifreskohet pas veprimit: çdo përpjekje regjistrimi zhvlerëson pyetjet `inventory`; pas suksesit hapet gjendja e materialit me vlerën e re (testuar).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20): frontend lint, typecheck, 404/404 (28 skedarë), build (main chunk 1 198,95 kB < 1 200 kB), `verify:dist`. Backend i pandryshuar (1 106/1 106 nga T29).

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T31 — Dashboard dhe raporte bazë

**Varësitë:** T17,T27,T30

### Objektivi dhe implementimi

- API dhe UI për porosi aktive, dorëzime sot, vonesa, gati, faturuar/arkëtuar/detyrime sipas currency.
- Listë afatesh dhe quick actions.
- Përjashto të anuluarat.
- Data Europe/Tirane.
- Permission për financat.

**Statusi:** Miratuar (2026-12-20), përfshirë të tetë vendimet e raportuara dhe tre korrigjimet e T30. Rezultatet e pranuara: backend 1 120/1 120, frontend 414/414, main chunk 1 192,50 kB. Kërkesë me miratimin: etiketa "Me afat sot" nuk duhet të nënkuptojë dorëzime të kryera; u plotësua në T32 me shënimin "Porosi të hapura me afat dorëzimi sot; jo dorëzime të kryera". `GET /api/dashboard` (`Dashboard.View`) llogarit çdo herë në databazë, pa ruajtje, cache apo punë në sfond: porosi aktive, me afat sot, me vonesë, gati dhe listën e afateve (7 ditë, deri në 10 rreshta) me `Orders.View`; faturuar dhe arkëtuar këtë muaj dhe detyrimet, veç e veç për ALL dhe EUR, vetëm me `Invoices.View`/`Payments.View` bashkë me `Prices.View`. Të anuluarat (porosi, fatura) dhe pagesat e kthyera përjashtohen. Datat sipas Europe/Tirane. UI: faqja kryesore `/` tregon panelin për përdoruesit me `Dashboard.View` (chunk i veçantë me `sq.dashboard.json`), me lidhje të shpejta sipas lejeve; pa grafikë. Pa leje të reja, pa migrim, pa varësi. Detajet: decision log "Dashboard (T31)".

### Acceptance criteria dhe testet

- [x] Teste me data kufitare, pagesa dhe anulime: mesnata dhe fillimi i muajit sipas Europe/Tirane me orë të kontrolluar, pagesë e muajit të kaluar, pagesë e kthyer, faturë e anuluar dhe draft, porosi e anuluar dhe e dorëzuar (testuar në PostgreSQL me Testcontainers).

- [x] User pa financa nuk merr KPI financiare: seksioni financiar mungon pa `Prices.View` dhe pa lejen e faturave/pagesave, dhe nuk llogaritet fare (testuar në API dhe UI).

- [x] Pa grafikë të panevojshëm: vetëm shifra, një tabelë afatesh dhe një tabelë sipas monedhës.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20): backend build 0/0, 1 120/1 120 (Domain 256, Application 307, Architecture 37, Integration 520), 0 skipped; frontend lint, typecheck, 414/414 (29 skedarë), build (main chunk 1 192,50 kB < 1 200 kB), `verify:dist`. E2E e panelit mbetet për T35.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T32 — Hardening i sigurisë dhe auditimit

**Varësitë:** T18,T22,T25,T27,T30,T31

### Objektivi dhe implementimi

- **Rishikimi i aplikacionit:**
  - Permission matrix, IDOR, CSRF, XSS, rate limits, upload, session revocation, resolvim permissions për kërkesë, log redaction.
  - Rishikim CORS (vetëm origjina eksplicite, pa wildcard me credentials) dhe atributeve të cookie-ve.
  - Audit për role, çmime, dokumente, rihapje porosish, pagesa/reversale dhe stok.
- **Hardening i IIS dhe serverit:**
  - Hardening IIS për të dy site-t: heq header-at Server/X-Powered-By, request filtering, TLS 1.2+, HSTS.
  - Content-Security-Policy në frontend me `connect-src` vetëm për origjinën e API-së.
  - Rishikim i NTFS ACL, firewall-it, aksesit të DB vetëm në localhost dhe ACL të skedarit të sekreteve.
- **Të dhënat e pacientit:** minimizim të dhënash pacienti dhe procedurë manuale anonimizimi/retention sipas D002.

**Statusi:** Miratuar (2026-12-20), me të gjashtë vendimet e raportuara; rate limit sipas IP-së për login nuk kërkohet për MVP-në vetëm në LAN. Rezultatet e pranuara: backend 1 132, frontend 417, main chunk 1 192,50 kB. Rrotullimi i kredencialit të ekspozuar në historikun e Git mbetet veprim manual i hapur dhe bllokues për release në prodhim. Implementuar (2026-12-20). Rishikim i plotë i aplikacionit; detajet dhe gjetjet sipas rëndësisë: decision log "Security hardening (T32)". Ndryshimet: header-a sigurie në çdo përgjigje të API-së (nosniff, pa framing, pa referrer, CSP që ndalon gjithçka, `no-store`, HSTS 30 ditë jashtë Development); `web.config` i të dy site-ve pa header-at Server/X-Powered-By; site-i i frontend-it vetëm GET/HEAD, me CSP (`connect-src` vetëm për origjinën e API-së) dhe header-a sigurie; `System.Security.Cryptography.Pkcs` (transitive nga PDFsharp) nga 8.0.1 në 8.0.2 për CVE-2026-84008 dhe CVE-2026-70162 (kodi i prekur nuk përdoret); test regresioni për trigger-at dhe constraint-et raw SQL; procedura manuale për referencën e pacientit (`docs/runbooks/patient-reference-minimization.md`). Pa migrim, pa leje të reja, pa varësi të reja. Hardening-u i serverit (TLS, NTFS, firewall, PostgreSQL, vendosja e `connect-src`) kontrollohet në T33. Rrotullimi i fjalëkalimit të ekspozuar në historikun e Git mbetet i hapur deri në konfirmimin e përdoruesit.

### Acceptance criteria dhe testet

- [x] Teste negative për çdo grup API: çdo grup ka teste 403 dhe teste fshehjeje çmimesh/kostosh nga detyrat T06–T31; T32 shtoi testet e header-ave të sigurisë, të `web.config` dhe të mbrojtjeve të databazës.

- [x] Asnjë endpoint financiar i pambrojtur: çdo veprim deklaron leje (deny by default, `AuthorizationPolicyTests`); shumat, PDF-të, bilancet dhe krijimi kërkojnë edhe `Prices.View`.

- [x] Audit i plotë: role, çmime, dokumente, rihapje porosish, pagesa/reversale dhe stok (plus përdorues, cilësime, klientë, katalog, bashkëngjitje, materiale); vlerat e çmimeve dhe kostove të mbrojtura.

- [x] Dokumento rreziqet e mbetura: decision log "Security hardening (T32)" (rreziqet teorike, rrotullimi i kredencialeve, kontrollet për T33).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20): backend build 0/0, 1 132/1 132 (Domain 256, Application 307, Architecture 39, Integration 530), 0 skipped; frontend lint, typecheck, 417/417 (29 skedarë), build (main chunk 1 192,50 kB), `verify:dist`; `npm audit` 0, NuGet pa paketa të cenueshme pas pin-it. E2E mbetet për T35.

- [x] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it.

------------------------------------------------------------------------

## T33 — Deployment lokal në Windows/IIS dhe HTTPS

**Varësitë:** T32

### Objektivi dhe implementimi

- Vendos edicionin e Windows dhe hardware-in e serverit.
- **`Install-DentalLab.ps1`:**
  - IIS features (përfshirë Application Initialization), IIS URL Rewrite Module, kontroll i ASP.NET Core .NET 9 Hosting Bundle (patch-i i fundit 9.0.x).
  - **Dy site IIS dhe dy app pools:**
    - backend `DentalLabApi`: in-process, No Managed Code, ApplicationPoolIdentity, një worker, AlwaysRunning/preload, pa recycle periodik;
    - frontend `DentalLabWeb`: static files, No Managed Code, pa akses në data root.
  - HTTPS bindings me host header dhe SNI për të dy hostname-t; DNS ose hosts për të dy.
  - CORS i konfiguruar me origjinën e frontend-it; `config.json` i frontend-it me URL-në e API-së.
  - Direktori të ndara për backend, frontend dhe data root, me NTFS least privilege.
  - Firewall: 443 vetëm nga LAN.
  - PostgreSQL Windows Service vetëm në localhost, me përdoruesin e aplikacionit `dentallab` (jo superuser) dhe databazën që zotëron (`init-database.sql`).
- **HTTPS:** procedurë CA private (root key offline), një certifikatë me SAN për të dy hostname-t, instalim i root te klientët, rinovim i certifikatës, verifikim në pajisjet e laboratorit.
- **`Deploy-DentalLabApi.ps1` (backend):**
  - Hapat:
    1. Ndalo app pool dhe konfirmo ndalimin e shkrimeve.
    2. `pg_dump` para deployment-it dhe validim paraprak me `pg_restore --list`.
    3. Migrim eksplicit me bundle.
    4. Kopjim i paketës së backend-it në direktorinë e API-së.
    5. Start.
    6. Kontroll `/health/ready`.
  - Ndalo dhe raporto në çdo gabim.
  - Pa rollback automatik, pa reverse migrimesh, pa restore automatik të DB.
  - Nëse përdoret `robocopy /MIR`: vetëm në direktorinë përkatëse të aplikacionit, validim i path-eve, kurrë mbi data persistente, exit code ≥ 8 = gabim.
- **`Deploy-DentalLabWeb.ps1` (frontend):**
  - Hapat: ndalo site-in, kopjo paketën, kopjo `config.json` nga data root, starto, kontrollo `/`, `/config.json` dhe një deep link.
  - Pa backup DB dhe pa migrime.
  - Ndalo dhe raporto në çdo gabim; pa rollback automatik.
- Ruaj paketën aktuale dhe të mëparshme për secilin aplikacion dhe backup-in para deployment-it të backend-it.
- **Release notes:** tregojnë nëse lejohet rollback vetëm i aplikacionit dhe versionin e përputhshëm të aplikacionit tjetër.
- **Ndryshimet e API-së:**
  - Ndryshimet backward-compatible mund të deploy-ohen në mënyrë të pavarur.
  - Ndryshimet thyese kërkojnë deployment të koordinuar të të dy aplikacioneve në një dritare mirëmbajtjeje (backend → frontend; rollback manual frontend → backend).
  - Pa versionim të detyrueshëm të API-së dhe pa infrastrukturë përputhshmërie.
- **Dokumentimi:** instalimi, rollback-u manual i frontend-it, rollback-u manual i backend-it dhe rikuperimi manual i DB.
- Pa Docker, Compose, Linux ose Nginx.
- **Verifikimi i transferuar nga T06** (vendim planifikimi i miratuar, 2026-12-04): smoke test-i i plotë i autentikimit cross-origin mbi dy site-t IIS, sipas `docs/runbooks/t06-windows-verification.md` (Pjesa B, kontrollet 1–21), mbi instalimin real të këtij task-u.

**Statusi:** Në pritje të verifikimit manual. Implementimi dhe verifikimi i automatizuar u miratuan më 2026-12-20 (55 kontrolle deployment-i, 11 kontrolle paketash, 17 kontrolle DB/runtime), së bashku me vendimet e raportuara dhe katër amendamente, të implementuara gjatë T34: rikuperimi i DB me rikrijim + restore (ADR 0005, me konfirmim, validim të target-it, verifikim të backup-it dhe ruajtje të pronësisë); rregullat ekzistuese të firewall-it IIS nuk çaktivizohen automatikisht (zbulohen dhe kërkojnë `-DisableConflictingFirewallRules`); password-et e DB gjenerohen rastësisht (≥ 32 karaktere të mbështetura); `AllowedHosts` në prodhim = hostname i API-së. Edicioni i Windows: Windows Server 2022/2025 Standard (i miratuar). Rrotullimi i kredencialeve mbetet blocker për release në prodhim.

Përgatitja (2026-12-20): skriptet në `deploy/windows/` (instalim i përsëritshëm me `-PreflightOnly`, deployment i veçantë backend/frontend, administratori i parë, paketimi), runbook-et `docs/runbooks/t33-installation.md`, `t33-deployment-and-rollback.md`, `t33-verification-checklist.md`. Verifikimi i automatizuar u krye pa ndryshuar makinën (pa IIS, certifikata, firewall ose PostgreSQL native); kontrollet manuale nuk janë ekzekutuar ende. Edicioni i Windows dhe hardware-i mbeten vendim i hapur. Detajet dhe vendimet për miratim: decision log "IIS deployment (T33)".

### Acceptance criteria dhe testet

- [ ] Instalim nga zero në makinë/VM test Windows.

- [ ] Restart/reboot ruan të dhënat dhe të dy site-t nisen automatikisht.

- [ ] Pajisje të ndryshme në LAN lidhen me të dy hostname-t pa paralajmërime certifikate dhe hyjnë me sukses.

- [ ] Pa internet runtime funksionon; porti 5432 nuk arrihet nga LAN.

- [ ] Deploy me hap të dështuar ndalon dhe raporton pa ndryshime të tjera automatike.

- [ ] Deployment i pavarur i frontend-it dhe i backend-it; rollback manual i frontend-it, rollback manual i backend-it dhe rikuperimi manual i DB provohen një herë në VM test.

- [ ] **Smoke test IIS i transferuar nga T06** (i detyrueshëm; `docs/runbooks/t06-windows-verification.md`, Pjesa B), me rezultatin real të raportuar për çdo kontroll:
  - dy site IIS të pavarura (frontend static + API), app pools të veçanta, HTTPS me hostname same-site dhe pa paralajmërime certifikate;
  - frontend-i niset me `config.json` në runtime; deep link-et e SPA hapen përmes URL Rewrite, ndërsa skedarët që mungojnë mbeten 404; cache: `config.json` `no-store`, `index.html` `no-cache`, `/assets` immutable;
  - autentikim cross-origin me credentials: `me` para login-it kthen 401 pa redirect; login pa token antiforgery refuzohet (400); password i gabuar kthen 401 `invalid_credentials`; login-i i suksesshëm kthen 200; token-i anonim refuzohet pas login-it;
  - cookie-t `__Host-DentalLab.Auth` dhe `__Host-DentalLab.Antiforgery`: HttpOnly, Secure, SameSite Strict, host-only te API, cookie sesioni; asnjë cookie DentalLab te origjina e frontend-it;
  - sesioni mbetet i vlefshëm pas recycle të app pool-it dhe pas redeploy të backend-it (Data Protection keys në data root);
  - ndryshimi i password-it (204), logout (204) dhe `me` pas logout-it (401);
  - kërkesa nga një origjinë e palejuar bllokohet nga CORS;
  - login dhe `me` funksionojnë me internetin të shkëputur (vetëm LAN/hosts).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20, vetëm verifikimi i automatizuar): `Test-Deployment.ps1` 55/55; paketat `1.0.0-t33.2` u ndërtuan (`dotnet publish`, migration bundle, `npm run build`, `verify:dist`, main chunk 1 192,50 kB); `Test-ReleasePackages.ps1` 11/11; `Test-DatabaseAndRuntime.ps1` 17/17 në container PostgreSQL 17 të përkohshëm (jo në PostgreSQL native). Kodi i backend-it dhe frontend-it nuk ndryshoi. Kontrollet manuale në IIS: `docs/runbooks/t33-verification-checklist.md`, të gjitha **të paekzekutuara**.

- [ ] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Runbook-et dhe dokumentet u përditësuan; mbyllet pas rezultateve manuale dhe vendimeve të miratimit.

------------------------------------------------------------------------

## T34 — Backup, restore dhe operim

**Varësitë:** T33

### Objektivi dhe implementimi

- Vendos destinacionin fizik të backup-it dhe disponueshmërinë e kopjes off-site.
- **Backup automatik (Windows Task Scheduler + PowerShell):**
  - Llogari e dedikuar Windows me privilegje minimale; `pg_dump` me kredencialet e përdoruesit të aplikacionit (`pgpass.conf` i mbrojtur).
  - `pg_dump` i DB, pastaj PDF + attachments + konfigurim + Data Protection keys + backup-et para deployment-it.
  - Kopje e enkriptuar me restic jashtë disk/serverit; retention i miratuar.
  - Backup-i konsiderohet i suksesshëm vetëm nëse të dyja pjesët (DB dhe skedarët) kalojnë.
- **Konsistenca DB/skedarë:**
  - Skedarët shkruhen plotësisht para referencës në DB.
  - Nuk mbishkruhen.
  - Nuk fshihen fizikisht gjatë backup-it.
- **Mirëmbajtje e planifikuar:** `restic check`, pastrim log-esh, kontroll hapësire disku dhe skadence certifikate.
- **Njoftimet:** log në Windows Event Log dhe alert lokal i dukshëm për administratorët.
- Restore në ambient të izoluar Windows.
- Dokumento UPS, RPO/RTO të propozuara (24 h / 4 h).

**Statusi:** Në pritje të verifikimit manual. Implementimi, verifikimi i automatizuar dhe shtatë vendimet e raportuara u miratuan më 2026-12-20. Politika përfundimtare e backup-it (ADR 0005): repository në të njëjtin disk, në disk të veçantë ose në NAS (i njëjti disk lejohet, me rrezikun e dokumentuar, dhe nuk është blocker për release); dump i plotë `pg_dump` çdo natë; snapshot-e restic inkrementale dhe të deduplikuara; retention 7/4/12; kontroll i pjesshëm javor me `forget --prune`; kontroll i plotë `restic check --read-data` çdo tremujor në procedurën e rikuperimit; verifikimi i nënshkrimit zyrtar të checksum-eve të restic para release-it; pastrimi i skedarëve pa referencë vetëm në modalitetin raport (Delete nuk miratohet derisa të verifikohet siguria ndaj publikimit të njëkohshëm të skedarëve nga API); pa WAL archiving, PITR ose infrastrukturë shtesë.

Implementimi (2026-12-20): Skriptet në `deploy/windows/` (backup: DB së pari në snapshot të eksportuar, skedarët së dyti në repository restic të enkriptuar me kopje off-site opsionale; mirëmbajtja javore `check` → `forget --prune` 7/4/12 → `check`; mirëmbajtja ditore: log-e, disk, certifikata, skedarë pa referencë; regjistrimi i llogarisë `svc-dentallab-ops` dhe i task-eve; restore në dosje të re; rikrijimi dhe restore i DB; verifikimi i restore-it). Alert për administratorët: `GET /api/settings/operations-status` (`Settings.Manage`) dhe njoftim në UI. Runbook-et `docs/runbooks/t34-backup-and-restore.md` dhe `t34-verification-checklist.md`. Pa migrim, pa permission të ri, pa dependency të re NuGet/npm; mjet i ri në server: restic 0.20.0 (BSD-2-Clause). Asnjë ndryshim në IIS, PostgreSQL native, Task Scheduler, kredenciale ose Windows. Destinacioni fizik i backup-it dhe kopja off-site mbeten vendim i laboratorit (të konfigurueshme). Detajet: decision log "Backup and recovery (T34)".

### Acceptance criteria dhe testet

- [x] Restore real i provuar me dokumente dhe skedarë — në ambient të izoluar të përkohshëm (`Test-BackupAndRestore.ps1`: containers PostgreSQL 17, API e publikuar në Kestrel; preventiv me PDF origjinal, porosi, attachments, logo; API niset mbi të dhënat e rikthyera dhe kthen bajtet origjinale). **Restore në VM të izoluar Windows mbetet kontroll manual** (`t34-verification-checklist.md`, B).

- [x] Checksum dhe counts përputhen; çdo skedar i referencuar ekziston (34 tabela / 125 rreshta, 212 constraints, 144 indekse, 11 trigger-a, 8 funksione; SHA-256 dhe madhësia e çdo attachment-i, PDF-je dhe logoje; PDF-të origjinale ruhen bajt për bajt; pronari `dentallab`; asnjë constraint NOT VALID).

- [x] Failure i backup evidentohet (kodi në skedarin e statusit, Event Log, alerti i administratorëve; provuar: lock i zënë, password i gabuar i DB, repository mungon, skedar i palexueshëm; suksesi i fundit ruhet). Event Log real dhe task-et e planifikuara: kontroll manual.

- [x] Procedurë e dokumentuar, përfshirë rilogimin e mundshëm pas restore në makinë tjetër (`t34-backup-and-restore.md` seksionet 6–7; me çelësat e rikthyer sesioni mbeti i vlefshëm në test).

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20): backend 1 153/1 153; frontend 421/421, build (main chunk 1 192,82 kB), `verify:dist`; `Test-Deployment.ps1` 112/112; `Test-ReleasePackages.ps1` 11/11; `Test-DatabaseAndRuntime.ps1` 17/17; `Test-BackupAndRestore.ps1` 29/29 (backup 5,4 s; restore skedarësh 2,4 s; restore DB 1,3 s; verifikim 0,2 s; nisja e API-së 1,1 s, me të dhëna të vogla).

- [ ] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Dokumentet u përditësuan; mbyllet pas miratimit dhe kontrolleve manuale (regjistrimi real, destinacionet, RPO/RTO në hardware-in real).

------------------------------------------------------------------------

## T35 — Testim end-to-end dhe release MVP

**Varësitë:** T34

### Objektivi dhe implementimi

- **CI:**
  - Job-e të ndara për backend (build/test/publish me .NET 9 SDK, pa Node.js; runner Windows ose publish në Windows; Docker i disponueshëm për integration tests me Testcontainers) dhe për frontend (lint/test/build me Node.js, pa backend).
  - E2E për rrjedhat kryesore.
- **Testet në të dy site-t IIS të deploy-uara në makinë/VM test:**
  - WAN i shkëputur por LAN aktiv.
  - Dy punonjës njëkohësisht.
  - ALL/EUR, permissions.
  - Backup restore, deploy dhe rollback manual i pavarur i frontend-it dhe i backend-it.
- **Release:**
  - UAT me laboratorin, seed vetëm dev, release notes dhe manual i shkurtër.
  - Konfirmim nga kontabilisti i dokumenteve jofiskale para prodhimit.

**Statusi:** Në pritje të pranimit manual. Përgatitja dhe verifikimi i automatizuar u miratuan më 2026-12-20, bashkë me pesë vendimet: CI (GitHub Actions) dhe Playwright **shtyhen pas release-it të MVP-së** (të shtyra, jo të përfunduara); kufizimi i riprodhueshmërisë së binarëve të backend-it pranohet (paketat e release-it janë të pandryshueshme, me version dhe manifest SHA-256); përditësimet e dependency-ve shtyhen në task-e të veçanta pas release-it, përveç rasteve të sigurisë; sekuenca e release-it miratohet, përfshirë smoke test-in e paketave të sakta përfundimtare para deployment-it në prodhim. **Faza e implementimit të MVP-së u mbyll; feature freeze nga 2026-12-20:** korrigjohen vetëm defektet e gjetura gjatë testimit të pranimit. Handover: `docs/release/handover.md`. **Nuk është publikuar asnjë release dhe projekti nuk është gati për prodhim.**

Përgatitja (2026-12-20): U krye verifikimi i plotë i automatizuar, kontrolli i dependency-ve dhe rishikimi i dokumentacionit të release-it; u përgatitën lista e konsoliduar e pranimit manual (`docs/runbooks/t35-release-acceptance-checklist.md`), procedura e release-it (`t35-release-procedure.md`), draft-i i release notes dhe manuali i shkurtër (`docs/release/`). CI dhe testet E2E të automatizuara me Playwright nuk u shtuan: kërkojnë miratim (dependency/infrastrukturë e re); rrjedhat kritike pranohen manualisht në site-t e deploy-uara. Blocker-at për prodhim: rrotullimi i kredencialeve, verifikimi real në IIS, verifikimi i backup-it dhe rikuperimit, pranimi end-to-end në site-t e deploy-uara, UAT, konfirmimi i kontabilistit, paketat nga tag i pastër. Detajet: decision log "Final verification and release (T35)".

### Acceptance criteria dhe testet

- [ ] Të gjitha testet kritike kalojnë realisht. Të automatizuarat po (backend 1 153/1 153, frontend 421/421, skriptet 112/112, paketat 11/11, DB/runtime 17/17, backup/restore 29/29); E2E në site-t e deploy-uara dhe kontrollet manuale të T33/T34 mbeten **të paekzekutuara**.

- [ ] Nuk ka blocker financiar/sigurie. Asnjë dobësi e njohur në dependency; rrotullimi i kredencialeve mbetet blocker i hapur.

- [ ] UAT dhe vendimet e hapura dokumentohen. Plani i UAT-it dhe vendimet e hapura janë dokumentuar; UAT nuk është kryer.

- [ ] Release i riprodhueshëm për secilin aplikacion, me versionet e përputhshme të dokumentuara. Versionet e përputhshme dhe procedura nga tag-u janë dokumentuar; frontend-i u riprodhua identik (88/88 skedarë), backend-i 80/83 (`DentalLab.Api.dll`, `.pdb`, `efbundle.exe` ndryshojnë në disa bajte identiteti); release nga tag i pastër nuk është bërë.

- [x] Build/test i moduleve të prekura dhe raport i rezultateve reale (2026-12-20, commit `d2d16ff`, paketat verifikuese `1.0.0-t35.1`).

- [ ] Dokumentacioni dhe kontratat përditësohen; nuk ka ndryshime jashtë scope-it. Dokumentet u përditësuan; mbyllet pas verifikimit manual dhe miratimit.

------------------------------------------------------------------------

## 5. Permission catalog fillestar

`Dashboard.View`, `Customers.View`, `Customers.Manage`, `Products.View`, `Products.Manage`, `Prices.View`, `Prices.Manage`, `Prices.ManageCustomerPrices`, `Prices.Override`, `Orders.View`, `Orders.Create`, `Orders.Edit`, `Orders.UpdateStatus`, `Orders.Assign`, `Orders.Cancel`, `Orders.Reopen`, `Attachments.View`, `Attachments.Manage`, `Quotations.View`, `Quotations.Manage`, `Quotations.Issue`, `Quotations.Cancel`, `Invoices.View`, `Invoices.Create`, `Invoices.Cancel`, `Payments.View`, `Payments.Manage`, `Payments.Reverse`, `Materials.View`, `Materials.Manage`, `Materials.ViewCost`, `Inventory.View`, `Inventory.Manage`, `Reports.View`, `Users.Manage`, `Roles.Manage`, `Settings.Manage`, `Audit.View`.

T07 finalizon katalogun dhe dokumenton kombinimet e nevojshme (p.sh. krijimi ose lëshimi i dokumentit financiar kërkon edhe `Prices.View`). Permissions për lexim nuk nënkuptojnë editim. Permissions lexohen nga DB në çdo kërkesë, pa cache.

## 6. Jashtë MVP

- Fiskalizimi, llogaritja e TVSH-së, portal dentistësh, multi-tenancy, cloud sync, aplikacione native, microservices.
- Përqindje çmimi sipas klientit: `PriceAdjustmentPercentage` në fazën 2; prioritet manual \> individual \> standard i rregulluar \> standard; jo aplikim i dyfishtë.
- Faturim i pjesshëm i porosisë, FX dhe pagesa me monedhë tjetër, parapagime, mbipagesa, kredi klienti, credit notes, due dates, zbritje rreshti/dokumenti.
- BOM, konsum automatik, vlerësim stoku, urdhra blerjeje, workflow prodhimi, gjurmim kohe, raporte të avancuara, CAD/STL viewer.
- Gjuhë të tjera të UI-së.
- Rollback automatik i deployment-it.

## 7. Definition of Done për release

- Laboratori kryen rrjedhën preventiv → porosi → dorëzim → faturë → pagesë, faturimin e përmbledhur dhe faturimin direkt.
- Dokumentet PDF jofiskale prodhohen pa internet; LAN dhe serveri janë funksionalë.
- Çmimet historike, numerimi, pagesat dhe stoku mbeten konsistentë nën konkurrencë.
- ALL/EUR të ndara; role/permissions të verifikuara në backend.
- Instalim në Windows/IIS me dy site të pavarura; deployment dhe rollback/rikuperim manual i secilit aplikacion të dokumentuar dhe të provuar.
- Backup dhe restore të testuara; dokumentim instalimi dhe përdorimi; UAT i miratuar.

## 8. Changelog

### v1.1 — 2026-11-29 (T01)

- **Vendimet dhe prodhimi:**
  - Baseline-i i propozuar u zëvendësua me vendimet e miratuara të T01 (D001–D032); u shtua referenca te decision log dhe ADR-të.
  - Prodhimi: Linux/Docker Compose/Nginx u zëvendësuan me Windows + IIS + ASP.NET Core Hosting Bundle + PostgreSQL Windows Service; diagrami i §1 u përditësua.
- **Ndryshimet e taskeve:**
  - **T15:** DocumentSequence gjenerik (numerimi) u zhvendos në T15 dhe titulli u përditësua. Numerimi është i pavarur nga PDF, dhe vendimi i shtyrë i librarisë PDF (T19) nuk bllokon T15–T18.
  - **T19:** u shtua varësia T15; titulli u bë "Infrastrukturë dokumentesh dhe PDF"; u shtua rikuperimi i PDF me claim/lease.
  - **T23:** u hoq varësia e panevojshme nga T20.
  - **T06:** u shtua smoke test i hershëm në IIS.
  - **T09:** u shtuan të dhënat bankare ALL/EUR dhe cilësimet e printimit të referencës së pacientit.
  - **T33:** u rishkrua për Windows/IIS me deployment linear dhe rollback vetëm manual.
  - **T34:** Task Scheduler, restic, konsistenca DB/skedarë dhe restore test.
  - **T35:** E2E në IIS.
- **Rregullat e biznesit:** u përfshinë workflow-t përfundimtarë të preventivëve (direkt dhe nga porosi), faturimi (Ready/Delivered), kufizimet e pagesave, rihapja e porosive, FDI + nofull, react-i18next, konfigurimi i thjeshtuar dhe Data Protection, rolet PostgreSQL dhe idempotency e synuar.
- **Permissions:** u shtuan `Orders.Reopen`, `Attachments.View`, `Attachments.Manage`, `Materials.ViewCost`, `Inventory.View`, `Quotations.Issue`, `Quotations.Cancel`, `Payments.Reverse`.
- **Sqarime përfundimtare të T01:**
  - Porosia me faturë aktive të lëshuar lejon vetëm Ready → Delivered.
  - Lëshimi i faturës rivalidon vetëm të dhënat e faturimit (409 vetëm kur ato ndryshojnë).
  - T16 implementon rregullat e disponueshme dhe T23 plotëson kufizimet e faturimit, pa placeholder.
- **Rendi dhe vlerësimet:** renditja e ekzekutimit nuk ndryshon (T15 vjen ende para T19). Backlog-u nuk përmban vlerësime kohore, ndaj nuk u ndryshua asnjë vlerësim.

### v1.2 — 2026-11-29 (amendament i stack-ut teknologjik)

- **Ndryshimi:**
  - .NET 10 → .NET 9 (`net9.0`), ASP.NET Core 10 → 9, EF Core 10 → 9, Npgsql EF Core provider dhe EF Core tools → 9.x.
  - Production Hosting Bundle → .NET 9.
  - `DentalLab.slnx` → `DentalLab.sln`.
- **Arsyeja:** përputhshmëri me ambientin e zhvillimit, Visual Studio Community 2022 17.12.0 me .NET 9 SDK, i cili nuk mbështet .NET 10 dhe `.slnx`.
- **Task-et e prekura:** T02 (`.sln`, `net9.0`, build/test në CLI dhe VS), T03 (EF Core tools 9.x), T33 (Hosting Bundle .NET 9), T35 (CI me .NET 9 SDK); D019, D021, D022, D032; ADR 0001 dhe 0002; CLAUDE.md.
- **Rrezik i pranuar:**
  - .NET 9 është STS (jo LTS) dhe mbështetja e tij përfundoi më 2026-11-10.
  - Përdoret patch-i i fundit 9.0.x; rekomandohet përmirësim në LTS të mbështetur si ndryshim i veçantë.
- **Pa ndryshime:** arkitektura, vendimet e biznesit, ID-të e 35 task-eve, varësitë dhe renditja.

### v1.3 — 2026-11-30 (aplikacione të pavarura backend dhe frontend)

- **Arkitektura:**
  - Backend-i dhe frontend-i u ndanë në dy aplikacione të pavarura në një repository (`backend/` dhe `frontend/`), secili me build, deployment dhe rollback manual të vetin.
  - Backend-i është vetëm REST API.
  - Hostimi i kombinuar API + SPA u zëvendësua.
- **Prodhimi:**
  - Dy site IIS në të njëjtin server, me app pools të veçanta.
  - Frontend static me SPA fallback përmes IIS URL Rewrite; backend me .NET 9 Hosting Bundle.
  - Hostname-t same-site të konfigurueshme; një certifikatë me SAN për të dy.
  - Pa reverse proxy, API gateway ose BFF.
- **Siguria:** cookie e ASP.NET Core Identity (pa JWT), host-only te API; CORS me origjina eksplicite dhe credentials; antiforgery me token nga API dhe header `X-XSRF-TOKEN`.
- **Konfigurimi:** `Cors:AllowedOrigins` në backend; `config.json` në runtime për base URL të API-së, me kopje master në data root.
- **Deployment:** skripte të ndara (`Deploy-DentalLabApi.ps1` me backup DB dhe migrime; `Deploy-DentalLabWeb.ps1` pa DB), rregulla përputhshmërie API.
- **Vendimet dhe task-et e prekura:**
  - D019, D021, D022, D023, D026 (sqarim), D027, D028, D030, D032; ADR 0001, 0002, 0003, 0005; CLAUDE.md.
  - T02, T04, T05, T06, T32, T33, T35 dhe §1, §7.
- **Pa ndryshime:** rregullat e biznesit, permissions, ID-të e 35 task-eve, varësitë dhe renditja.
- **Sqarim (D030):**
  - Ndryshimet backward-compatible deploy-ohen në mënyrë të pavarur.
  - Ndryshimet thyese të API-së kërkojnë deployment të koordinuar në dritare mirëmbajtjeje.
  - Rollback-u mbetet manual; pa versionim të detyrueshëm të API-së.
- **Sqarim (T02):**
  - Ambienti i zhvillimit u përditësua në Visual Studio 2022 17.14 ose më i ri (në vend të 17.12.0).
  - Ambienti i verifikuar: VS 17.14.45 dhe .NET SDK 9.0.321.
  - T02 u përfundua.

### v1.4 — 2026-11-30 (thjeshtim i persistencës dhe i testeve, T03)

- **Databaza:**
  - Tre rolet PostgreSQL (migrator, runtime, backup) u zëvendësuan me një përdorues aplikacioni `dentallab` (jo superuser), pronar i databazës `dentallab`, i përdorur për aplikacionin, migrimet dhe backup-in.
  - Një connection string i vetëm `ConnectionStrings:DentalLab`.
  - Skriptet e privilegjeve u hoqën; mbetet `init-database.sql`.
- **Testet:**
  - Integration tests vetëm me Testcontainers (PostgreSQL 17); u hoq alternativa native me kredencialet e saj.
  - Docker kërkohet vetëm për këto teste; databaza e zhvillimit mbetet PostgreSQL native.
  - U hoq Docker Compose për DB dev.
- **Konfigurimi:** u hoq `DefaultConnection` me kredenciale reale nga `appsettings.json`.
- **Vendimet:** D029 dhe D032 u ndryshuan; D024, D028 dhe D030 u përshtatën.
- **Task-et:**
  - T03, T09, T33, T34 dhe T35 u përditësuan.
  - T09: mbrojtja e audit në DB vendoset në T09, sepse nuk ka më rol runtime të kufizuar.
- **Pa ndryshime:** rregullat e biznesit, role/permissions e aplikacionit, ID-të e 35 task-eve, varësitë dhe renditja.
- **Sqarim (T06, 2026-12-04):**
  - T06 u përfundua. Smoke test-i IIS me dy site dhe login-i pa internet u transferuan te T33 si kritere të detyrueshme pranimi (vendim planifikimi i miratuar; kërkesat nuk u hoqën).
  - T07 u plotësua me kërkesat e mbetura nga T06: revokimi i aksesit për sesione aktive (`IsActive`/`CanLogin`), ndryshimi i detyrueshëm i password-it dhe bootstrap-i atomik i administratorit me rolin e tij.
  - Varësitë dhe renditja e task-eve nuk ndryshuan.
