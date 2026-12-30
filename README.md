<div align="center">

# 🔗 Nexo Sfera REST API

**Profesjonalne REST API dla systemu InsERT Nexo**
Subiekt · Rachmistrz · Rewizor · Gratyfikant · Gestor

[![.NET](https://img.shields.io/badge/.NET_8-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![C#](https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white)](https://docs.microsoft.com/en-us/dotnet/csharp/)
[![Swagger](https://img.shields.io/badge/Swagger-85EA2D?style=for-the-badge&logo=swagger&logoColor=black)](#-autentykacja)
[![Windows](https://img.shields.io/badge/Windows-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://www.microsoft.com/windows)

Rozwijane przez **[DMservice](https://dmservice.pl)** | 📧 mateusz.serwinowski@dmservice.pl

</div>

---

> 🚀 **Swagger UI:** dostępny po włączeniu flagi `Swagger:Enabled` i uwierzytelnieniu kluczem API.
> 🔑 Autoryzacja kluczem API — patrz [Autentykacja](#-autentykacja)
> 📦 Wersja SDK: **nexo 63.0.0.9652** (`docs/nexoSDK_63.0.0.9652/`)
>
> ⚠️ **Most wymaga Nexo 63.0.0.** Ten kod jest budowany na SDK 63.0.0.9652 i nie działa z bazą ani instalacją Nexo 62.x.
> Wdrażaj go dopiero po aktualizacji Nexo na hoście mostu (kolejność w
> [Wersja na hoście i aktualizacja Nexo](#wersja-na-hoście-i-aktualizacja-nexo)). Ostatni kod na SDK 62.0.0.9537 to
> `b286e93` (pierwszy rodzic merge'a z tagiem `sdk-63.0.0.9652`). Powrót do 62 wymaga też kopii bazy sprzed aktualizacji
> i Nexo 62: konwersja bazy działa w jedną stronę.

---

## 📋 Spis treści

- [Wymagania](#%EF%B8%8F-wymagania)
- [Konfiguracja](#-konfiguracja)
- [Uruchomienie](#-uruchomienie)
- [Autentykacja](#-autentykacja)
- [Multi-tenant (wiele firm)](#-multi-tenant-wiele-firm)
- [Konwencje API](#-konwencje-api)
- [Moduły API](#-moduły-api)
- [Integracja z Laravel](#-integracja-z-laravel)
- [Przykłady użycia](#-przykłady-użycia)
- [Architektura i uwagi techniczne](#-architektura-i-uwagi-techniczne)

---

## ⚙️ Wymagania

- Windows 10/11 lub Windows Server
- .NET 8.0 SDK
- Zainstalowany InsERT Nexo z licencją na **Sferę**
- SQL Server z bazą danych Nexo

## 🔧 Konfiguracja

Konfiguracja ma trzy warstwy; każda następna nadpisuje poprzednie:

| Warstwa | Co trzyma | Gdzie żyje |
|---------|-----------|------------|
| `src/appsettings.json` | Wszystko, co nie jest sekretem: logowanie, port (`Kestrel`), przełączniki endpointów (`Diagnostics`, `Settings`, `Swagger`, `DocumentRemoval`, `Ksef`, `Inventory`). Stan w repo = stan produkcji, z wyjątkiem przełączników ryzyka (niżej). | Repo; jest w każdym buildzie i każdej paczce. Zmiana = PR. |
| `appsettings.Secrets.json` | Tylko sekcje `Sfera` (połączenie, operator Nexo, ustawienia SDK) i `ApiKeys`. Kształt: `src/appsettings.Secrets.template.json`. | Tylko na hoście, obok `appsettings.json` (folder usługi). Ignorowany przez git, nigdy w paczce, deploy go nie nadpisuje. |
| zmienne środowiskowe, wiersz poleceń | Nadpisują wszystko: `SFERA_*`, `API_KEY`, `API_PORT`, `Sekcja__Klucz`. | Usługa (NSSM `AppEnvironmentExtra`) albo sesja. |

**Przełączniki ryzyka są w repo wyłączone**: `Settings:ConnectionWriteEnabled`, `Swagger:Enabled`,
`DocumentRemoval:Enabled` (i `Diagnostics:*`). Każdy z nich otwiera coś dla każdego ważnego klucza API, więc właściciel
włącza go świadomie na hoście, zmienną środowiskową usługi (`Settings__ConnectionWriteEnabled=true`, `Swagger__Enabled=true`,
`DocumentRemoval__Enabled=true` w NSSM `AppEnvironmentExtra`); `GET /api/settings/info` pokazuje skuteczny stan. Zapis
połączenia wymaga dodatkowo klucza administratora (`"IsAdmin": true` przy kluczu w `ApiKeys:Keys`; domyślnie `false`).

`appsettings.Development.json` (wyłącza wszystkie przełączniki) jest tylko do lokalnego developmentu
(`ASPNETCORE_ENVIRONMENT=Development`), nie trafia do publish ani paczki. Produkcja działa jako `Production`, więc
żaden `appsettings.{Środowisko}.json` jej nie nadpisuje; gdyby taki plik leżał na hoście, log startu ostrzega.

Most bez `appsettings.Secrets.json` albo bez `Sfera:Server`, `Sfera:Database`, aktywnego klucza w `ApiKeys:Keys` (i
`Sfera:SqlLogin`/`SqlPassword` przy `UseWindowsAuth: false`) nie startuje, także jako `Development`: log podaje ścieżkę
pliku i nazwy brakujących kluczy, nigdy wartości. Lokalnie można świadomie wystartować bez sekretów:
`ASPNETCORE_ENVIRONMENT=Development` i `AllowStartWithoutSecrets=true` (każdy klucz API dostanie wtedy 401). Przełącznik z
wartością inną niż `true`/`false` (np. `Swagger__Enabled=1`) też zatrzymuje start, z nazwą klucza w logu. Log ostrzega, gdy
most działa jako `Development` i gdy `appsettings.Secrets.json` ma sekcje inne niż `Sfera` i `ApiKeys`.

Skuteczną konfigurację (środowisko, pliki w użyciu, przełączniki, listy, poziomy logów; bez sekretów) pokazuje
`GET /api/settings/info` (pole `configuration`, wymaga klucza API) i ta sama linia `Configuration: {...}` w logu startu.

Sekcja `Sfera` w `appsettings.Secrets.json`:

```json
{
  "Sfera": {
    "Server": "(local)\\INSERTNEXO",
    "Database": "NazwaTwojejBazy",
    "UseWindowsAuth": true,
    "SqlLogin": null,
    "SqlPassword": null,
    "NexoLogin": "Szef",
    "NexoPassword": "",
    "Product": "Subiekt"
  }
}
```

| Parametr | Opis |
|----------|------|
| `Server` | Nazwa instancji SQL Server |
| `Database` | Nazwa bazy danych Nexo |
| `UseWindowsAuth` | `true` dla autentykacji Windows, `false` dla SQL |
| `SqlLogin` / `SqlPassword` | Dane logowania SQL (gdy `UseWindowsAuth = false`) |
| `NexoLogin` / `NexoPassword` | Operator Nexo (domyślny) |
| `Product` | Subiekt, Rachmistrz, Rewizor, Gratyfikant |
| `AutoSyncSdk` | Automatyczna synchronizacja DLL-i SDK przy starcie (domyślnie `true`) |
| `NexoInstallPath` | Ścieżka instalacji nexo (domyślnie wykrywana) |
| `PreferDeploymentBinaries` | Binarki z deploymentu nexo klienta (`%LocalAppData%\InsERT\Deployments\Nexo\*\Binaries`) nadpisują DLL-e z builda przy różnicy wersji — spójność z wersją bazy (domyślnie `true`) |
| `SdkFallbackUrl` / `SdkFallbackToken` | Zip z DLL-ami SDK pobierany przy starcie, gdy na maszynie nie ma nexo, a build nie zawierał DLL-i |

Kolejność źródeł DLL-i SDK przy starcie: **deployment nexo na maszynie klienta** (zawsze zgodny z wersją bazy) → instalacja w Program Files → zip z `SdkFallbackUrl`.

Wszystkie parametry można nadpisać zmiennymi środowiskowymi `SFERA_*` (np. `SFERA_SERVER`, `SFERA_NEXO_LOGIN`); klucz API — `API_KEY` (zastępuje pierwszy klucz z listy i nigdy nie jest administratorem), port — `API_PORT`.

> ⚠️ **Sekrety tylko w `appsettings.Secrets.json`.** `src/appsettings.json` jest w repo: żadnych haseł, kluczy ani
> nazw serwerów. Checkout z lokalnym `src/appsettings.json` sprzed tej zmiany: przed `git pull` przenieś z niego
> `Sfera` i `ApiKeys` do `src/appsettings.Secrets.json` (i zrób kopię) — git bez pytania nadpisze ignorowany dotąd plik
> wersją z repo.

## 🚀 Build i uruchomienie

> Build wymaga **Windows** (target `net8.0-windows`, WinForms, DLL-e SDK InsERT).

### Pierwsze uruchomienie (świeży klon)

```powershell
# 1. Wypełnij src\lib\nexo-sdk DLL-ami SDK (nie są śledzone w git)
#    Domyślnie: docs\nexoSDK_*\Bin, fallback: zainstalowane nexo
.\scripts\setup-sdk.ps1
#    własne źródło: .\scripts\setup-sdk.ps1 -SdkSourcePath "C:\Program Files (x86)\InsERT\nexo"

# 2. Sekrety (połączenie Sfera, klucze API); reszta jest w src\appsettings.json z repo
copy src\appsettings.Secrets.template.json src\appsettings.Secrets.json   # i uzupełnij dane
```

### Build i start

```powershell
dotnet build src\NexoSferaApi.csproj          # sam build
dotnet run --project src\NexoSferaApi.csproj  # build + start
```

- API: `http://localhost:5000` (port: env `API_PORT` albo `Kestrel:Endpoints:Http:Url`)
- Swagger UI i specyfikacja OpenAPI działają tylko przy `Swagger:Enabled=true` (w repo wyłączone; na hoście zmienna
  `Swagger__Enabled=true`); żądania nadal wymagają klucza API.

### Release / publish

```powershell
dotnet publish src\NexoSferaApi.csproj -c Release -o publish
.\publish\NexoSferaApi.exe
# albo pełny pakiet release:
.\scripts\build-release.ps1
```

Paczka zawiera `appsettings.json` z repo i `appsettings.Secrets.template.json`; nigdy `appsettings.Secrets.json` ani
`appsettings.Development.json` (csproj, `build-release.ps1`). `build-release.ps1` odmawia budowania do folderu, w którym
leży `appsettings.Secrets.json` (folder działającej usługi).

### Wdrożenie na hoście

Most działa jako usługa NSSM uruchamiająca `NexoSferaApi.exe`; konfigurację czyta z folderu usługi (`AppDirectory`).
Zwykły deploy: zatrzymaj usługę, skopiuj paczkę na folder usługi bez `appsettings.Secrets.json`, uruchom, sprawdź:

```powershell
nssm stop <usługa>
robocopy dist <folder-usługi> /E /XF appsettings.Secrets.json
nssm start <usługa>
```

**Najpierw klient migracji ILUO, potem most.** Od 30.12.2026 most odmawia dwóch rzeczy, które ten klient wysyłał; lista zmian
w kliencie: „Przed wdrożeniem: zmiany w kliencie migracji ILUO” w „Odmowa zamiast cichej zmiany”.

**Jednorazowo, przy pierwszym wdrożeniu tej wersji** (dotąd most działał jako `Development` z ręcznie edytowanymi
`appsettings.json` + `appsettings.Development.json`). Kolejność ma znaczenie: sekrety najpierw, deploy na końcu. Sekrety
przenosi `migrate-config.ps1` z paczki (w repo `scripts\`): liczy skuteczną konfigurację usługi tak jak most (oba pliki,
zmienne maszyny i usługi), robi kopię, zapisuje `appsettings.Secrets.json` i wypisuje nazwy kluczy, które po deployu będą
inne. Wartości nie pokazuje. Uruchamiaj w Windows PowerShell 5.1 jako administrator, z rozpakowanej paczki (nie z folderu
usługi).

```powershell
# 0. Nazwa usługi i jej folder
Get-ChildItem HKLM:\SYSTEM\CurrentControlSet\Services |
    Where-Object { (Get-ItemProperty "$($_.PSPath)\Parameters" -ErrorAction SilentlyContinue).Application -like '*NexoSferaApi.exe' } |
    Select-Object -ExpandProperty PSChildName
$svc = '<nazwa usługi z wyniku wyżej>'
nssm get $svc AppDirectory
$dir = '<AppDirectory z wyniku wyżej>'
cd <folder-paczki>

# 1. Próba: nic nie zapisuje, wypisuje klucze, które się zmienią (changed), znikną (lost) albo dojdą (added)
powershell -ExecutionPolicy Bypass -File .\migrate-config.ps1 -ServiceName $svc -WhatIf
#    O każdym kluczu z listy zdecyduj: zostaje nowa wartość z repo albo trzymasz starą zmienną usługi (Sekcja__Klucz=wartość).
#    Przełączniki ryzyka są w repo wyłączone, dziś na hoście włączone; zostawia je włączone tylko decyzja właściciela.
#    Powtórz próbę z wybranymi zmiennymi, aż na liście zostanie tylko to, co ma się zmienić, np.:
powershell -ExecutionPolicy Bypass -File .\migrate-config.ps1 -ServiceName $svc -NewEnvironment "DocumentRemoval__Enabled=true" -WhatIf

# 2. Właściwe uruchomienie: to samo polecenie bez -WhatIf. Kopia trafia do %ProgramData%\NexoSferaApi-config-backup-<data>-<id>
#    (tylko administratorzy i SYSTEM). Inne miejsce: -BackupRoot z istniejącym folderem administratorów, w którym inne konta
#    nie mają prawa usuwania ani zmiany uprawnień; w innym razie skrypt odmówi.
#    Sekrety trafiają do $dir\appsettings.Secrets.json (dostęp: administratorzy, SYSTEM i konto usługi).
powershell -ExecutionPolicy Bypass -File .\migrate-config.ps1 -ServiceName $svc   # plus -NewEnvironment z kroku 1

# 3. Zatrzymaj usługę i ustaw środowisko. AppEnvironmentExtra zastępuje całą listę: podaj też zmienne z kroku 1 i te, które
#    skrypt kazał powtórzyć (NAZWA=wartość, oddzielone spacją).
nssm stop $svc
nssm set $svc AppEnvironmentExtra ASPNETCORE_ENVIRONMENT=Production   # plus zmienne z kroku 1

# 4. Plik Development tylko dla lokalnego developmentu: z hosta usuń (kopia jest z kroku 2)
Remove-Item "$dir\appsettings.Development.json"

# 5. Deploy nowej wersji; appsettings.json z repo zastępuje hostowy
robocopy . $dir /E /XF appsettings.Secrets.json
nssm start $svc
```

`Settings__ConnectionWriteEnabled=true` działa tylko z kluczem, który ma `"IsAdmin": true` w `appsettings.Secrets.json`.
Skrypt nie widzi ustawień z `AppParameters` usługi (ostrzega) ani zmiennych użytkownika konta usługi.

6. Sprawdzenie:
   - log startu: `Configuration: {"Environment":"Production","Files":["appsettings.json","appsettings.Secrets.json"],…}`
     i brak ostrzeżeń o konfiguracji;
   - `Invoke-RestMethod http://localhost:5000/api/settings/info -Headers @{ Authorization = "Bearer <klucz>" } | ConvertTo-Json -Depth 6`:
     `configuration.environment = Production`, `secretsFileFound = true`, `flags` jak w `src/appsettings.json` plus
     przełączniki włączone w kroku 3,
     `lists."Inventory:LotSwapDatabases" = ["Nexo_DMservice"]`, `logLevels`;
   - `GET /api/health/sfera` połączona, WolfFire synchronizuje.
7. Kopię z kroku 2 usuń po kilku dniach poprawnej pracy (zawiera sekrety).

Gdy usługa działa z checkoutu repo (`AppDirectory` w `src` albo `src\bin\…`), kroki 1–2 zrób przed `git pull`: git
nadpisze ignorowany dotąd `src\appsettings.json` wersją z repo. Skrypt uruchom z osobnego checkoutu nowej wersji
(`git fetch`, `git worktree add ..\bridge-new origin/main`, potem `..\bridge-new\scripts\migrate-config.ps1`).
`appsettings.Secrets.json` ma leżeć w `src` (build kopiuje go do `bin`), a zamiast usuwać
`src\appsettings.Development.json` przywróć wersję z repo (`git checkout -- src/appsettings.Development.json`) — w
`Production` i tak nie jest wczytywany.

Wycofanie: `nssm stop`, przywróć poprzednie pliki usługi i oba pliki z kopii z kroku 2, `nssm set $svc
AppEnvironmentExtra ASPNETCORE_ENVIRONMENT=Development` (plus pozostałe zmienne usługi), `nssm start` (stara wersja nie
czyta `appsettings.Secrets.json`).

### Przydatne warianty

```powershell
# DLL-e SDK z innej ścieżki (bez setup-sdk.ps1)
dotnet build src\NexoSferaApi.csproj -p:NexoSdkPath="C:\Program Files (x86)\InsERT\nexo"

# Tryb Development nie włącza diagnostyki automatycznie. Aby udostępnić endpointy debug/* i diagnostics,
# jawnie ustaw Diagnostics:Enabled=true; endpointy zmieniające stan wymagają też Diagnostics:WriteEnabled=true.
# Bez src\appsettings.Secrets.json dodaj $env:AllowStartWithoutSecrets="true".
$env:ASPNETCORE_ENVIRONMENT="Development"; dotnet run --project src\NexoSferaApi.csproj
```

### Build w CI (GitHub Actions)

Sekrety **nie są potrzebne do builda** — `appsettings.Secrets.json` jest wyłącznie runtime'owy (albo env vars `SFERA_*`, `API_KEY`, `ApiKeys__Keys__0__Key`…). Workflow `.github/workflows/build.yml` uruchamia build, testy i lokalny publish na `windows-latest`, pobierając SDK z prywatnego zipa przez sekrety `NEXO_SDK_ZIP_URL` i `NEXO_SDK_ZIP_TOKEN`. Nie publikuje artefaktu z bibliotekami SDK. Runner self-hosted i workflow release zostały usunięte. Szczegóły: `docs/CI-CD-SETUP.md`.

## 🔐 Autentykacja

Każde żądanie API wymaga klucza API poza anonimowym `GET /api/health`. Swagger i przekierowanie `/` są ukryte, dopóki `Swagger:Enabled` nie jest `true`; po włączeniu również wymagają klucza API. Przełącznik bez wartości oznacza „wyłączone”; repo wyłącza przełączniki ryzyka, host włącza je zmienną usługi, a skuteczny stan pokazuje `GET /api/settings/info`. Diagnostyka jest domyślnie wyłączona przez `Diagnostics:Enabled`; endpointy diagnostyczne zmieniające stan wymagają dodatkowo `Diagnostics:WriteEnabled`. Zapis konfiguracji połączenia (`PUT /api/settings/connection`) wymaga `Settings:ConnectionWriteEnabled` (inaczej 404) i klucza administratora, `"IsAdmin": true` przy kluczu w `ApiKeys:Keys` (inaczej 403); przy `useWindowsAuth: false` wymaga `sqlLogin` i `sqlPassword`. Zapisuje sekcję `Sfera` w `appsettings.Secrets.json` (nigdy w `appsettings.json`), działa po restarcie usługi. Unieważnianie i usuwanie dokumentów (`POST /api/documents/{id}/cancel`, `DELETE /api/documents/{id}`) wymaga `DocumentRemoval:Enabled`; dziennik audytu tych operacji trafia do `DocumentRemoval:AuditLog` (domyślnie `%ProgramData%\NexoSferaApi\audit\document-removal.jsonl`).

Obsługiwane formy klucza API (w kolejności preferencji):

```
Authorization: Bearer {klucz-api}     # preferowana
X-API-Key: {klucz-api}                # legacy
```

Endpoint MCP (`/mcp`, integracja z agentami AI) podlega tej samej autoryzacji.

## 🏢 Multi-tenant (wiele firm)

Różne klucze API mogą pracować jako różni operatorzy Nexo — to umożliwia obsługę wielu firm/działów jedną instancją API:

```json
{
  "ApiKeys": {
    "Keys": [
      {
        "Key": "klucz-api-firma-a",
        "Name": "Firma A - Główna",
        "IsActive": true,
        "NexoLogin": "operator1",
        "NexoPassword": "haslo1",
        "DefaultWarehouse": "MG1",
        "DefaultBranch": "WAW",
        "CompanyDescription": "Firma A - Oddział Warszawa"
      },
      {
        "Key": "klucz-api-default",
        "Name": "Klucz domyślny",
        "IsActive": true,
        "CompanyDescription": "Używa domyślnego operatora z sekcji Sfera"
      }
    ]
  }
}
```

| Parametr | Wymagany | Opis |
|----------|----------|------|
| `Key` | **Tak** | Unikalny klucz API |
| `Name` | **Tak** | Nazwa opisowa klucza |
| `IsActive` | **Tak** | Czy klucz jest aktywny |
| `NexoLogin` / `NexoPassword` | Nie | Operator Nexo dla tego klucza; brak = operator domyślny z sekcji `Sfera` |
| `Database` | Nie | **Osobna baza Nexo (= osobna firma) dla tego klucza**; brak = baza domyślna |
| `DefaultWarehouse` / `DefaultBranch` | Nie | Magazyn/oddział ustawiany w kontekście każdego żądania tym kluczem. Faktura sprzedaży (`POST /api/documents/sales-invoice`) klucza z `DefaultBranch` powstaje w tym oddziale; gdy Nexo przypisze ją do innego oddziału, żądanie kończy się 400 i nic nie jest zapisane (`GET /api/documents/capabilities` → `tenantBranch`). Symbol nieznany w Nexo kończy żądania tego klucza błędem zamiast pracy w oddziale domyślnym |
| `AllowedBranches` | Nie | Oddziały (symbole), które żądanie tym kluczem może wskazać w `branchSymbol`, oprócz `DefaultBranch`. Brak = tylko `DefaultBranch`, a klucz bez oddziału nie wskaże żadnego. Patrz [Wiele oddziałów jednym kluczem](#wiele-oddziałów-jednym-kluczem-allowedbranches-branchsymbol) |
| `CompanyDescription` | Nie | Opis do celów logowania |

### Jak to działa

1. **Połączenie per baza** — `SferaConnectionPool` utrzymuje osobne połączenie SDK (z własnym wątkiem STA) dla każdej bazy z konfiguracji kluczy; połączenia powstają leniwie przy pierwszym żądaniu danym kluczem.
2. **Routing per żądanie** — `SferaServiceRouter` czyta claims klucza i kieruje **każdą** operację (wszystkie 61 kontrolerów, bez wyjątków) do właściwego połączenia.
3. **Operator i kontekst** — przed każdą operacją router wymusza operatora i magazyn/oddział klucza; klucz **bez** własnego operatora zawsze wraca do operatora domyślnego, więc kontekst jednej firmy nie przecieka do drugiej. Klucz bez własnego magazynu/oddziału wraca do `Sfera:DefaultWarehouse`/`Sfera:DefaultBranch`, a gdy są puste — do magazynu/oddziału, z którym połączenie wystartowało (odczytanego z kontekstu Sfery po połączeniu). Gdy przełączenie się nie uda albo kontekstu startowego nie da się ustalić, żądanie jest odrzucane, zamiast wykonać się w oddziale innego klucza.
4. **Izolacja danych** — każdy operator widzi w Nexo tylko to, na co pozwalają jego uprawnienia; osobne bazy są odizolowane całkowicie.

Uwaga wydajnościowa: operacje **w ramach jednej bazy** wykonują się sekwencyjnie (jeden wątek STA na bazę), ale różne firmy/bazy pracują na osobnych wątkach — równolegle. Pierwsze żądanie do nowej bazy płaci koszt nawiązania połączenia (kilka sekund).

### Wiele oddziałów jednym kluczem (`AllowedBranches`, `branchSymbol`)

Jeden klucz może wystawiać dokumenty w kilku oddziałach, bez osobnego klucza na oddział. `AllowedBranches` wymienia
oddziały, które żądanie może wskazać; `DefaultBranch` zawsze do nich należy. Przykład klucza głównego, który wystawia też
w oddziale IT:

```json
{
  "Key": "klucz-glowny",
  "Name": "Klucz główny",
  "IsActive": true,
  "DefaultWarehouse": "MG",
  "DefaultBranch": "DMs",
  "AllowedBranches": ["DMs", "IT"]
}
```

- Żądanie bez `branchSymbol` działa jak dotąd (faktura sprzedaży powstaje w `DefaultBranch`).
- `"branchSymbol": "IT"` tworzy dokument w oddziale IT. Symbol spoza `DefaultBranch` i `AllowedBranches`, pusty albo
  w innej wielkości liter (`it`) kończy się 400, zanim cokolwiek trafi do Nexo, a komunikat podaje dozwolone oddziały.
  Symbol z listy, którego Nexo nie zna, też kończy się 400 i nic nie jest zapisane.
- Klucz bez `AllowedBranches` może wskazać tylko swój `DefaultBranch`, a klucz bez oddziału żadnego, więc istniejące klucze
  działają bez zmian. Zmiana listy wymaga restartu mostu, jak każda zmiana kluczy.
- Dokument powstaje od razu we wskazanym oddziale (`Utworz(Konfiguracja, ParametryTworzeniaDokumentu)`): magazyn z żądania,
  a bez niego `DefaultWarehouse` klucza, stanowisko kasowe główne oddziału. Na czas żądania kontekst Sfery też przechodzi
  na ten oddział; następne żądanie ustawia swój. Oddział dokumentu jest sprawdzany przed rezerwacją numeru i przed
  `Zapisz()`: inny oddział kończy się 400 i nic nie jest zapisane.
- `branchSymbol` przyjmują: faktura sprzedaży, paragon (zwykły, imienny, fiskalny), faktura zaliczkowa, faktura VAT marża,
  faktura zakupu i zamówienie od klienta (`/api/documents/...`) oraz WZ, PZ, RW i PW (`/api/warehouse-documents/...`).
  Pełna lista: `GET /api/documents/capabilities` → `requestBranch`. Każdy inny endpoint odrzuca to pole (400).
- Klucz z oddziałami (`DefaultBranch` lub `AllowedBranches`) czyta i wiąże tylko dokumenty swoich oddziałów.
  `GET /api/documents/{id}`, `GET /api/documents/{id}/associations`, `POST /api/documents/{id}/associations`,
  `POST /api/documents/{id}/associate` i `POST /api/warehouse-documents/{id}/associate` odpowiadają na dokument spoza
  nich `404` z tym samym komunikatem co brak dokumentu. Powiązany dokument spoza nich znika z `relatedDocuments` i z listy
  `associations`, a `message` mówi, ile ich pominięto. `lot-trace` pokazuje taki dokument tylko z typem („WZ in a branch
  this API key was not granted”), bez numeru. Klucz bez oddziałów widzi wszystko jak dotąd. Dokument bez jednostki
  (`MiejsceWprowadzeniaId` puste) nie należy do żadnego oddziału: te trzy odczyty pokazują go każdemu kluczowi, a zapisy
  (`POST …/associations`, `…/associate`) odpowiadają na niego kluczowi z oddziałami `404`, jak dotąd. Dokument z jednostką
  bez symbolu (albo z jednostką, której nie da się odczytać) jest dla klucza z oddziałami ukryty.
- Korekty (korekta faktury sprzedaży, zwrot do paragonu, korekta faktury zakupu, korekta PZ) nie przyjmują `branchSymbol`: Nexo
  zakłada je w oddziale korygowanego dokumentu. Most sprawdza to przed zapisem i odrzuca korektę, którą Nexo umieściłby
  gdzie indziej.
- MM (`POST /api/warehouse-documents/mm`) przyjmuje `branchSymbol` jak WZ/PZ/RW/PW; most sprawdza oddział MMP i MMW
  przed numerem i przed zapisem.
- Jeszcze nieobsługiwane: RW z zamówienia, realizacja ZK (dokument bierze oddział zamówienia), sprzedaż sklepu,
  zamówienia do dostawców, oferty, montaż, KP/KW/BP/BW i import z KSeF.
- Symbol centrali (`DMs` w przykładzie) nie jest potwierdzony na produkcji. Sprawdź go w `GET /api/organization/branches`
  przed wpisaniem do konfiguracji.

### Bezpieczeństwo

- Przechowuj klucze API w zmiennych środowiskowych / sejfie, rotuj regularnie
- Używaj HTTPS w produkcji
- Nadawaj operatorom Nexo minimalne wymagane uprawnienia

## 📐 Konwencje API

### Koperta odpowiedzi

Odpowiedzi pojedyncze (`ApiResponse<T>`):

```json
{ "success": true, "data": { ... }, "message": null, "errors": null }
```

Odpowiedzi listowe (`PagedResponse<T>`):

```json
{
  "success": true,
  "data": [ ... ],
  "page": 1,
  "pageSize": 50,
  "totalCount": 1234,
  "totalPages": 25,
  "hasNextPage": true,
  "hasPreviousPage": false
}
```

Błędy: `success: false` + `message`/`errors`, status HTTP 400/404/500. (Część starszych endpointów zwraca jeszcze surowe obiekty — trwa ujednolicanie.)

- **Odmowa** (Nexo nie przyjęło wartości albo operacji, zły argument): `errors` zawiera treść odmowy.
- **Błąd techniczny** (nieoczekiwany wyjątek, przy każdym statusie): w miejscu treści wyjątku jest
  `Internal bridge error; see the bridge log, traceId: <id>`. Zwykle to jedyny element `errors`, czasem część zdania
  w `errors` albo w `message` wyniku (np. `connection/test`), a w narzędziach MCP `detail`. Treść wyjątku i ślad stosu są
  tylko w logu mostu, przy tym samym id: jako `RequestId` w scope'ie wpisu albo `traceId` w jego treści. Dotyczy każdego
  środowiska, także `Development`.

Sprzedaż sklepu (`shop-sale`, `by-reference`) używa też `409` (w `data` lista dokumentów z kluczem), `422` (odmowa Nexo,
nic nie zapisano) i `503` (nie udało się przeszukać kluczy): [docs/shop-sale.md](docs/shop-sale.md). Tak samo odpowiada
montaż z kluczem (`assembly/production`): [docs/assembly-production.md](docs/assembly-production.md).

### Paginacja i filtrowanie

Endpointy listowe przyjmują `?page=1&pageSize=50` oraz filtry specyficzne dla zasobu (np. `search`, `activeOnly`, zakresy dat) — szczegóły w Swaggerze.

### Współbieżność — ważne dla integratora

SDK Sfery działa na **jednym dedykowanym wątku STA** — wszystkie operacje SDK wykonują się **sekwencyjnie**. Konsekwencje:

- Równoległe żądania są kolejkowane, nie wykonują się jednocześnie
- Długa operacja (np. generowanie JPK) opóźnia kolejne żądania
- Po stronie klienta ustaw rozsądne timeouty i unikaj agresywnego fan-outu

### Diagnostyka połączenia

- `GET /api/health` — status API (anonimowy)
- `GET /api/health/sfera` — status połączenia ze Sferą (wymaga klucza API)
- `POST /api/health/reconnect` — pełna rekonekcja (wymaga klucza API; limit 2 żądań/minutę na adres IP)
- `GET /api/health/version` — działający build: commit, czas builda (UTC) i wersja SDK Nexo, na której most był
  budowany (wpisane przy budowaniu), SDK Nexo załadowane przez most, zainstalowane Nexo oraz flagi `sdkMismatch`
  i `installedSdkMismatch` (wymaga klucza API)
- `GET /api/health/sdk-version-check` — porównanie DLL-i SDK mostu z instalacją Nexo (wymaga klucza API)

### Wersja na hoście i aktualizacja Nexo

Wersję mostu i Nexo na hoście sprawdzisz bez logowania na serwer: `GET /api/health/version` (`commit`, `dirty: true`,
gdy checkout miał niezatwierdzone zmiany, `builtSdkVersion`, `sdkVersion`, `installedNexoVersion`, `sdkMismatch`,
`installedSdkMismatch`) i `GET /api/health/sdk-version-check`.

`builtSdkVersion` to SDK, na którym most był budowany (`ProductVersion` `InsERT.Moria.Sfera.dll` z `NexoSdkPath`, bez
„+hash”). Przy starcie most ładuje binaria najnowszego wdrożenia Nexo na hoście. Flagi:

- `sdkMismatch: true` — most działa na innej wersji SDK niż build (załadowane SDK albo wdrożenie wybrane przy starcie).
  W logu startu jest wtedy błąd `[SDK Sync] The bridge was built on Nexo SDK…`.
- `installedSdkMismatch: true` — najnowsze wdrożenie na hoście ma inną wersję niż build, więc następny start je załaduje.
  Tak będzie np. po instalacji nowego Nexo przed konwersją bazy.
- `null` — nie wiadomo (build bez wersji SDK, brak instalacji Nexo).

Most nadal startuje. Po konwersji bazy zbuduj go na nowym SDK. Do tego czasu `Sfera:NexoInstallPath` może wskazywać
folder `Binaries` wersji z buildu.

Aktualizacja Nexo (np. do 63.0.0) idzie tylko w tej kolejności:

1. nowe SDK do `docs/nexoSDK_<wersja>/` i build mostu na nim;
2. testy kontraktowe na Windows (`dotnet test tests/NexoSferaApi.Tests`) i testy bez SDK na dowolnym systemie
   (`dotnet test tests/NexoSferaApi.PortableTests`);
3. zatrzymanie mostu: jego sesje Sfery blokują konwersję bazy, a WolfFire i tak dostałby w tym czasie błędy;
4. kopia bazy, potem aktualizacja Nexo na serwerze i stanowiskach (konwersja bazy);
5. build mostu na hoście na czysto: usuń `src\bin`, `src\obj` i `src\lib\nexo-sdk`, uruchom `.\scripts\setup-sdk.ps1`
   z nowym SDK (paczka SDK rozpakowana do `docs\nexoSDK_<wersja>\` na hoście albo `-SdkSourcePath` wskazujący folder
   `Binaries` nowego Nexo; skrypt zatrzyma się, gdy źródło jest w innej wersji), zbuduj. Stare DLL-e z poprzedniej
   wersji w `bin` potrafią zablokować start („baza zawiera oczekujące aktualizacje”);
6. start mostu (przy `PreferDeploymentBinaries=true` ładuje przy starcie DLL-e z instalacji Nexo) i sprawdzenie
   `GET /api/health/version` (`builtSdkVersion`, `sdkVersion` i `installedNexoVersion` w nowej wersji, obie flagi `false`),
   `GET /api/health/sdk-version-check`
   i `GET /api/health/sfera`.

## 📡 Moduły API

Pełny katalog **354 endpointów** znajdziesz w **Swagger UI** (`/swagger`) po ustawieniu `Swagger:Enabled=true` i uwierzytelnieniu kluczem API. Przegląd modułów:

| Domena | Moduły (route prefix) |
|--------|----------------------|
| **Sprzedaż i zakupy** | `documents` (FS/FZ/PA/korekty/zaliczki/marża), `customer-orders` (ZK), `orders` (ZD), `offers` (oferty Gestor), `promotions`, `discounts` |
| **Magazyn** | `warehouse-documents` (WZ/PZ/RW/PW/MM), `warehouses`, `inventory` (stany, ruchy, wycena), `assembly` (zlecenia produkcyjne montowania/rozmontowania ZPM/ZPR), `remainders` (remanenty) |
| **Kartoteki** | `customers` + `contractor-groups`, `products` + `product-groups/-attributes/-templates/-symbols`, `photo-gallery`, `custom-fields` |
| **Finanse** | `payments` (KP/KW/BP/BW, rozrachunki), `finance-reports` (kasy, rachunki, wyciągi, wiekowanie), `vat-registry`, `accruals` (RMK) |
| **Księgowość** | `booking-documents` (dekretacja), `accounting-import`, `internal-documents` (DW), `financial-statements`, `archives` |
| **Podatki i deklaracje** | `jpk`, `ksef` (e-faktury: generowanie, wysyłka, UPO, **odbiór z KSeF do bufora i import jako FZ/KFZ**), `declarations` (VAT/ZUS), `intrastat` |
| **Kadry i płace** | `employees`, `contracts`, `payroll` (listy płac), `absences`, `ppk` |
| **Majątek** | `fixed-assets` (środki trwałe), `fleet` (pojazdy) |
| **CRM i serwis** | `activities` (działania CRM), `service-orders` (zlecenia serwisowe), `comments`, `calendars`, `attachments` |
| **E-commerce i logistyka** | `ecommerce` (integracje, oferty internetowe, paczki), `couriers` |
| **Słowniki i konfiguracja** | `dictionary` (VAT, jm, waluty, kursy, formy płatności, kraje, poziomy cen, cenniki — pozycje cennika po id: `price-lists/by-id/{id}/items`, zapis cen z warunkiem `expectedPrice*`, przecena `price-lists/by-id/{id}/reprice`), `configurations`, `system-parameters`, `settings`, `organization`, `permissions`, `devices`, `print` |
| **System** | `health`, `system` (firma, operator, licencja), `audit-trail`, `reports`, `office-clients`, `diagnostics` (tylko do debugowania) |

## 🐘 Integracja z Laravel

```php
// config/services.php
'nexo' => [
    'base_url' => env('NEXO_API_URL', 'http://nexo-host:5000'),
    'api_key'  => env('NEXO_API_KEY'),
],
```

```php
use Illuminate\Support\Facades\Http;

$nexo = Http::baseUrl(config('services.nexo.base_url'))
    ->withToken(config('services.nexo.api_key'))   // Authorization: Bearer
    ->timeout(120)                                  // operacje SDK są sekwencyjne!
    ->acceptJson();

// Lista produktów
$products = $nexo->get('/api/products', ['search' => 'laptop', 'page' => 1, 'pageSize' => 20])
    ->json('data');

// Faktura sprzedaży
$invoice = $nexo->post('/api/documents/sales-invoice', [
    'customerNIP' => '1234567890',
    'warehouseSymbol' => 'MAG',
    'items' => [
        ['productSymbol' => 'TOWAR001', 'quantity' => 5, 'priceNet' => 100.00],
    ],
])->json();

if (! $invoice['success']) {
    Log::error('Nexo API error', $invoice['errors'] ?? []);
}
```

## 💡 Przykłady użycia

### Utworzenie kontrahenta

```bash
curl -X POST http://localhost:5000/api/customers \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "symbol": "KLIENT001",
    "shortName": "Firma ABC",
    "fullName": "Firma ABC Sp. z o.o.",
    "nip": "1111111111",
    "email": "kontakt@firmaabc.pl",
    "phone": "123456789",
    "type": 0,
    "address": {
      "street": "ul. Przykladowa",
      "buildingNumber": "10",
      "city": "Warszawa",
      "postalCode": "00-001"
    }
  }'
```

- Osoba: `"type": 1` z `firstName` i `lastName` (bez `fullName` i `regon`).
- Bez `symbol`: nexo nada kolejny symbol automatyczny.
- `groupIds`: grupy kontrahentów z `GET /api/contractor-groups`.
- `201`: utworzona kartoteka.
- `400`: błędne pola albo odmowa zapisu w nexo, po jednym komunikacie na problem; nic nie jest zapisywane.
- `409`: symbol lub NIP ma już inny kontrahent; nic nie jest zapisywane, a `data` to ten kontrahent.
- `bankAccount`, `paymentTermSales`, `paymentTermPurchase`, `tradeCreditLimit`, `maxCreditPaymentTerm`, `messageText`,
  `alwaysUseEuVat: true`, `vatDeductible: false`, `agriculturalProducer: true`, `displayMessage: true` i
  `loyaltyProgramParticipant: true` zapisuje tak samo jak `PUT` (niżej) i odczytuje z bazy po zapisie (`500`, gdy nexo
  czegoś nie zachował). `sun`, `contractorType` inny niż `0`, `bankName` i `documentBlock: true` dają `400` z powodem
  (`documentBlock` to `Podmiot.BlokadaWystawianiaDokumentow`, którego nexo nie używa; wcześniej most go zapisywał bez
  skutku). `documentBlock: false` nic nie zmienia.
- Pole, którego model `POST` nie zna (literówka, także w `address`), daje `400` z jego nazwą, jak w `PUT`; wcześniej było
  pomijane, a kartoteka powstawała bez niego.
- `saved: false` mają wszystkie `400`, także te z walidacji modelu przed mostem (za długi tekst, wartość złego typu w
  JSON-ie): wtedy odpowiedź to `ApiResponse` z `message` „Invalid request; nothing was saved” i polami w `errors`
  (`shortName: …`), zamiast `ValidationProblemDetails` bez `saved`. Inne endpointy zwracają ten błąd jak dotąd.

**Kredyt kupiecki (`allowTradeCredit`)** — `POST /api/customers` i `PUT /api/customers/{id}`
(`GET /api/documents/capabilities` → `customerTradeCredit`: `create`, `update`). Ustawia w kartotece „Zezwalaj na kredyt
kupiecki” (`Podmiot.ZezwalajNaKredytKupiecki`). Bez tej zgody nexo nie pozwala dodać na dokumencie nabywcy płatności
odroczonej z terminem, np. Przelew 14 dni (`CzyMoznaDodacPlatnosc`).

```bash
curl -X PUT http://localhost:5000/api/customers/77 \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "allowTradeCredit": true }'
```

- `POST`: `true` ustawia zgodę; `false` albo brak pola nic nie zapisuje (kartoteka ma to, co nexo daje nowemu kontrahentowi).
  `PUT`: `true` albo `false`; brak pola nic nie zmienia.
- Most sprawdza wartość tuż przed `Zapisz()` (`400`, nic nie zapisane) i odczytuje ją z bazy po zapisie: odpowiedź podaje
  zapisaną wartość w `allowTradeCredit`. Gdy nexo jej nie zachowa, odpowiedź to `500` z kartoteką w `data`.
- Nexo odmawia `false`, gdy kontrahent ma domyślną formę płatności odroczonej (`400` z komunikatem nexo). Zmiana wymaga
  w nexo uprawnienia „Przyznawanie limitu kredytowego” dla operatora mostu.
- Limit kredytu to osobne pole `tradeCreditLimit` (niżej, „Rachunek, terminy, limit, VAT”).

### Kontrahent po NIP i duplikaty kartotek

NIP porównywany jest po normalizacji po obu stronach: tylko litery i cyfry (bez spacji, `-`, `.`, `/`), wielkość liter bez
znaczenia, prefiks `PL` przed dziesięcioma cyframi pomijany (`PL 123-456-78-90` = `1234567890`; inne numery UE zostają z prefiksem kraju). Tak samo
porównują `GET /api/customers/by-nip/{nip}`, kontrola duplikatu w `POST` i `PUT /api/customers`, klient zamówienia po
`customerNIP` i kontrahent płatności po `contractorNIP` (`GET /api/documents/capabilities` → `customerNipNormalized`).

- `by-nip`: `200` z jedyną kartoteką o tym NIP albo, gdy jest ich kilka, z jedyną aktywną (`message` wymienia pominięte
  nieaktywne). `409`, gdy kilka kartotek ma ten NIP i nie dokładnie jedna jest aktywna: `data` to lista wszystkich
  (`id`, `symbol`, `shortName`, zapisany `nip`, `isActive`), most żadnej nie wybiera. Pusty NIP: `400`.
- `POST`: NIP, który ma już jakakolwiek kartoteka (także nieaktywna), daje `409`; kartoteka dostaje NIP po normalizacji.
- Dokumenty (FS, ZK, FZ, korekty bez oryginału, paragon imienny, zaliczkowa, VAT marża, WZ, PZ, ZD, oferty):
  kontrahent po `id` albo NIP-ie tą samą regułą (WZ i PZ także po `contractorSymbol`); nieznane `id`, NIP albo symbol bez
  kartoteki albo z kilkoma daje `400`, nic nie jest zapisywane (wcześniej dokument szedł bez kontrahenta albo z pierwszą kartoteką). `id` i NIP wysłane razem muszą
  wskazywać tę samą kartotekę (NIP po normalizacji); inaczej `400` „…: contractor N has NIP X, not Y”, nic nie jest
  zapisywane. Wcześniej `id` wygrywało bez słowa, a NIP innej kartoteki był pomijany. BP/BW (`settlements`) przyjmują
  tylko jedno z nich, jak dotąd. Gdy nexo odmówi ustawienia
  znalezionego kontrahenta na FS, WZ lub PZ (np. nieaktywny albo zablokowany), dokument dostaje `400` z komunikatem nexo.
- Kilka kartotek z jednym NIP-em nie zawsze jest duplikatem: gmina i jej jednostki mogą mieć wspólny NIP (Podmiot3 w
  KSeF). Przed dezaktywacją sprawdź, czy to ten sam nabywca.

**Edycja kartoteki (`PUT /api/customers/{id}`)** — zapisuje tylko wysłane pola (`customerUpdateFields`): `shortName`,
`fullName`, `nip`, `regon`, `allowTradeCredit`, `email`, `phone`, `website`, `address`, `isActive`, `bankAccount`,
`paymentTermSales`, `paymentTermPurchase`, `tradeCreditLimit`, `maxCreditPaymentTerm`, `euTaxId`, `isEuTaxpayer`,
`alwaysUseEuVat`, `vatDeductible`, `agriculturalProducer`, `displayMessage`, `messageText`, `notes`, `isOneTime`,
`loyaltyProgramParticipant`. `sun`, `contractorType`, `bankName` i `documentBlock` dają `400` z powodem.

```bash
curl -X PUT http://localhost:5000/api/customers/102480 \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "email": "biuro@firma.pl",
    "phone": "+48 600 100 200",
    "address": { "street": "Polna", "buildingNumber": "1", "city": "Łódź", "postalCode": "90-001" }
  }'
```

- `email`, `phone`, `website` stają się podstawowym kontaktem danego rodzaju; poprzedni podstawowy (inny) zostaje na
  kartotece jako dodatkowy, nic nie jest kasowane. Telefon zapisany tylko w polu `Telefon` kartoteki (bez kontaktu) też
  zostaje jako dodatkowy kontakt. E-mail i strona różniące się tylko wielkością liter to ten sam kontakt. Pusta wartość:
  `400` (most nie czyści kontaktów).
- `address`: główny adres, zmieniane są tylko wysłane pola (`street`, `buildingNumber`, `apartmentNumber`, `city`,
  `postalCode`, `postOffice` — poczta, gdy jest w innej miejscowości — i `country`). Kartoteka bez adresu głównego
  wymaga `city` i `postalCode`; nowy adres dostaje kraj Polska, chyba że wysłano `country`. Adres trzymany w nexo
  liniami (bez szczegółów albo z liniami poprawionymi ręcznie) da się tylko zastąpić w całości: `buildingNumber`,
  `city`, `postalCode` oraz `street`, `apartmentNumber` i `postOffice`, jeśli adres je ma (adres wiejski bez ulicy:
  „Wysoka 12”); inaczej `400` z obecnymi liniami w komunikacie. Most sprawdza przed zapisem, czy nexo przepisał linie
  z nowych szczegółów; jeśli nie (szczegóły adresu wypełniane ręcznie), `400` i nic nie jest zapisane.
- `isActive: false` dezaktywuje kartotekę (w nexo wymaga uprawnienia „Aktywacja i dezaktywacja” klientów).
- `nip`: zapisywany po normalizacji i tylko wtedy, gdy się zmienia; NIP innej kartoteki daje `409` z listą w `data`.
- Każde zapisane pole most sprawdza na kartotece tuż przed `Zapisz()` (`400`, nic nie zapisane) i odczytuje z bazy po
  zapisie: gdy nexo go nie zachowa, odpowiedź to `500` z kartoteką w `data` i polem w `errors`.
- `saved` w odpowiedzi `PUT` i `POST`: `false` — nic nie zostało zapisane (każde `400`, także z walidacji modelu, `404`,
  `409` i `validateOnly`);
  `true` — zapisane (`200`/`201`, albo `500` „zapisane, ale nie tak, jak w żądaniu”: popraw kartotekę w Subiekcie);
  brak pola przy nieoczekiwanym `500` — nie wiadomo, sprawdź kartotekę `GET`-em.
- Pole, którego model `PUT` nie zna (np. literówka `validate_only`, także w `address`), daje `400` z jego nazwą, zamiast
  zostać pominięte przy zapisie reszty.
- `validateOnly: true`: most ustawia i sprawdza wszystko jak przy zapisie, pyta nexo, czy zapisałby kartotekę
  (`MoznaZapisac`; „nie” → `400` z komunikatami nexo, brak odpowiedzi nexo → `500`), i niczego nie zapisuje: `200` z
  kartoteką taką, jaka byłaby po zapisie. Starszy most to pole pomija i zapisuje, więc najpierw sprawdź, czy
  `GET /api/documents/capabilities` ma `customerUpdateValidateOnly: true`.

**Rachunek, terminy, limit, VAT** (`PUT /api/customers/{id}`; w `POST` te same pola, które różnią się od domyślnych):

```bash
curl -X PUT http://localhost:5000/api/customers/102480 \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "bankAccount": "PL61 1090 1014 0000 0712 1981 2874", "paymentTermSales": 14, "validateOnly": true }'
```

- `bankAccount`: NRB (26 cyfr, z `PL` albo bez) albo IBAN; spacje i `-` dozwolone, cyfry kontrolne sprawdzane przed nexo.
  Konto staje się podstawowym (`RachunekPodstawowy`): istniejące konto kartoteki z tym numerem (nieaktywne zostaje
  aktywowane) albo nowe, dodane metodą nexo `DodajRachunekBankowy` (aktywne, w walucie systemowej, z nazwą oddziału
  banku z katalogu banków, tak jak w Subiekcie). Poprzednie podstawowe zostaje na kartotece; nic nie jest kasowane ani
  dezaktywowane. Gdy kartoteka dochodzi do dwóch kont, nexo sam aktywuje nieaktywne konto podstawowe
  (`RachunekOfWlascicielAdded`); jeśli ma zostać nieaktywne, zdezaktywuj je potem w Subiekcie. Kartoteka z
  jednym kontem, które nie jest podstawowe, dostaje `400`: najpierw wyślij numer tego konta (zostanie podstawowym) albo
  ustaw podstawowe w Subiekcie. Nexo sprawdza, czy ten numer ma aktywne konto innego kontrahenta
  (`IstniejeRachunekOTymSamymNumerzeBlad`, z nazwą i NIP-em tamtych kartotek); czy to blokuje zapis, nie jest jeszcze
  sprawdzone na bazie: `validateOnly` pokaże komunikat nexo. `bankName` daje `400`, bo bank to w nexo osobna
  kartoteka (`PodmiotBankowy`).
- `paymentTermSales` / `paymentTermPurchase`: domyślny termin płatności dokumentów sprzedaży / zakupu w dniach (0–999).
- `tradeCreditLimit`: limit kredytu kupieckiego (≥ 0, dwa miejsca po przecinku) w **walucie limitów kartoteki**
  (`WalutaLimitow`), która może być inna niż PLN, np. EUR: most jej nie zmienia, więc sprawdź ją `GET`-em przed
  wysłaniem kwoty. Tylko kartoteka bez waluty limitów dostaje przy limicie > 0 walutę systemową. Wymaga w nexo
  uprawnienia do limitów kredytowych. `maxCreditPaymentTerm`: najdłuższy termin płatności w kredycie kupieckim (dni,
  0–999).
- `euTaxId`: NIP UE, zapisywany jako litery i cyfry wielkimi literami (także w `POST`); ustawia też „Podatnik UE”. `isEuTaxpayer: true`
  wymaga NIP UE (wysłanego albo na kartotece), `false` przy NIP UE na kartotece: `400` (most go nie kasuje).
  `alwaysUseEuVat: true` wymaga NIP UE.
- `vatDeductible`, `agriculturalProducer` (nexo odmawia w wersji bez tej funkcji), `isOneTime`,
  `loyaltyProgramParticipant` (`true` dopisuje domyślny program lojalnościowy), `notes` (256 znaków), `messageText`
  (2000 znaków) i `displayMessage` (`true` wymaga tekstu). Pusty tekst: `400` (most nie czyści pól).

Pierwsze użycie na produkcji: sprawdź `customerUpdateValidateOnly: true` w capabilities; jedna kartoteka, najpierw
`GET /api/customers/{id}` (także waluta limitów, gdy wysyłasz `tradeCreditLimit`), potem `PUT` z `validateOnly: true`,
potem ten sam `PUT` bez niego z jednym polem naraz, po każdym `GET` i porównanie. Przy pierwszej odpowiedzi innej niż
`200` zatrzymaj się i patrz na `saved`: `false` — nic się nie zmieniło, popraw żądanie; `true` — zapisane, ale nie tak,
jak chciałeś: popraw kartotekę w Subiekcie; brak — sprawdź kartotekę `GET`-em. Szczegóły:
`docs/BRIDGE-EDIT-CAPABILITIES.md` §3.3.

Scalanie duplikatu z dokumentami: skopiuj brakujące dane na kartotekę, którą zostawiasz (`PUT`), a duplikat
dezaktywuj (`PUT` z `isActive: false`); `by-nip` zwraca wtedy aktywną kartotekę. SDK 62 ma „Połącz klientów”
(`IPodmioty.Dolacz`), ale łączenie usuwa dołączane kartoteki, a nexo nie usuwa kartoteki użytej na dokumentach.

### Odmowa zamiast cichej zmiany

Żądanie utworzenia dokumentu, którego most nie wykona dokładnie tak, jak je wysłano, kończy się `400` z nazwą pola w
`errors`, zanim cokolwiek zostanie zapisane. Do 30.12.2026 most pomijał takie pole albo pozycję, zapisywał resztę i
odpowiadał `201`. Pole pominięte, puste albo `false` znaczy to, co dotąd: wartość domyślną. Nazwy `sales-invoice`,
`receipt`, `customer-order`, `purchase-invoice`, `advance-invoice`, `vat-margin-invoice` i `realize-orders` to
`POST /api/documents/…` (w tabelach `/api/documents/…` znaczy tylko te ścieżki), `wz`, `pz`, `rw`, `pw` to
`POST /api/warehouse-documents/…`.

#### Przed wdrożeniem: zmiany w kliencie migracji ILUO

Najpierw wdróż poprawionego klienta migracji ILUO, dopiero potem ten most. Dotychczasowy most przyjmuje poprawione żądania,
więc odstęp między wdrożeniami nie szkodzi. W odwrotnej kolejności import staje na `400` przy każdym takim dokumencie.

1. **Jedna cena na pozycji dokumentu liczonego od netto** (`sales-invoice`, `receipt`). Z `calculatePricesFromGross: false`
   klient wysyła samo `priceNet`; `priceNet` razem z `priceGross` → `400`
   `items[0]: send priceNet or priceGross, not both.` Dotąd `sales-invoice` brał wtedy brutto, a `receipt` netto, więc na
   kilku fakturach od netto porównaj grosze z ILUO. Od brutto (`calculatePricesFromGross: true`) nic się nie zmienia: samo
   `priceGross` albo obie ceny, liczy się brutto.
2. **Bez NIP-u na paragonie z `type: 0`** (`receipt`). `customerNIP` → `400` `customerNIP: not applied by POST
   /api/documents/receipt with type Regular; leave it out.` Dotąd most pomijał NIP bez słowa. Klient ma nie wysyłać pola albo
   wysłać `type: 1`: powstaje wtedy paragon imienny na tego kontrahenta, a to osobna decyzja.

Żądania WolfFire (`/api/customer-orders`, `shop-sale`, `realize-orders`) nie wymagają zmian. Żądań obu klientów pilnują
testy `ClientPayloadTests` i `ClientPayloadContractTests`: zmień je razem z klientem.

#### Czego most odmawia

**Magazyn, waluta, pozycje i kontrahent**

| Co wysłano | Gdzie | `errors` |
|---|---|---|
| Nieznany magazyn dokumentu | wszystkie powyższe, `rw/from-order`, `/api/orders/supplier`, import e-Faktur (`import`, `import-pending`: cały przebieg) | `warehouseSymbol: warehouse MAG9 not found.` |
| Waluta inna niż PLN | `/api/documents/…` poza `realize-orders`, `/api/orders/supplier`, `/api/orders/offers`, KP/KW | `currency: EUR is not applied by POST …` |
| Pozycja bez produktu | jw. bez KP/KW oraz `/api/offers`: potrzebne `productId` albo `productSymbol`; `wz`, `pz`, `rw`, `pw`: może być samo `productEan` | `items[1]: productId or productSymbol is required …` |
| Nieznany produkt, jednostka spoza karty, pozycja, której nexo nie dodało | każdy dokument z pozycjami | `items[1].productId: product 5 not found.`, `items[1].unit: opak is not a unit of product A.` |
| `priceNet` razem z `priceGross` | `/api/documents/…`, `/api/orders/…`; `sales-invoice` i `receipt` z `calculatePricesFromGross` biorą brutto | `items[1]: send priceNet or priceGross, not both.` |
| Rabat pozycji (`discountPercent` różny od 0) | `/api/documents/…`, `/api/orders/supplier`; `/api/orders/offers` i `/api/offers` go zapisują (0–100) | `items[1].discountPercent: not applied by …` |
| `name`, `description`, `vatRate`, `warehouseSymbol` pozycji | `/api/documents/…`, `/api/orders/…`; wyjątki: `vatRate` zapisują `sales-invoice` i `receipt`, `warehouseSymbol` pozycji `sales-invoice` | `items[1].name: not applied by …` |
| Nieznany kontrahent | każdy dokument z kontrahentem, od teraz także `wz`, `pz`, `/api/orders/supplier`, `/api/orders/offers`, `/api/offers` | `customerId: contractor 77 not found.` |

**Pola nagłówka, których endpoint nie zapisuje** (`notes: not applied by …; leave it out.`)

| Endpoint | Odmawiane pola |
|---|---|
| `receipt` z `type` innym niż `1` (imienny) | `customerId`, `customerNIP` |
| `customer-order` | `paymentMethodId`, `paymentMethod`, `isDeferredPayment`, `dueDate`, `saleDate`, `statusId`, `calculatePricesFromGross` |
| `purchase-invoice` | jak `customer-order`; `notes`, gdy `type` to 1, 2, 4, 10 albo 11 |
| `advance-invoice` | `orderId`, `advanceAmount`, `advancePercentage`, `paymentMethod`, `notes` |
| `vat-margin-invoice` | `paymentMethodId`, `paymentMethod`, `isDeferredPayment`, `dueDate`, `statusId`, `calculatePricesFromGross`, `notes` |
| `/api/orders/supplier` | `paymentMethod`, `expectedDeliveryDate` |
| `/api/orders/offers` | `validUntil` |
| `/api/offers` | `salesRepId` |
| `wz`, `pz`, `rw`, `pw` | `targetWarehouseSymbol`, `operationDate`, `externalDocumentDate`; na pozycji `batchNumber`, `serialNumber`, `expirationDate`, `productionDate`, `sourceLocation`, `targetLocation`. `wz` także `relatedDocumentNumber`, a `rw` i `pw` także `relatedDocumentNumber`, `contractorId`, `contractorNIP`, `contractorSymbol` |

**Zawsze `400`:** `POST /api/payments/cash/kp` i `/kw` (most nie zapisuje kwoty operacji kasowej; BP i BW działają) oraz
`POST /api/customer-orders/{id}/close` (wcześniej `200` bez zamknięcia zamówienia; zamknij je w Subiekcie).

- `sales-invoice`: `saleDate`, której nexo nie przyjmie → `400`; wcześniej faktura powstawała z inną datą.
- `/api/documents/…`, `/api/orders/…` i `/api/offers` porównują `productSymbol` dokładnie, z wielkością liter. Wyjątek to
  `sales-invoice`: gdy żadna karta nie ma dokładnie takiego symbolu, bierze jedyną, która różni się tylko wielkością liter; kilka takich kart → `400`. Z
  `warehouseSymbol` symbol musi być dokładny także tam, bo tak szuka go kontrola stanu przed fakturą.
- `pz`: `relatedDocumentNumber`, którego nexo nie przyjmie → `400`.
- Klucz API z `DefaultWarehouse`, którego nie ma w nexo, nie utworzy dokumentu z podanym `branchSymbol` (`400`).
- `POST /api/customer-orders` działa jak dotąd, także z `currency`.

### Utworzenie faktury sprzedaży

```bash
curl -X POST http://localhost:5000/api/documents/sales-invoice \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "type": 1,
    "customerNIP": "1234567890",
    "warehouseSymbol": "MAG",
    "items": [
      { "productSymbol": "TOWAR001", "quantity": 5, "priceNet": 100.00 }
    ]
  }'
```

**Forma faktury (`invoiceForm`)** - tylko `POST /api/documents/sales-invoice` i `POST /api/documents/shop-sale` (FS) (`GET /api/documents/capabilities` → `invoiceForm`):
`"Papierowa"` (faktura papierowa, niepodlegająca wysyłce do KSeF) albo `"KSEF"`, bez względu na wielkość liter. Most ustawia
`Dokument.FormaFaktury` tuż przed `Zapisz()` i odczytuje ją z powrotem; gdy faktura nie przyjmuje formy (`OkreslaFormeFaktury`
= false) albo Nexo zostawia inną, zwraca 400 i nic nie zapisuje (numer podany wprost wraca do serii). Bez pola - forma domyślna
Nexo. Inne endpointy odmawiają wartości pola (400); jawne `"invoiceForm": null` nie prosi o nic i przechodzi wszędzie. KFS do
papierowej FS (korekta istniejącego dokumentu) dostaje `Papierowa` w ten sam sposób. Odpowiedź z dokumentem (`POST` FS, `GET /api/documents/{id}`) podaje `invoiceForm`
i nazwę statusu KSeF w `ksefStatus.status` (np. `DoWyslania`, `NiePodlegaWysylce`). `GET /api/documents/{id}` podaje też numer KSeF
faktury sprzedaży albo zakupu w `ksefStatus.ksefNumber` (`null`, dopóki KSeF go nie nada). Dla importu historycznych FS (migracja
ILUO), żeby nie trafiły do kolejki wysyłki KSeF w Subiekcie.

**Rozszerzenie numeru (`documentNumberExtension`)** - tylko `POST /api/documents/sales-invoice`, tylko razem z `documentNumber`
(`GET /api/documents/capabilities` → `documentNumberExtension`). To ręczne rozszerzenie numeru z Nexo, np. `IT` w FS 2025/03/2/IT
(`NumerWewnetrzny.RozszerzenieNumeru`), a nie seria oddziału. Nexo liczy numery osobno dla każdego rozszerzenia, więc FS 2025/03/2
i FS 2025/03/2/IT mogą istnieć obok siebie. Most przyjmuje 1-4 litery lub cyfry wielkimi literami (tak, jak Nexo je zapisuje), bez `/`
i spacji. Rezerwuje `ZarezerwujNumer(numer, rozszerzenie)`, sprawdza numer po rezerwacji i jeszcze raz tuż przed `Zapisz()`.
Gdy rejestr numeracji nie pozwala rozszerzać numerów (`MoznaRozszerzycNr`), Nexo odmówi numeru albo pokaże numer bez
rozszerzenia, kończy się to 400 i nic nie jest zapisane; numer nigdy nie jest brany bez rozszerzenia. Inne endpointy, także
`POST /api/documents/receipt`, odmawiają pola (400). `GET /api/documents/{id}` podaje rozszerzenie w `numberExtension`.

**Zarezerwowany numer po odmowie** - `documentNumber` (`sales-invoice`, `receipt`) i `reserveNumber` wszędzie, gdzie most go
stosuje: `sales-invoice`, `receipt`, `customer-order`, `purchase-invoice`, `realize-orders`, WZ, PZ, RW, `rw/from-order`, PW,
MM, `POST /api/offers` oraz zlecenia montażu i demontażu (`/api/assembly`). Numer wraca do serii (`ZwolnijNumer`) tylko wtedy,
gdy dokument na pewno nie został zapisany: odmowa po rezerwacji (pozycja, kontrahent, data) albo `Zapisz()` zwróciło `false`.
Numer zapisanego dokumentu nigdy nie wraca.

**Numer, gdy `Zapisz()` rzuci wyjątek** (np. timeout SQL po zatwierdzeniu transakcji) - wynik jest nieznany, więc numer
zostaje zarezerwowany. `sales-invoice`, `receipt`, `customer-order` i `purchase-invoice` odpowiadają wtedy `500` bez `saved`,
z komunikatem „the outcome is unknown” i numerem w `errors` (`number: FS 2024/06/24 (kept)`); odpowiedzi pozostałych
endpointów poza montażem się nie zmieniły i numeru nie podają. Przed ponowieniem sprawdź `GET /api/documents/by-number/{numer}` (`/` jako
`%2F`); bez numeru — listę dokumentów. Wcześniej FS i PA z komunikatami walidacji po wyjątku dostawały `400`; teraz każdy
wyjątek z `Zapisz()` to na tych czterech endpointach `500`. Montaż i demontaż (`/api/assembly/assemble`, `disassemble`,
`from-order-line`) dają po wyjątku `400` tylko z komunikatami walidacji nexo, tak jak RW; bez nich `500` z „the outcome is
unknown” i identyfikatorem błędu, ale bez numeru. Przed ponowieniem poszukaj zlecenia w `GET /api/assembly?dateFrom=&dateTo=`.

### Utworzenie paragonu

```bash
curl -X POST http://localhost:5000/api/documents/receipt \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "warehouseSymbol": "MAG",
    "items": [
      { "productSymbol": "TOWAR001", "quantity": 2, "priceGross": 123.00 }
    ]
  }'
```

### Płatność faktury sprzedaży i paragonu

`POST /api/documents/sales-invoice` i `POST /api/documents/receipt` dodają płatność, o którą prosi klient
(`GET /api/documents/capabilities` → `requestedPayment`). Bez formy płatności nic się nie zmienia: nexo dodaje swoją płatność
domyślną (domyślne warunki nabywcy albo domyślną formę natychmiastową).

```bash
curl -X POST http://localhost:5000/api/documents/sales-invoice \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "type": 1,
    "customerId": 77,
    "warehouseSymbol": "MAG",
    "issueDate": "2022-02-08",
    "paymentMethodId": 2,
    "dueDate": "2022-02-24",
    "items": [ { "productSymbol": "TOWAR001", "quantity": 5, "priceNet": 100.00 } ]
  }'
```

- Forma: `paymentMethodId` albo `paymentMethod` (dokładna nazwa formy z nexo, bez względu na wielkość liter); aktywna, z typem
  płatności dla sprzedaży (`GET /api/dictionary/payment-methods`). Rodzaj wynika z formy: forma odroczona (np. Przelew) daje
  płatność odroczoną, natychmiastowa (np. Gotówka) płatność natychmiastową. `isDeferredPayment` jest opcjonalne i musi się
  zgadzać z formą.
- Termin, tylko dla formy odroczonej: `dueDate` albo `dueDays` (0–3650). Nexo liczy dni od daty odniesienia (wystawienia albo
  sprzedaży). Bez terminu obowiązuje termin formy (może to być harmonogram kilku rat).
- Odmowa `400`, nic nie jest zapisane i most nie dodaje w zamian płatności domyślnej: nieznana, nieaktywna albo niesprzedażowa
  forma; nazwa pasująca do kilku aktywnych form; `isDeferredPayment` sprzeczne z formą; forma natychmiastowa z terminem po dacie
  wystawienia; forma, której nexo nie pozwala dodać (`CzyMoznaDodacPlatnosc`: np. odroczona bez nabywcy albo nabywca bez
  zgody na kredyt kupiecki); harmonogram rat przy podanym terminie; płatność, którą nexo ma tuż przed zapisem, inna niż
  żądana (forma, rodzaj, kwota do zapłaty, termin).
- `isDeferredPayment: true`, `dueDate` albo `dueDays` bez formy → `400` (wcześniej były po cichu pomijane). `dueDays` w
  `customer-order`, `purchase-invoice` i `vat-margin-invoice` → `400`.
- Odpowiedź `201` podaje `payments` i `settlement` odczytane z bazy po zapisie (kształt jak w `GET /api/documents/{id}`)
  oraz `dueDate`, `paymentDays`, `isPaid` i `isOverdue` wyliczone z nich.

### Sprzedaż sklepu: FS albo PA bez ZK, z kluczem idempotencji

```bash
curl -X POST http://localhost:5000/api/documents/shop-sale \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "referenceKey": "wfshop:1234:1",
    "documentType": "FS",
    "customerId": 77,
    "warehouseSymbol": "MG",
    "saleDate": "2026-12-01",
    "items": [ { "productId": 10, "quantity": "2", "priceGross": "12.30", "itemRef": "line-1" } ],
    "payment": { "methodId": 5, "status": "paid" },
    "invoiceForm": "KSEF",
    "externalNumber": "ABCDEF"
  }'

# wynik niepewny (timeout, 500): najpierw odczyt po kluczu, potem ewentualne ponowienie
curl http://localhost:5000/api/documents/by-reference/wfshop%3A1234%3A1 -H "Authorization: Bearer your-api-key"
```

- Klucz trafia do `Dokument.NumerReferencyjny`. Ten sam klucz z tym samym typem i nabywcą (przy PA: bez nabywcy) daje
  `200` z `replayed: true` i tym samym dokumentem; inny typ albo nabywca daje `409`. Drugi dokument nie powstaje.
- „Wszystko albo nic”: nieznany produkt, magazyn albo forma płatności, inna cena po `Przelicz()` (rabat, promocja,
  cena sztywna), brak stanu albo odmowa `Zapisz()` dają `422` z listą przyczyn, bez zapisu i bez zużycia numeru.
- `sales-invoice` i `receipt` działają jak dotąd. Pełny kontrakt: [docs/shop-sale.md](docs/shop-sale.md).

### Dokumenty magazynowe (WZ / PZ / RW / PW / MM)

```bash
curl -X POST http://localhost:5000/api/warehouse-documents/pw \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "warehouseSymbol": "MG",
    "issueDate": "2026-05-06T00:00:00",
    "notes": "Import z systemu zewnetrznego",
    "items": [
      { "productSymbol": "TOWAR001", "quantity": 4.0, "unit": "szt.", "priceNet": 16.05 },
      { "productEan": "5901234123457", "quantity": 10.0, "priceNet": 25.00 }
    ]
  }'
```

Na PZ i PW `priceNet` to cena netto, z jaką pozycja zostanie zapisana: most zdejmuje z niej rabat, który nexo nalicza samo
(kontrahent, cennik). Gdy nexo mimo to wylicza inną cenę, odpowiedzią jest `400` i nic nie jest zapisywane; `errors`
podaje pozycję (`items[i]`), cenę żądaną, cenę z nexo i rabat. Cena do 2 miejsc po przecinku musi się zgadzać co do
grosza; dokładniejszą nexo może zaokrąglić (najwyżej o pół grosza), o czym mówi `message`. Dokument
liczony od brutto zaokrągla dwa razy, więc cenę z większą liczbą miejsc może odrzucić. Pozycja bez `priceNet`
dostaje cenę i rabat z nexo.

Dla RW ceny mogą być ignorowane — system wycenia rozchód wg metody FIFO/LIFO/średniej ważonej skonfigurowanej w Nexo.

WZ, PZ, RW i PW odmawiają (`400`, dokument nie powstaje) nieznanego magazynu, pozycji, której nie da się dodać, i każdego
pola, którego nie zapisują: lista w „Odmowa zamiast cichej zmiany”. Kontrahenta mają tylko WZ i PZ (`contractorId`,
`contractorNIP` albo `contractorSymbol`); nieznany albo odrzucony przez nexo → `400`.

### Przesunięcie międzymagazynowe (MM)

`POST /api/warehouse-documents/mm` z `warehouseSymbol` (magazyn, z którego towar schodzi) i `targetWarehouseSymbol`
(magazyn, na który trafia), opcjonalnie `branchSymbol`, `issueDate`, `notes`, `reserveNumber`. Most zakłada
przesunięcie jednokrokowe: MMP i powiązane z nim MMW zapisuje jeden `Zapisz()` (oba dokumenty albo żaden), więc po
jednym wywołaniu towar jest na magazynie docelowym, bez ręcznego MMP w Subiekcie.

- Wszystko albo nic, `422` i `saved: false`: brak `targetWarehouseSymbol`, ten sam magazyn po obu stronach, nieznany
  symbol magazynu (bez zastępowania magazynem z konfiguracji), uwagi dłuższe niż 4 000 znaków, każda pozycja, której Nexo
  nie dodał (wszystkie z indeksem w `items`, żadna nie jest pomijana), odmowa `Zapisz()`.
- `400` jak dotąd: walidacja modelu (brak `warehouseSymbol`, uwagi ponad 2 000 znaków modelu, brak pozycji), za mało
  towaru na magazynie źródłowym, nieznany produkt albo jednostka, oddział spoza klucza.
- `issueDate` trafia na oba dokumenty w obie daty, przed numerem: `DataWprowadzenia` (data, według której nexo wystawia,
  numeruje i księguje dokument) i `DataWydaniaWystawienia`. Bez `issueDate` obie daty to dzień wywołania.
- `201`: `issue` (MMW) i `receipt` (MMP) z id, numerem, magazynami, oddziałem, `entryDate` (`DataWprowadzenia`),
  `issueDate` (`DataWydaniaWystawienia`), uwagami i pozycjami odczytanymi z bazy po zapisie (ilość na symbol), `oneStep`,
  `requestedLines`; na górze `entryDate` i `issueDate` z MMP. Z datą żądania porównuj `entryDate`. Most porównuje oba
  dokumenty z żądaniem (pozycje na symbol, magazyny, uwagi, obie daty, znacznik jednokrokowy). Różnica przed zapisem:
  `500` z `saved: false`; po zapisie: `500` z `saved: true` i listą w `differences`. Wtedy zatrzymaj serię i przeczytaj
  oba dokumenty.

### Jednostki miary na pozycjach

Pole `unit` na pozycji jest opcjonalne — brak = domyślna jednostka sprzedaży/zakupu produktu. Gdy podane, ilość jest
interpretowana **w tej jednostce** (SDK `Pozycje.Dodaj(asortyment, ilosc, JednostkaMiaryAsortymentu)`), a nieznana
jednostka kończy się `400` z indeksem pozycji i symbolem produktu, na każdym dokumencie z pozycjami. W odpowiedzi każda pozycja ma `unit`,
`quantityInBaseUnit` (ilość w jednostce magazynowej) i `baseUnit`. Jednostki produktu (z przelicznikami) są w
`GET /api/products/{id}` (`units`) i zarządzane przez `POST/DELETE /api/products/{id}/units`.

```json
{ "productSymbol": "NIC-CZERWONA", "quantity": 250, "unit": "m", "priceNet": 0.12 }
```

### Zlecenia montowania (ZPM) — kompletacja

```bash
# ile kompletów da się zmontować z bieżących stanów składników
curl "http://localhost:5000/api/assembly/max-quantity?productSymbol=ZESTAW-01&warehouseSymbol=MG" -H "Authorization: Bearer your-api-key"

# zlecenie montowania 5 szt. (składniki z definicji kompletu w Nexo; PW/RW generuje SDK wg konfiguracji)
curl -X POST http://localhost:5000/api/assembly/assemble -H "Content-Type: application/json" -H "Authorization: Bearer your-api-key" \
  -d '{ "productSymbol": "ZESTAW-01", "quantity": 5, "warehouseSymbol": "MG", "componentsWarehouseSymbol": "MG" }'

# montaż z datą wsteczną: ZPM zrealizowane w RW składników i PW kompletu (bez apply = próba, nic nie zapisuje)
curl -X POST http://localhost:5000/api/assembly/realize -H "Content-Type: application/json" -H "Authorization: Bearer your-api-key" \
  -d '{ "kitSymbol": "ZESTAW-01", "quantity": 10, "warehouseSymbol": "MG", "issueDate": "2024-11-17", "apply": false }'

# montaż z własnym składem i kluczem idempotencji (bez apply = próba); po timeoucie albo 500 najpierw odczyt po kluczu
curl -X POST http://localhost:5000/api/assembly/production -H "Content-Type: application/json" -H "Authorization: Bearer your-api-key" \
  -d '{ "referenceKey": "wfpp:1234:1", "kitId": 10, "quantity": 15, "warehouseSymbol": "MG", "composition": "list",
        "components": [ { "productId": 11, "quantityPerKit": "1", "unit": "szt" }, { "productId": 12, "quantityPerKit": "0.024", "unit": "mb" } ],
        "apply": false }'
curl http://localhost:5000/api/assembly/by-reference/wfpp%3A1234%3A1 -H "Authorization: Bearer your-api-key"

# braki składników dla istniejącego zlecenia / montaż z pozycji zamówienia od klienta
curl http://localhost:5000/api/assembly/1234/shortages -H "Authorization: Bearer your-api-key"
curl -X POST http://localhost:5000/api/assembly/from-order-line -H "Content-Type: application/json" -H "Authorization: Bearer your-api-key" \
  -d '{ "orderId": 5120, "lineId": 9001, "warehouseSymbol": "MG" }'
```

`POST /api/assembly/disassemble` tworzy ZPR (rozmontowanie). Jednostki i składniki kompletu produktu:
`GET/POST/DELETE /api/products/{id}/units`, `PUT .../units/base`, `PUT .../units/defaults`, `GET/POST/DELETE /api/products/{id}/components`.

### EAN, kontrahenci `full=true`, realizacja ZK, delta dokumentów

- `GET /api/products/{id}`: `ean` = podstawowy kod kreskowy jednostki podstawowej (z fallbackiem), `eanUnitSymbol`,
  `barcodes[]`; `units[].barcode` to nadal kod opakowania zbiorczego, kody jednostki są w `units[].primaryBarcode` /
  `units[].barcodes`. `isActive` = towar nie jest w koszu.
- `PUT /api/products/{id}` zapisuje `symbol` (unikalny; kartoteka zachowuje id), `name`, `description`, `ean`
  (+ `eanUnitSymbol`), `pkWiU`, `weight` (kg), `volume`;
  `priceNet`, `vatRate`, `isActive` → `400` (nic nie jest zapisywane). Odpowiedź ma `data.fieldResults[]`.
- `GET /api/customers?full=true&pageSize=100` zwraca pełną kartotekę na każdej pozycji (max `pageSize` 200).
- `GET /api/customer-orders/{id}`: `quantityRealized` / `quantityRemaining` / `reservedQuantity` z SDK
  (`StanRealizacjiZamowienia`, `IloscDoRealizacji`, `Rezerwacja`) + wartości w jednostce bazowej.
- `GET /api/documents?modifiedSince=2026-10-09T00:00:00%2B02:00&sortBy=modified_asc`: tylko dokumenty zmienione (nagłówek
  lub rozrachunek) od podanego czasu; lista ma `isCanceled`, `createdAt`, `modifiedAt`, `settlementModifiedAt`.
- `GET /api/documents/{id}` korekty faktury (`symbol` KFS albo KFZ) ma `correction.originalDocumentId`
  i `correction.originalDocumentNumber` (`DokumentKorygowany`; przy korekcie korekty: poprzednia korekta, a bez znanego
  dokumentu korygowanego obiekt z polami `null`). Pozostałe dokumenty mają `correction: null`.
- `GET /api/products?modifiedSince=2026-10-22T00:00:00%2B02:00&sortBy=modified_asc`: tylko towary ze zmienioną kartoteką
  (`Naglowek.Zmieniono`) od podanego czasu. Ceny w cennikach, stany i przeniesienie do kosza nie zmieniają kartoteki, więc
  okresowy pełny przelot listy zostaje. Lista i szczegóły mają `type` (z rodzaju nexo; filtr `type` działa), `kindName`,
  `isVariant`, `modelId` (id karty modelu `Asortyment.Model`), `modelSignature` (`Model.Sygnatura.PelnaSygnatura`),
  `groupId`, `createdAt`, `modifiedAt`.
- Szczegóły towaru: `additionalFeeProductId` to karta powiązanej opłaty dodatkowej (`Asortyment.AsortymentId`). Wcześniej
  to samo pole nazywało się `parentProductId`, choć nie jest rodzicem; wariant wskazuje model przez `modelId`.
  `customFlagId`, `relatedProductId`, `recServiceId`, `fundId` czytają nawigacje `FlagaWlasna`, `AsortymentPowiazany`,
  `UslugaRec`, `Fundusz` (wcześniej zawsze `null`).
- `POST /api/payments/*` z niepustym `documentIdsToSettle` → `400`. BP/BW rozliczają dokumenty przez `settlements`
  (niżej). KP i KW most nie tworzy wcale (zawsze `400`).
- Cache danych SDK między żądaniami tylko przez `ISferaService.GetTenantState` (per baza + operator + magazyn + oddział).

### Oddział dokumentu i jednostki organizacyjne

Dokument należy do jednostki organizacyjnej, w której go wprowadzono (`Dokument.MiejsceWprowadzenia`): centrali albo
oddziału. Za tą jednostką idzie seria numeracji.

- Dokumenty z `GET /api/documents` (wiersze listy), `GET /api/documents/{id}`, `GET /api/documents/by-number/{number}`,
  `GET /api/documents/{id}/associations` oraz dokumenty zwracane przez `POST` i `PATCH` mają:
  - `branchId`: id jednostki (`MiejsceWprowadzeniaId`), także centrali. `null`, gdy Nexo jej nie ma albo nie da się jej
    odczytać.
  - `branchSymbol`: symbol tej jednostki, np. `IT` albo symbol centrali. `null`, gdy `branchId` jest `null` albo jednostki
    nie ma wśród centrali i oddziałów.
  - `numberExtension` (teraz także na liście): ręczne rozszerzenie numeru, np. `IT` w FS 2026/02/1/IT. `null` bez
    rozszerzenia.
- Klucze są zawsze w JSON. Gdy wartości nie da się odczytać, pole ma `null`, a żądanie nie kończy się błędem.
- Rozszerzenie numeru i oddział to dwie różne rzeczy. `/IT` w numerze to `numberExtension`. Oddział to `branchId` i
  `branchSymbol`.
- `GET /api/documents?branchId=100001` zwraca tylko dokumenty tej jednostki. Dokument bez jednostki nie pasuje do żadnego
  `branchId`.
- Lista czyta `branchId` z wierszy dokumentów, które już wczytała, więc nie dociąga jednostki dla każdego wiersza. Symbole
  bierze z jednego odczytu jednostek na żądanie (dwa małe zapytania).

`GET /api/organization/branches` zwraca centralę (na początku) i wszystkie oddziały. `GET /api/organization/branches/{id}`
zwraca jedną z tych jednostek. Każda ma:

- `id` i `symbol`, ten sam co `branchSymbol` dokumentów.
- `name`: dla centrali nazwa skrócona mojej firmy, a bez niej pełna; dla oddziału `Oddzial.Nazwa`.
- `isHeadOffice`: `true` dla centrali.
- `parentId`: dla oddziału id centrali, dla centrali `null`.
- `address`: jedna linia. Najpierw `Adres.LiniaCalosc` z Nexo, a bez niej ulica z numerem oraz kod z miejscowością
  (albo linie adresu). `null` bez adresu. Centrala ma adres podstawowy mojej firmy, oddział `Oddzial.Adres`.
- `isActive`: Nexo nie ma flagi aktywności jednostek (nie ma takiej kolumny ani pola w SDK 62). Wcześniej most czytał
  nieistniejące pole `Aktywny` i zawsze zwracał `false`. Teraz zwraca `true`, poza oddziałem z datą usunięcia w nagłówku
  (`NaglowekEncji.Usunieto`). Centrala ma zawsze `true`.

Wcześniej endpoint zwracał tylko oddziały, bez centrali. `address` był tekstem encji („Entity (of type AdresOddzialu) …”),
a `parentId` zawsze `null`.

### Sposób dostawy zamówienia od klienta (ZK)

```bash
# słownik SposobyDostaw: id, name, isActive (false = sposób w koszu Subiekta)
GET /api/dictionary/delivery-methods

# ZK ze sposobem dostawy (id ze słownika)
POST /api/customer-orders   { "customerId": 123, "deliveryMethodId": 4, "items": [ ... ] }

# zmiana samego sposobu na istniejącym ZK (pozostałe pola i pozycje bez zmian)
PUT /api/customer-orders/4567   { "deliveryMethodId": 5 }
```

- Odpowiedzi `POST`, `PUT` i `GET /api/customer-orders/{id}` mają `deliveryMethodId` i `deliveryMethodName`
  (`Dokument.SposobDostawy`). Klucze są zawsze obecne; `null` znaczy, że ZK nie ma sposobu.
- `POST`: sposób jest ustawiany po nabywcy i odbiorcy, bo Subiekt wpisuje wtedy domyślny sposób odbiorcy albo
  konfiguracji. Nieznane albo nieaktywne `deliveryMethodId` nie blokuje zapisu: ZK powstaje bez sposobu, a `message`
  odpowiedzi to opisuje. Bez pola zostaje domyślny sposób Subiekta, jak dotąd.
- `PUT`: nieznane albo nieaktywne `deliveryMethodId` → `400`, nic nie jest zapisywane. Bez pola sposób się nie zmienia.
  Odmowę zapisu przez Subiekta zwraca `400` z błędami Sfery.
- Sposób z wymaganym numerem przesyłki daje na ZK tylko ostrzeżenie Subiekta, które nie blokuje zapisu.

### Powiązania dokumentu

`GET /api/documents/{id}` zwraca `relatedDocuments`: dokumenty, które nexo wiąże z tym dokumentem. Każdy wiersz ma
`id`, `number`, `symbol`, `date` i `relationType`:

- `related` — „Dokumenty powiązane” (np. RW i PW z produkcji, FS i jej WZ);
- `realizes` — dokumenty realizowane przez ten dokument;
- `realized-by` — dokumenty, które realizują ten dokument (np. RW i PW zlecenia ZM);
- `associates` — „Dokumenty skojarzone”, w których ten dokument jest główny;
- `associated-by` — „Dokumenty skojarzone”, w których ten dokument jest skojarzony.

Ten sam dokument może pojawić się raz w każdej relacji. Pusta lista oznacza dokument bez powiązań. Wcześniej pole
zawsze było `null`. Klucz z oddziałami nie widzi dokumentów spoza nich: brak dokumentu i dokument z innego oddziału dają
ten sam `404`, a powiązany dokument z innego oddziału znika z listy (`message` mówi, ile ich pominięto). Korekta
dokumentu z innego oddziału zachowuje `correction`, ale bez `originalDocumentId` i `originalDocumentNumber`.

### Powiązania pozycji dokumentu (`line-links`)

`GET /api/documents/{id}/line-links` (tylko odczyt) mówi dla każdej pozycji zapisanego dokumentu, które pozycje innych
dokumentów ona realizuje i które ją realizują, z którą pozycją handlową albo magazynową tworzy parę, jakie ma korekty
oraz jakie dostawy przyjęła albo z jakich wydała. Odpowiada przed zmianą PZ, FZ, WZ czy FS na pytanie: czy ta pozycja PZ
jest zafakturowana, którą pozycją FZ i czy jej towar już wyszedł.

```bash
curl -H "Authorization: Bearer your-api-key" "http://localhost:5000/api/documents/31/line-links?pageSize=100"
curl -H "Authorization: Bearer your-api-key" "http://localhost:5000/api/documents/31/line-links?lineId=9004"
```

```json
{ "success": true, "data": {
  "documentId": 31, "number": "PZ MG/2024/08/31", "symbol": "PZ", "branchSymbol": "DMs", "cancelled": false,
  "lineId": null, "page": 1, "pageSize": 100, "totalLines": 4, "hasNextPage": false,
  "lines": [ {
    "lineId": 9004, "lineNumber": 4, "productId": 504, "productSymbol": "MBCUDRH02960_10", "productName": "KONG PRO",
    "quantity": 4, "unit": "szt.", "baseQuantity": 4,
    "realizes": [],
    "realizedBy": [ { "documentId": 2828, "number": "FZ 2024/08/28", "symbol": "FZ", "lineId": 9104, "cancelled": false,
                      "purchaseInvoice": true, "accessible": true, "quantity": 0, "lineBaseQuantity": 4,
                      "kind": "realization", "active": true } ],
    "sourceLine": null, "automaticLine": null, "corrects": null, "corrections": [],
    "deliveriesIn": [
      { "receiptId": 70004, "lotId": 60004, "lotNumber": null, "date": "2024-08-31T00:00:00", "warehouseSymbol": "MG",
        "quantity": 4, "taken": 4, "remaining": 0, "isReturn": false, "returnOfIssueId": null, "returnLine": null },
      { "receiptId": 70010, "lotId": 60004, "lotNumber": null, "date": "2024-09-02T00:00:00", "warehouseSymbol": "MG",
        "quantity": 1, "taken": 0, "remaining": 1, "isReturn": true, "returnOfIssueId": 80001,
        "returnLine": { "documentId": 51, "number": "KWZ MG/2024/09/1", "symbol": "KWZ", "lineId": 9401,
                        "cancelled": false, "purchaseInvoice": false, "accessible": true } } ],
    "deliveriesTaken": []
  } ] } }
```

(Id przykładowe: PZ wydana w całości przez WZ, 1 szt. wróciła korektą KWZ.)

- **Czy pozycja PZ jest zafakturowana**: tak, gdy w `realizedBy` jest rekord z `active: true` i `kind: "realization"`
  (warunek, którego według gate B #118 używa SQL Nexo: `Istnieje = 1` i `TypRealizacjiPozycji = 0`), albo gdy `sourceLine` ma
  `purchaseInvoice: true` (automatyczna PZ faktury, która może nie mieć żadnego rekordu `RealizacjaPozycji`). Pozycja FZ
  z automatyczną PZ wskazuje ją w `automaticLine`; tak samo FS ↔ WZ.
- `purchaseInvoice` (każde odwołanie): dokument jest fakturą zakupu albo jej korektą według typu dokumentu
  (`Konfiguracja.TypDokumentu` w `TypDokumentu.Zakup`: `DokumentZakupu`, `KorektaDokumentuZakupu`), bez względu na
  symbol: FZ, KFZ, faktura VAT RR i inne symbole zakupowe. `null`: typ nieznany. Podawane także przy `accessible: false`.
- Anulowana faktura (`cancelled: true`) nie fakturuje. Według IL SDK 62 zapis faktury zakupu w statusie anulowanym usuwa
  jej rekordy realizacji (`DokumentPart.UsunRealizacjeDlaUniewaznionego`, rekord jest usuwany, `Istnieje` nie jest
  zerowane) poza powiązaniem automatycznej pozycji magazynowej z jej własną pozycją faktury, więc automatyczna PZ dalej
  wskazuje anulowaną FZ w `sourceLine`. Nie sprawdzone na danych: powiązanie z dokumentem `cancelled: true` traktuj jako
  nieznane i sprawdź ręcznie w Subiekcie.
- **`quantity` rekordu może być 0**: przy FZ z PZ Nexo nie wpisuje `RealizacjaPozycji.Ilosc` ani przy dodaniu, ani przy
  zapisie (IL, #118; produkcja 9.12.2026). Ile rekord pokrywa, mówi `lineBaseQuantity`: ilość drugiej pozycji
  w jednostce magazynowej. Zbiorcza pozycja FZ realizuje kilka pozycji PZ i pokrywa ich sumę. `lineBaseQuantity: null`
  znaczy „nieznane” (ukryte, bo dokument jest w oddziale spoza klucza), nie 0: nie licz z niego pokrycia.
- `realizes` / `realizedBy` (`PozycjaDokumentu.PozycjeRealizowane` / `PozycjeRealizujace`, rekordy
  `RealizacjaPozycji`): pozycja FZ realizuje pozycje PZ, które fakturuje; pozycja PZ jest realizowana przez pozycje FZ.
  Tak samo ZK ↔ FS/WZ. `kind` z `TypRealizacjiPozycji` (`realization`, `loose-link`, ...), `active` = `Istnieje`
  (`false`: Nexo już tego powiązania nie liczy).
- `sourceLine` / `automaticLine` (`PozycjaZrodlowa` / `PozycjaAutomatyczna`): pozycja automatycznego WZ/PZ wskazuje
  pozycję FS/FZ, do której należy, a pozycja FS/FZ pozycję swojego automatycznego dokumentu.
- `corrects` (tylko pozycja korekty): pozycja oryginalna (`PozycjaOryginalna`), poprzednia postać (`PozycjaKorygowana`),
  ilość przed korektą i zmiana ilości. `corrections`: wszystkie pozycje korygujące (`WszystkiePozycjeKorekt`) ze zmianą
  ilości; wypełnione tylko na pozycji oryginalnej, bo każda korekta wskazuje ją jako `PozycjaOryginalna`. Na pozycji
  korekty `quantity` i `baseQuantity` to ilość **po** korekcie: zastępuje ilość pozycji korygowanej, nie dodawaj ich
  (PZ + KPZ). Znak `quantityDifference` (`IloscRoznicaWJednostceBazowej`) nie jest sprawdzony na danych.
- `deliveriesIn`: wszystkie dostawy (`Przychody`) partii, które pozycja przyjęła (`Przyjecie.Partie[].Przychody`),
  razem ze zwrotami tego towaru (`isReturn: true`, `returnLine`: pozycja, która go zwróciła, np. KWZ; `returnOfIssueId`:
  zwrócone wydanie). Bez tego PZ wydana przez WZ i zwrócona korektą KWZ pokazywałaby 0, choć towar jest z powrotem.
  Pozycja zwracająca towar (KWZ) ma swoje dostawy ze zwrotów (`Zwroty[].Przychody`). KPZ zwiększająca ilość przyjmuje
  dostawę na pozycji korekty, nie na pozycji PZ. `taken` = suma wszystkich `Rozchody` z dostawy (wydania, rezerwacje,
  dyspozycje), `remaining` = `quantity` − `taken`, jak w `lot-trace`; co zostało z partii pozycji, to suma `remaining`.
  To nie jest `IloscWolna` na dzień: liczą się też późniejsze wydania, termin ważności nie.
- `deliveriesTaken`: części wydania pozycji (`Wydanie.Rozchody`): `issueId`, dostawa (`receiptId`, `receiptDate`),
  partia (`lotId`) i pozycja dokumentu, która tę partię przyjęła (`sourceLine`, np. pozycja PZ). `fromReturn: true`:
  towar pochodził ze zwrotu. `quantity` jest brutto: późniejszy zwrot (KWZ) nie jest tu odejmowany, tylko pojawia się
  jako dostawa zwrotu na pozycji PZ; sumę partii daje `lot-trace`. `receiptId` i `issueId` to te same id, które biorą
  `lot-trace` i `lot-swap`.
- `cancelled` (nagłówek i każde odwołanie): `StatusDokumentu.Uniewazniony`. Tego, czy dokument jest w buforze, SDK 62 nie
  daje typowanym polem, więc odpowiedź tego nie mówi.
- Ilości powiązań i dostaw są w jednostce magazynowej; `quantity` pozycji w jej jednostce (`unit`), `baseQuantity`
  w magazynowej.
- Strony: pozycje po `LP`, `page` od 1, `pageSize` 1–500 (domyślnie 100); `lineId` czyta jedną pozycję. Zły parametr →
  `400`.
- Oddziały jak w innych endpointach: dokument spoza oddziałów klucza API → `404`, ten sam komunikat co brak dokumentu.
  `lineId`, którego nie ma na dokumencie → `404`. Powiązany dokument w oddziale, którego klucz nie ma, zostaje na liście
  z `accessible: false`, symbolem typu, `cancelled` i ilościami, ale bez `documentId`, `number`, `lineId`
  i `lineBaseQuantity`; znikają też id magazynowe, które do niego prowadzą (`receiptId`, `receiptDate`, `lotId`,
  `lotNumber` wydania, gdy ukryta jest `sourceLine`; `receiptId` i `returnOfIssueId` zwrotu, gdy ukryta jest
  `returnLine`, bo dostawa zwrotu prowadzi przez `lot-trace` do dokumentu zwrotu). Pominięcie powiązania odpowiadałoby
  „niezafakturowana” dla PZ zafakturowanej w innym oddziale. Dokument bez jednostki (`MiejsceWprowadzeniaId` puste) nie
  należy do żadnego oddziału i każdy klucz widzi go w całości, jak w `GET /api/documents/{id}`; dokument z jednostką bez
  symbolu zostaje ukryty.
- Gdy Nexo ma dwa wiersze tam, gdzie model SDK ma jedno odwołanie (dwie pozycje automatyczne jednej pozycji, dwie
  poprzednie postacie korekty, dwie pozycje jednego przyjęcia partii), odpowiedź to `500` z komunikatem, który je
  wymienia. Most nie wybiera jednego.
- Wydajność: zapytania SQL (LINQ po `Dokumenty().Dane`), bez otwierania obiektów biznesowych i bez leniwego
  doczytywania: nagłówek z liczbą pozycji, strona pozycji, po jednym zapytaniu na rodzaj powiązania dla całej strony,
  a zapytania o dostawy tylko wtedy, gdy któraś pozycja strony ma przyjęcie, zwrot albo wydanie. Najwyżej 9 zapytań na
  żądanie, niezależnie od liczby pozycji. Te zapytania nie są jedną migawką: zapis między nimi widać w późniejszych.
  Czytaj powiązania jeszcze raz tuż przed zapisem.
- Pozycja FS z automatycznym WZ albo FZ z automatyczną PZ: dostawy mogą być przypięte do pozycji WZ/PZ, nie do pozycji
  faktury; idź wtedy za `automaticLine`.
- Most nie sprawdzał tego endpointu na bazie Nexo. Przed pierwszym użyciem w migracji porównaj z Subiektem
  (`Dokumenty powiązane`, `Partie`) odpowiedź dla: jednej PZ zafakturowanej, jednej niezafakturowanej, jednej
  zafakturowanej fakturą anulowaną oraz korekty korekty (KFZ/KPZ do dokumentu, który już ma korektę: `corrects`
  i `corrections` na pozycji oryginalnej i na obu korektach).

### Skojarzenie dokumentów

`POST /api/documents/{id}/associations` z `{"documentId": 123, "description": "...", "apply": true}` zapisuje
„Dokumenty skojarzone” (encja `Skojarzenie`): dokument z adresu jest główny, `documentId` skojarzony. Zapisywane jest
tylko skojarzenie. Żaden z dokumentów nie jest otwierany do edycji, więc pozycje, dyspozycje i koszty się nie zmieniają.

- Bez `apply` (domyślnie `false`) to próba: odpowiedź podaje oba dokumenty i to, czy są już skojarzone.
- Dokumenty skojarzone już wcześniej, w którąkolwiek stronę, dają `alreadyAssociated: true`; nic nie jest zapisywane.
- Brak dokumentu albo dokument spoza oddziałów klucza API (którykolwiek z dwóch) → `404`, ten sam komunikat dla obu,
  także przy próbie (wcześniej brak dokumentu dawał `400`, a oddziałów nie sprawdzano). Dokument sam ze sobą → `400` z
  `refusal`. Odmowa zapisu przez Subiekta → `500` z błędami Sfery.
- `applied` jest odczytywane z bazy po zapisie.
- `GET /api/documents/{id}/associations` pokazuje dokumenty powiązane (`relationType: null`), realizujące
  (`realization`) i teraz także skojarzone w którąkolwiek stronę (`related`, raz na dokument, po tamtych). Wcześniej
  skojarzenia zapisanego tym endpointem nie było na tej liście. Lista jest cała albo wcale: gdy któregoś dokumentu albo
  kolekcji nie da się odczytać, odpowiedź to `500` „Associations could not be read; nothing reliable to list.”, nigdy
  krótsza lista z `200` (WolfFire usuwa powiązania, których nie ma w odpowiedzi `200`).
- Starsza ścieżka `POST /api/documents/{id}/associate` z `{"targetDocumentId": 123}` zapisuje to samo skojarzenie
  (jak `apply: true`) i też odczytuje je z bazy; wcześniej dopisywała dokument do `DokumentyPowiazane` i zwracała sukces bez
  zapisu. Przyjmuje tylko `relationType: related` (domyślnie); `realization` i `correction` → `400`, bo te powiązania nexo
  tworzy sam. Dokument spoza oddziałów klucza API → `404`. `POST /api/warehouse-documents/{id}/associate` robi teraz
  dokładnie to samo (wcześniej zapisywał `DokumentyPowiazane` przez `dynamic`, bez odczytu z bazy i bez oddziałów).
- `DELETE /api/documents/{id}/associations/{targetId}` usuwa skojarzenie między dwoma dokumentami (w którąkolwiek stronę)
  i sprawdza w bazie, że go nie ma (inaczej `500`). Powiązanie, które nexo utrzymuje sam (dokumenty powiązane i
  realizujące) → `400`, nie jest usuwane. Brak skojarzenia → `404`.

### Zmiana nagłówka dokumentu (`PATCH`)

`PATCH /api/documents/{id}` zmienia `wystawil`, `odebral`, `notes` (uwagi), `externalNumber` (numer zewnętrzny),
`saleDate` (data sprzedaży, tylko na ZK) i `statusId`. Wszystko albo nic: każde pole jest sprawdzane przed otwarciem
dokumentu, potem walidacja nexo, jeden zapis i odczyt z bazy. Pole niewysłane się nie zmienia, pusty tekst je czyści.
`validateOnly: true` tylko sprawdza.

- `400`, nic nie jest zapisane:
  - `dueDate` (termin jest na płatności: `PUT /api/documents/{id}/payment-terms`, dla FZ `PUT /api/documents/{id}/dates`),
  - `description` (dokument nexo nie ma opisu; wcześniej nadpisywało tytuł),
  - `wystawilaOsobaId`: pole `WystawilaOsoba` istnieje (to `Osoba`), ale endpoint szukał tego id wśród kontrahentów, więc
    nigdy się nie wiązało, a to, która `Osoba` odpowiada id pracownika z `GET /api/employees`, nie jest sprawdzone,
  - nieznane pole,
  - `saleDate` na dokumencie sprzedaży lub zakupu i ich korektach (FS, PA, KFS, FZ, KFZ…): data sprzedaży to moment
    powstania obowiązku VAT, a `PATCH` nie sprawdza KSeF, księgowania ani okresu VAT (dla FZ jest `PUT {id}/dates`);
    `saleDate` na dokumencie bez daty sprzedaży też,
  - `statusId`: status innego typu dokumentu, status unieważniający, zmiana statusu dokumentu unieważnionego i status,
    który różni się od obecnego czymkolwiek poza nazwą, symbolem, opisem i kolejnością (skutek magazynowy, rezerwacja,
    dokumenty automatyczne, zamknięcie, tryb edycji, akceptacja, statusy dokumentów powiązanych; stan magazynu i
    rezerwacje: `issue-stock`, `reservations`).

  Wcześniej pole, którego nie dało się zapisać, trafiało do logu, a reszta była zapisywana z `200` „with some warnings”.
- Dokument, którego nexo nie otwiera do edycji (np. otwarty w Subiekcie) → `400`, nic nie jest zapisane.
- Dokument spoza oddziałów klucza API → `404`. Zapis, po którym nexo nie ma żądanej wartości → `500` z `errors`.

`PATCH /api/warehouse-documents/{id}` (WZ, PZ, RW, PW, MMW) zmienia `wystawil`, `odebral`, `notes` i `externalNumber`
w ten sam sposób. Wcześniej każde żądanie kończyło się błędem (`Edytuj` nie istnieje). `externalDocumentDate`,
`description` i `wystawilaOsobaId` → `400` (dwa pierwsze: SDK 62 nie ma takich pól; `wystawilaOsobaId` jak wyżej).

`GET /api/documents/capabilities` podaje pola w `documentUpdateFields` i `warehouseDocumentUpdateFields`.

### Dokument po numerze (`by-number`)

`GET /api/documents/by-number/{number}`, `GET /api/offers/by-number/{number}` i
`GET /api/customer-orders/by-number/{number}` porównują pełny numer dokładnie (bez znaczenia wielkości liter i spacji na
brzegach); `/` w numerze wysyłaj jako `%2F`, np. `FS%202024%2F07%2F7`. Wcześniej dokumenty i oferty zwracały pierwszy
dokument, którego numer *zawierał* podany (`FS 2024/07/7` mogło zwrócić `FS 2024/07/77`).

- Kilka dokumentów z tym numerem → `409` z ich id w `errors`; nic nie jest wybierane.
- Brak → `404`, także dla dokumentu spoza oddziałów klucza API. Pusty numer → `400`.
- `GET /api/documents/capabilities` → `numberLookup` wymienia te ścieżki.

### Stan opłacenia faktury i terminy płatności

`GET /api/documents/{id}` zwraca `settlement` (rozrachunek dokumentu — źródło prawdy o zapłacie), `payments`
(płatności z dokumentu: forma, rodzaj, termin) oraz `isPaid` / `isOverdue` / `dueDate`:

```json
{
  "dueDate": "2026-09-18T00:00:00",
  "paymentDays": 14,
  "isPaid": false,
  "isOverdue": false,
  "settlement": { "type": "Receivable", "amount": 1230.00, "remainingAmount": 1230.00, "dueDate": "2026-09-18T00:00:00", "daysOverdue": 0, "isSettled": false },
  "payments": [ { "kind": "Deferred", "paymentMethod": "Przelew", "amount": 1230.00, "dueDate": "2026-09-18T00:00:00", "dueDays": 14 } ]
}
```

Lista rozrachunków: `GET /api/payments/receivables?type=Receivable&status=Unsettled&overdue=true`,
per dokument: `GET /api/payments/receivables/by-document/{documentId}`.

Stan rozliczenia wielu dokumentów jednym zapytaniem SQL (windykacja, wiekowanie, KPI):
`GET /api/documents/settlements?symbols=FS,KFS&type=Receivable&overdue=true&sortBy=due_date&pageSize=500`.

- Filtry: `symbols`, `ids` (do 200), `customerId`, `type`, `status` (jak w `receivables`), `open`, `overdue`,
  `dateFrom`/`dateTo` (wystawienie), `dueDateFrom`/`dueDateTo` (termin rozrachunku), `modifiedSince`, `isCanceled`,
  `includeWithoutSettlement`.
- Sortowanie: `sortBy` = `id` | `due_date` | `issue_date` | `issue_date_desc`. `pageSize` do 1000.
- Pozycja zawiera dokument (numer, kontrahent, brutto, `amountToPay`) i jego rozrachunek: `amount`, `remainingAmount`,
  `paidAmount`, `unsettledAmount`, `currency`, `dueDate`, `nextDueDate`, `overdueAmount`, `daysOverdue`,
  `installmentCount`, `isSettled`, `isOverdue`, `settlementModifiedAt`.
- Przeterminowanie liczy się per rata harmonogramu (`Rozrachunek.Pozycje`) względem daty hosta mostu.

### Zmiana płatności dokumentu na odroczoną (`payment-terms`)

`PUT /api/documents/{id}/payment-terms` zamienia płatność zapisanej FS, KFS, FZ albo KFZ na jedną płatność odroczoną
(forma i termin) na pełną kwotę do zapłaty. Jeśli była to płatność natychmiastowa, nexo w tym samym zapisie usuwa
utworzony dla niej KP/KW, operację bankową albo samą spłatę, tak jak okno Subiekta. Potem dokument rozlicza właściwy
BP/BW: nowy (`settlements` w `POST /api/payments/bank/bp|bw`) albo zaimportowany z wyciągu
(`POST /api/payments/bank/{id}/settlements`).

```bash
curl -X PUT http://localhost:5000/api/documents/4711/payment-terms \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "paymentMethod": "Przelew",
    "dueDate": "2022-02-24",
    "expected": { "kind": "Immediate", "paymentMethod": "Gotówka", "amount": 1742.20 },
    "dryRun": true
  }'
```

```json
{
  "documentId": 4711, "symbol": "FZ", "number": "FZ 2022/02/8", "dryRun": false, "changed": true,
  "paymentsBefore": [ { "kind": "Immediate", "paymentMethod": "Gotówka", "amount": 1742.20 } ],
  "payments": [ { "kind": "Deferred", "paymentMethod": "Przelew", "amount": 1742.20, "dueDate": "2022-02-24T00:00:00" } ],
  "settlement": { "type": "Payable", "amount": 1742.20, "remainingAmount": 1742.20, "dueDate": "2022-02-24T00:00:00" },
  "removedFinanceDocument": { "kind": "CashDisbursement", "id": 977, "number": "KW 12/2022", "amount": 1742.20, "stillExists": false }
}
```

- Forma: `paymentMethodId` albo `paymentMethod` (nazwa); aktywna, odroczona (`TypPlatnosci.Odroczony`), dla sprzedaży
  albo zakupu jak dokument. Termin: `dueDate` albo `dueDays` (0–3650). Nieznane pola → `400`.
- `expected` (opcjonalnie): rodzaj, forma i kwota obecnej płatności; inna płatność → `409`, nic nie jest zapisane.
- Odmowa `400`, nic nie jest zapisane: dokument rozliczony czymś innym niż jego płatność natychmiastowa (BP/BW,
  kompensata, KP/KW kilku dokumentów, KP użyty jako przedpłata), operacja bankowa z wyciągu, paragon, dokument
  anulowany, fiskalny, w walucie innej niż PLN, z kilkoma płatnościami lub ratami, płatność na inną kwotę niż do
  zapłaty, faktura sprzedaży z wygenerowaną e-Fakturą albo w KSeF (przechodzą tylko statusy `DoWyslaniaNieWygenerowano`,
  `NieDotyczy`, `NiePodlegaWysylce`; status nieczytelny → odmowa; sprawdzane ponownie po otwarciu dokumentu w nexo).
  Odmowa nexo (okres zablokowany, zamknięty raport kasowy) wraca z komunikatem nexo.
- `404` z jednym komunikatem (`documentId N: not found, or not in a branch this API key was granted.`): nie ma takiego
  dokumentu albo jest w oddziale nienadanym kluczowi API. Sprawdzane najpierw, więc o takim dokumencie nie pada nic
  więcej (numer, płatności, KSeF, rozliczenie, `changed: false`, `409`).
- Płatność odroczoną bez żadnego rozliczenia też można zmienić (forma, termin). Dokument, który ma już dokładnie żądaną
  płatność → `200` z `changed: false` (bezpieczne ponowienie po timeoucie) i ostrzeżeniem w `warnings`.
- `dryRun: true` → `200`: sprawdzenia i zmiana w pamięci, nic nie jest zapisane; `removedFinanceDocument` mówi, co nexo
  usunie przy zapisie. Rozrachunek nexo przebudowuje dopiero przy zapisie, więc w próbie `settlement` jest dzisiejszy.
- Po zapisie `payments` i `settlement` są odczytane z bazy (kształt jak w `GET /api/documents/{id}`),
  `removedFinanceDocument.stillExists` sprawdza, czy KP/KW lub operacja bankowa zniknęły. Zapis inny niż żądanie albo
  nieudany odczyt po zapisie → `500` z `notKept` (dokument **jest** zapisany, `changed: true`).
  Ponowienie niczego nie zapisze drugi raz, ale `200` po takim `500` nie potwierdza, że KP/KW lub operacja bankowa
  zniknęły: sprawdź w nexo `removedFinanceDocument` z odpowiedzi `500`.
- Klient sprawdza `GET /api/documents/capabilities` → `documentPaymentTerms` (obsługiwane symbole).

**Płatność natychmiastowa** (FS i FZ): zamiast terminu podaj `paymentDate`, np.
`{ "paymentMethod": "Gotówka", "paymentDate": "2023-06-11", "dryRun": true }`. Nierozliczona płatność odroczona staje się
jedną natychmiastową na pełną kwotę, a nexo samo tworzy dokument finansowy (`createdFinanceDocument`).

- Data: KP/KW albo operacja bankowa ma datę `paymentDate` (`PlatnoscDokumentu.Data`, w Subiekcie „Inna data płatności”) i
  numer z serii tego miesiąca. Pole jest wymagane; bez niego nexo wzięłoby datę dokumentu.
- Kasa: stanowisko kasowe z dokumentu, a gdy go nie ma, główne stanowisko oddziału. Otwarty raport kasowy nie jest potrzebny.
- Forma kasowa daje KP/KW. Forma bankowa (np. Przelewy24 / PayNow) daje BP/BW na rachunku przypisanym do formy, z
  ostrzeżeniem w `warnings`: gdy ten sam przelew jest na wyciągu, dokument rozlicza operacja z wyciągu.
- Odmowa `400` po polsku: dokument rozliczony czymś innym albo częściowo (most nie zamienia samej reszty), korekta albo
  dokument z korektą, zaksięgowany lub wysłany do biura, FS z e-Fakturą lub w KSeF, okres zablokowany (data dokumentu albo płatności), data
  objęta raportem kasowym lub sprzed otwartej sesji kasowej, data przyszła albo sprzed daty wystawienia, inna płatność natychmiastowa.
- Ta sama forma, kwota i data już są na dokumencie → `200` z `changed: false`, a gdy dokument nie jest tą płatnością
  w pełni rozliczony → `500` z `notKept` i `changed: false` (w `dryRun`: `200` z tą informacją w `warnings`).
- `dryRun` tworzy dokument finansowy tylko w pamięci: `id` 0, numer to podgląd, `remainingAmount` to stan spodziewany po zapisie.
- Klient sprawdza `documentImmediatePayment` w `capabilities`.

### Korekta dat faktury zakupu (`dates`)

`PUT /api/documents/{id}/dates` poprawia daty zapisanej faktury zakupu (FZ): wystawienia (`issueDate`,
`DataWydaniaWystawienia`), otrzymania (`entryDate`, `DataWprowadzenia`), zakupu (`saleDate`, `DataSprzedazy`) i termin
jedynej płatności odroczonej (`dueDate`). Gdy data otrzymania przenosi fakturę do innego okresu numeracji, nexo sam nadaje
jej numer z serii nowego okresu (jak w oknie Subiekta), a stary zwalnia; `number` podaje konkretny numer w tej serii
(seria musi dopuszczać numerację ręczną). Most niczego nie numeruje sam: odczytuje numer, który pokazuje nexo, i odmawia,
gdy nie pasuje do okresu poprawionej daty.

```bash
curl -X PUT http://localhost:5000/api/documents/113535/dates \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "entryDate": "2024-11-08", "expectedNumber": "FZ 2924/11/1", "validateOnly": true }'
```

- Wysyłasz tylko zmieniane pola; daty bez godziny, nie wcześniejsze niż 2000-01-01, `issueDate`/`entryDate`/`saleDate` nie
  późniejsze niż dziś, `entryDate` nie przed `issueDate`, `dueDate` nie przed `issueDate`. Nieznane pola → `400`.
- `expectedNumber` (obecny numer, porównanie bez wielkości liter i spacji) jest wymagany do zapisu; inny numer → `409`.
- Inna aktywna faktura zakupu tego dostawcy z tym samym numerem faktury dostawcy (`NumerZewnetrzny`, bez wielkości liter
  i spacji, dowolny rok): gdy zmiana przenosi rok wystawienia albo otrzymania → `409` z listą w `duplicateInvoices`,
  chyba że `expectedDuplicateIds` wymienia dokładnie te id; bez zmiany roku → ostrzeżenie. Pokazywane są tylko faktury
  z oddziałów nadanych kluczowi API; duplikat w innym oddziale przy zmianie roku blokuje zapis bez id i numerów (nie da
  się go potwierdzić), bez zmiany roku daje ogólne ostrzeżenie.
- Blokada okresu: nexo blokuje na jednej dacie wybranej w ustawieniach typu dokumentu (otrzymania albo wystawienia
  oryginału, `periodLock.followsDate`) i tylko ta data jest sprawdzana. Nowa wartość w okresie zablokowanym → `400`;
  stara → `400`, chyba że `acceptOldDateInLockedPeriod: true` (wtedy wyraźne ostrzeżenie).
- `number` jest rezerwowany dopiero wtedy, gdy po zmianie dat nexo już przeniósł fakturę do innego licznika; inaczej odmowa
  i nic nie jest rezerwowane.
- Zmiana `VatPodlegaOdliczeniu` albo `WymagaPodzielonejPlatnosci`, którą nexo robi sam przy nowych datach → `400`, chyba że
  `acceptVatFlagChanges: true` (po zgodzie księgowej). Zmiana przyczyny zwolnienia z VAT jest pokazana w `changes`.
- Odpowiedź: `before`/`after` (numer i daty), `changes` (każde zmienione pole, także zmienione przez nexo:
  `requested: false`, np. data magazynowa lub termin), `numberingDate` (data, za którą idzie seria), `vat` (okres rejestru
  VAT przed i po, uwagi dla księgowej), `chronologicalNumbers` (wolne numery serii, które nie łamią chronologii),
  `linkedDocuments` (dokument z oddziału, którego klucz nie ma, bez id, numeru i daty, `accessible: false`, tak samo w
  `errors`), `booking`, `periodLock`, `nexoMessages` (informacje nexo, np. o zmianie rezerwacji numeru),
  `warnings` (np. data nadal po dzisiejszej, data zakupu daleko od daty wystawienia).
- Odmowa `400`, nic nie jest zapisane: nie FZ (KFZ: data korekty ustala też datę ujęcia korekty), anulowana, nie w PLN,
  z numerem lub wysłanym statusem KSeF, z korektami, rozliczona (całkiem lub częściowo), z płatnością natychmiastową lub
  przedpłatą, w księgowaniu lub zaksięgowana (`StatusKsiegowy` 3–5), data w okresie zablokowanym w nexo (stara albo nowa),
  blokada okresów, której nie da się odczytać, numer nexo spoza okresu poprawionej daty, przesunięcie daty magazynowej
  faktury z własnym dokumentem magazynowym, oraz każda odmowa nexo (`MoznaZapisac`). Data na lub przed blokadą księgową
  (`Do`) i termin płatności lub rozrachunku odległy o ponad rok (np. 2924) → ostrzeżenie.
- `validateOnly: true` → `200`: zmiana w pamięci, numer, który nada nexo, i walidacja nexo; numer zarezerwowany do
  podglądu wraca do puli (`ZwolnijNumer`), nic nie jest zapisane.
- Po zapisie numer, daty, termin płatności i rozrachunku są odczytane z bazy, a `changes`, `vat` i `warnings` liczone od
  nowa z odczytu; wartość, której nexo nie zachował → `500` z `notKept`. Faktura, która ma już żądane wartości → `200`
  z `changed: false` (bezpieczne ponowienie; ostrzeżenie, gdy numer nadal nosi inny okres).
- Pierwsze użycie: najpierw `validateOnly`, człowiek czyta `after`, `changes`, `nexoMessages` i `warnings`, dopiero potem
  zapis (`docs/BRIDGE-EDIT-CAPABILITIES.md`, 4.0).
- **VAT**: most podaje okres rejestru (miesiąc daty otrzymania) przed i po zmianie, czy minął termin z art. 86 ust. 11
  (okres otrzymania i trzy kolejne) oraz to, co pokaże JPK_V7 (`DataZakupu`, `DataWplywu`), ale nie rozstrzyga, czy
  potrzebna jest korekta JPK — to decyzja księgowej.
- Klient sprawdza `GET /api/documents/capabilities` → `documentDates`, `documentDatesFields`.

### Zmiana kontrahenta na zapisanym dokumencie (`party`)

`PUT /api/documents/{id}/party` przenosi jedną rolę kontrahenta zapisanego dokumentu na inną kartotekę **tego samego
podatnika**, np. FS wystawioną na zdublowaną kartotekę → na kartotekę, która zostaje. Obie kartoteki muszą mieć ten sam
NIP (porównanie bez separatorów i prefiksu PL), i musi to być prawdziwy identyfikator: NIP z poprawną cyfrą kontrolną
albo numer VAT UE z prefiksem kraju. Inny NIP, brak NIP albo zaślepka typu „BRAK” → `400`. Inny nabywca na FS to korekta (KFS), inny
sprzedawca na FZ to faktura innego dostawcy — tego endpoint nie robi. Most używa usługi nexo `PodmiotyDokumentu`
(`SprobujUstawic…WedlugId`), więc nexo sam przepisuje dane kontrahenta na dokumencie (`PodmiotWybrany`), adres i
pozostałe pola zależne od kartoteki.

| Dokument | Role (`role`) | Pierwsza = kontrahent dokumentu |
|---|---|---|
| FS | `buyer` (nabywca), `recipient` (odbiorca), `payer` (płatnik) | `buyer` |
| WZ | `recipient` (odbiorca), `buyer` (nabywca), `payer` (płatnik) | `recipient` |
| FZ | `seller` (sprzedawca) | `seller` |
| PZ | `supplier` (dostawca) | `supplier` |

Na FZ kontrahentem jest **sprzedawca** (`seller`). „Dostawca” na FZ to w nexo osobny „inny dostawca”; most go nie zmienia
i odmawia `supplier` na FZ.

**Wyjątek: PZ wprowadzona na własną firmę.** PZ przyjęta przed fakturą zakupu bywa zapisana z dostawcą „zaślepką”:
kartoteką własnej firmy (w nexo `PodmiotMojaFirma`, albo kartoteka z tym samym NIP). Wtedy `role: supplier` na PZ
przenosi dostawcę na kartotekę prawdziwego dostawcy, czyli **innego podatnika** (`changeKind: supplier-from-own-company`
w odpowiedzi, `documentPartyFromOwnCompany` w `capabilities`). Własną firmę most czyta z nexo; nie ma w kodzie żadnego
id ani NIP. Na takiej PZ nexo czyta sprzedawcę i dostawcę z `Podmiot`, a nabywcę i odbiorcę z `MojaFirma`
(odczyt PZ MG/2026/12/79): sprzedawca przechodzi razem z dostawcą, nabywca i odbiorca zostają własną firmą.
Dodatkowe odmowy `400`:

- kartoteka docelowa to kartoteka własnej firmy, ma NIP własnej firmy, nie ma NIP albo NIP jest niepoprawny (NIP z cyfrą
  kontrolną albo numer VAT UE);
- własna firma nie ma poprawnego NIP;
- PZ ma osobnego sprzedawcę (`NabywcaSprzedawca`), który nie poszedłby za dostawcą; nexo nie przeniósłby sprzedawcy albo
  ruszyłby nabywcę lub odbiorcę;
- PZ nie drukuje NIP własnej firmy albo nexo nie wydrukowałby danych i NIP nowej kartoteki.

Wszystkie pozostałe odmowy zostają: FZ powiązana z PZ, KPZ, zablokowany okres, rozrachunek, `MoznaZapisac` nexo itd.
Wymagane są dalej `expectedContractorId` (kartoteka własnej firmy, którą PZ wskazuje teraz) i `expectedNumber`.
Partie i stany się nie zmieniają: dla każdej PZ (także przy zmianie między kartotekami tego samego NIP) most czyta partie
jej pozycji, przychody i wszystkie rozchody z nich (np. WZ, które już wydały towar) przed zmianą (`stockBefore`) i po
zapisie (`stockAfter`). Rekord, który zniknął albo się zmienił, i nowy, który mógł powstać przy zapisie, to `500`
z `notKept`. Rozchód lub rezerwacja, które w międzyczasie zrobił inny dokument (np. WZ w Subiekcie), to tylko ostrzeżenie
w `warnings`. Zmiana ceny pozycji PZ to osobna luka, tego endpoint nie robi.

**Tej zmiany most nie cofa.** Po zapisie dostawcą jest prawdziwa firma, więc działa znowu reguła „ten sam NIP”: most
odmówi powrotu na kartotekę własnej firmy i przejścia na innego podatnika. Zły dostawca → popraw PZ ręcznie w Subiekcie.
Most pisze o tym w `warnings` (także przy `validateOnly`) i w `notKept`.

```bash
curl -X PUT http://localhost:5000/api/documents/120001/party \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "role": "buyer", "contractorId": 502, "expectedContractorId": 501, "expectedNumber": "FS 15/12/2026", "validateOnly": true }'
```

- `expectedContractorId` (kartoteka, którą rola wskazuje teraz) i `expectedNumber` są wymagane do zapisu. Inna kartoteka
  albo inny numer → `409`; numer jest sprawdzany najpierw, więc zapytanie z cudzym id nigdy nie dostaje `200`. Nieznane
  pola → `400`.
- Odmowa `400`, nic nie jest zapisane. Wszystkie powody są podane naraz:
  - inny symbol albo rola, dokument anulowany;
  - numer KSeF; status KSeF inny niż `DoWyslaniaNieWygenerowano`, `NieDotyczy`, `NiePodlegaWysylce` albo nieczytelny;
    e-Faktura w nexo (także usunięta albo powiązana ręcznie); forma faktury offline lub awaryjna;
  - rozrachunek rozliczony (całkiem lub częściowo) albo powiązany z czymkolwiek innym (dyspozycja bankowa, windykacja,
    cesja, nota księgowa, propozycja kompensaty, zapis w ewidencji VAT/KPiR/EP/ZPiK/OSS, pozycje dokumentów księgowych);
    płatność nieodroczona albo z dokumentem finansowym;
  - dokument w księgowaniu lub zaksięgowany (`StatusKsiegowy` 3–5);
  - którakolwiek data dokumentu w okresie zablokowanym w nexo;
  - korekty, dokumenty powiązane w którąkolwiek stronę (lista w `linkedDocuments`, np. WZ do FS przez
    `DokumentPowiazany`, albo faktura kosztowa doliczona do pozycji PZ: `cost-added-by`), także gdy powiązań nie da się
    odczytać. Dokument z oddziału, którego klucz nie ma, jest na liście i w tekście odmowy bez id i numeru
    (`accessible: false`);
  - kartoteka docelowa nieistniejąca, nieaktywna (nexo sam jej nie przyjmie), nieokreślona albo jednorazowa;
  - inny NIP kartoteki docelowej niż obecnej, brak NIP którejś z nich, pusta rola (poza wyjątkiem PZ na własnej firmie,
    patrz wyżej);
  - przy PZ: partii, przychodów albo rozchodów z jej partii nie da się odczytać;
  - każda odmowa nexo.
- Nexo przy zmianie kontrahenta może zmienić także inne rzeczy. Odmowa `400`, gdy:
  - zmieniłby wartości, walutę, kursy, sposób liczenia, transakcję, poziom cen, flagi VAT, wyliczanie VAT, przyczynę
    zwolnienia, procedury i typ dokumentu JPK_V7, rodzaj identyfikatora podatkowego, Intrastat, rachunek bankowy
    kontrahenta, formę faktury, pozycje albo płatności (także formę płatności);
  - zmieniłby drukowany NIP kontrahenta, odbiorcy albo płatnika (`PodmiotWybrany`, `OdbiorcaWybrany`, `Platnik`);
  - rozrachunek zobowiązania spłacany przelewem straciłby rachunek spłaty należący do starej kartoteki (nexo go czyści
    przy zmianie kontrahenta rozrachunku); komunikat mówi, co zmienić w Subiekcie;
  - przestawiłby inną rolę na trzecią kartotekę.

  Rola, która przechodzi ze starej kartoteki na nową razem z żądaną, jest dozwolona i podana w `followedRoles` i
  `warnings`; tak jest np. z płatnikiem FS przy zmianie nabywcy. Nexo usuwa z FS i FZ rachunek bankowy kontrahenta
  razem ze starą kartoteką; most wstawia wtedy aktywny rachunek nowej kartoteki o tym samym numerze (ostrzeżenie), a gdy
  go nie ma, odmawia z prośbą o dodanie rachunku do kartoteki (Subiekt albo `PUT /api/customers/{id}` z `bankAccount`). Zmiana sposobu dostawy, drukowanej nazwy albo adresu
  daje tylko ostrzeżenie (z wartościami przed i po), tak samo wyeksportowany lub wysłany JPK_V7 obejmujący daty FS/FZ.
- `validateOnly: true` → `200`: zmiana w pamięci nexo i walidacja nexo, nic nie jest zapisane.
- Odpowiedź:
  - `before`/`after`: każda rola z kartoteką i polem źródłowym;
  - `mainPartyBefore`/`mainPartyAfter`: dane kontrahenta drukowane na dokumencie (nazwa, NIP, adres); przy
    `validateOnly` `mainPartyAfter` pokazuje, co wydrukowałby nexo;
  - `changeKind`: `same-taxpayer` albo `supplier-from-own-company`;
  - `followedRoles`, `settlements` (kontrahent i rachunek spłaty rozrachunku przed i po), `nexoMessages`, `warnings`;
  - `stockBefore`/`stockAfter` (tylko PZ): partie, przychody, rozchody i rezerwacje z partii PZ, z dokumentem, który wydał;
    dokument wydania z oddziału, którego klucz nie ma, jest bez id, numeru i kosztu (`documentAccessible: false`), jak
    w `line-links`; tak samo w tekstach `notKept`;
  - `remainingReferences`: pola dokumentu, które nadal wskazują starą kartotekę. Przenieś je, zanim usuniesz duplikat.
- Po zapisie role, dane kontrahenta, sumy, numer rachunku bankowego kontrahenta, kontrahent i rachunek spłaty
  rozrachunku są odczytane z bazy. Coś niezgodne
  z planem → `500` z `notKept`. Rola, która już wskazuje kartotekę → `200` z `changed: false` (bezpieczne ponowienie);
  gdy jednak dokument jest niespójny (dane drukowane innej kartoteki, rozrachunek na innym kontrahencie, a na PZ
  przeniesionej z własnej firmy także drukowany NIP inny niż nowego dostawcy) → `500` z `notKept`. Przy ponowieniu na PZ
  `stockAfter` to stan obecny, `stockBefore` jest puste, a ostrzeżenie mówi, że stanów nie porównano: `200` po
  wcześniejszym `500` nie potwierdza stanów. Porównaj je z `stockBefore` z tamtej odpowiedzi albo z `lot-trace`.
- Pierwsze użycie: najpierw `validateOnly`, człowiek czyta odpowiedź, potem jeden zapis i `GET`
  (`docs/BRIDGE-EDIT-CAPABILITIES.md`, 3.2).
- Klient sprawdza `GET /api/documents/capabilities` → `documentPartyRoles`, `documentPartyFields`,
  `documentPartyFromOwnCompany`.

### Unieważnienie i usunięcie dokumentu (`cancel`, `DELETE`)

`POST /api/documents/{id}/cancel` unieważnia zapisany dokument: nexo nadaje mu status unieważniający jego typu
(`StatusDokumentu.Uniewazniony`), cofa skutek magazynowy i rezerwacje tak, jak mówi ten status, a dokument **zachowuje
numer**. `DELETE /api/documents/{id}` usuwa dokument razem ze skutkiem magazynowym, a nexo oddaje numer do licznika.
Zawsze jeden dokument: dokument powiązany z czymkolwiek (FS↔WZ, FZ↔PZ, dokumenty automatyczne, RW/DS, korekty, noty,
skojarzenia) jest odrzucany, nic nie jest unieważniane ani usuwane „przy okazji”.

**Domyślnie wyłączone.** Oba endpointy odpowiadają `404`, a `capabilities` ich nie wymienia, dopóki w ustawieniach mostu
nie ma `"DocumentRemoval": { "Enabled": true }` (jak `Diagnostics:WriteEnabled`; to nie jest sekret). W repo wyłączone;
host włącza zmienną `DocumentRemoval__Enabled=true`; protokół pierwszego użycia w `docs/BRIDGE-EDIT-CAPABILITIES.md` (3.4).

| Dokument | `cancel` | `DELETE` |
|---|---|---|
| FS | **nie**: wystaw korektę (KFS) | **nie**: wystawiona faktura zostaje jako zapis VAT/JPK; wystaw korektę (KFS) |
| FZ | tak | tak |
| PZ | tak, gdy status unieważniający zdejmuje skutek magazynowy (`Brak`) | tak |
| WZ | tak, gdy status unieważniający zdejmuje skutek magazynowy (`Brak`) | tak (towar wraca do partii) |
| korekty, PA, ZW, inne | nie | nie |

W tej wersji odmowa obejmuje każdy dokument z rozrachunkiem lub płatnością (także otwartą, odroczoną): co nexo z nimi
robi przy unieważnieniu i usunięciu, nie jest jeszcze sprawdzone. W praktyce FZ prawie zawsze ma płatność, więc będzie
odrzucana. PZ jest odrzucana także wtedy, gdy z jej dostaw coś wydano lub zarezerwowano albo gdy po jej usunięciu ilość
wolna towaru spadłaby poniżej zera (rezerwacje ilościowe; `IMagazynier.IloscWolna`, lista w `freeStock`).

```bash
# próba: nic nie zapisuje, pokazuje skutek magazynowy i los numeru
curl -X DELETE http://localhost:5000/api/documents/130001 \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "expectedNumber": "PZ 12/12/2026", "validateOnly": true }'

# zapis
curl -X POST http://localhost:5000/api/documents/130001/cancel \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "expectedNumber": "PZ 12/12/2026", "expectedGrossTotal": 1230.00, "reason": "zdublowane przyjęcie" }'
```

- Body (JSON, także przy `DELETE`): `expectedNumber` i `expectedGrossTotal` (brutto po rabacie, do grosza) są wymagane do
  zapisu; inny numer albo inna kwota → `409` (numer sprawdzany najpierw). `reason` (3–500 znaków, jedna linia) wymagany do
  zapisu, trafia do dziennika audytu i odpowiedzi, a przy `cancel` także do uwag dokumentu (`Uwagi`: „Unieważniono przez
  API rrrr-mm-dd gg:mm (klucz …): powód”, pole `cancelNote`). `statusId` tylko przy `cancel`, gdy nexo ma kilka statusów
  unieważniających dla typu (lista w odmowie) albo trzeba wybrać ten ze skutkiem `Brak`. Nieznane pola → `400`.
- Dziennik audytu: każdy zapis najpierw dopisuje linię JSON `attempt` do pliku `DocumentRemoval:AuditLog` (domyślnie
  `%ProgramData%\NexoSferaApi\audit\document-removal.jsonl`, poza folderem aplikacji), potem wynik (`saved`, `notKept`,
  `saveFailed`, `saveRefused`). Gdy linii `attempt` nie da się zapisać, nic nie jest zapisywane (`500`, `saved: false`).
  Powód usuniętego dokumentu zostaje tylko tam.
- Po otwarciu dokumentu w nexo (`Znajdz`, blokada) most czyta fakty jeszcze raz, w SQL i na kopii nexo: status, numer,
  kwota, status i numer KSeF, rozrachunki, płatności, wydania i rezerwacje z dostaw. Jakakolwiek zmiana od pierwszego
  odczytu (np. import bankowy rozliczył płatność) albo odmowa prawdziwa dopiero teraz → `400`, nic nie jest zapisane.
- Każda odpowiedź podaje `saved`: `true` po udanym `Zapisz()` (także przy `500` z `notKept`), `false` przy `400`, `404`,
  `409` i `validateOnly`, brak pola, gdy `Zapisz()` rzucił wyjątek (stan nieznany, sprawdź dokument). Tak samo
  `PUT /api/documents/{id}/party`.
- Odmowa `400`, nic nie jest zapisane, wszystkie powody naraz: inny symbol (FS: „wystaw korektę (KFS)”); dokument już
  unieważniony; numer KSeF, status KSeF inny niż `DoWyslaniaNieWygenerowano`, `NieDotyczy`, `NiePodlegaWysylce`, e-Faktura
  (także usunięta lub powiązana), forma offline; jakikolwiek rozrachunek lub płatność; dokument w księgowaniu lub
  zaksięgowany (`StatusKsiegowy` 3–5) albo wysłany do biura rachunkowego; którakolwiek data w okresie zablokowanym
  (Subiekt **lub** księgowość); wyeksportowany JPK_V7 obejmujący FS/FZ; korekty, korekty kosztów; dokumenty powiązane w
  którąkolwiek stronę, także automatyczne WZ/PZ/KWZ/KPZ, RW/DS, pozycja, której koszt dokument zwiększa, noty korygujące,
  odbiór sprzedaży (lista w `linkedDocuments`; dokument z oddziału, którego klucz nie ma, bez id i numeru,
  `accessible: false`, tak samo w `errors`); wydania lub rezerwacje z dostaw dokumentu; faktura z własnym skutkiem
  magazynowym; PZ, której towar nie jest już wolny; status unieważniający, którego skutek magazynowy nie jest `Brak` (PZ,
  WZ); uwagi, które nie pomieszczą notatki o unieważnieniu (4000 znaków); brak statusu unieważniającego dla typu; każda
  odmowa nexo (`DELETE`: `MoznaUsunac`, `cancel`: `MoznaZapisac`). Nieczytelny którykolwiek z tych faktów → odmowa.
- `validateOnly: true` → `200`: nexo unieważnia albo usuwa dokument we własnej kopii, a kopia jest porzucana. `cancel` pyta
  też nexo, czy zapisałby kopię (`MoznaZapisac`); `DELETE` nie (sprawdza `MoznaUsunac` i usunięcie na kopii), więc odmowę
  samego zapisu widać dopiero przy prawdziwym usunięciu.
  Odpowiedź: `numberEffect` (numer zostaje albo wraca do licznika), `stockEffects` (opisane według skutku, który planuje
  nexo), `stockEffectBefore`/`stockEffectAfter`, `statusAfter` i `cancelNote` (przy `cancel`), `freeStock`, `settlements`,
  `nexoMessages`, `warnings`, `saved: false`. Nic nie trafia do dziennika audytu.
- Po zapisie odczyt z bazy: `cancel` → status unieważniający, ten sam numer, skutek magazynowy jak zaplanował nexo,
  notatka w uwagach; `DELETE` → dokumentu nie ma. Coś innego → `500` z `notKept` i id dokumentu.
- Pierwsze użycie: włączenie flagi, sprawdzenie numeracji (próba `DELETE` ostatniej PZ w serii, potem następna PZ przez
  ten sam proces musi dostać kolejny numer), dokument testowy, najpierw `validateOnly`, człowiek czyta odpowiedź i
  sprawdza w Subiekcie, potem jeden zapis, `GET` i dziennik audytu (`docs/BRIDGE-EDIT-CAPABILITIES.md`, 3.4).
- Klient sprawdza `GET /api/documents/capabilities` → `documentRemoval`, `documentRemovalFields` (brak = wyłączone).
  `PATCH` ze statusem unieważniającym dalej odmawia i wskazuje ten endpoint oraz symbole, które przyjmuje.

### Faktura zakupu do PZ (`purchase-invoice/from-receipts`)

`POST /api/documents/purchase-invoice/from-receipts` tworzy fakturę zakupu (FZ), która realizuje zapisane PZ jednego
dostawcy, tak jak „Faktura zakupu do PZ” w Subiekcie. FZ bierze pozycje i ceny z PZ i nie rusza magazynu (towar przyjęły
już PZ). Powiązanie widać potem w `relatedDocuments` obu dokumentów (`realizes` / `realized-by`).

```bash
curl -X POST http://localhost:5000/api/documents/purchase-invoice/from-receipts \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "receiptIds": [103210, 103211],
    "issueDate": "2023-12-28",
    "entryDate": "2023-12-29",
    "externalNumber": "F/000252/12/23",
    "paymentMethod": "Przelew",
    "dueDate": "2024-01-11",
    "additionalItems": [ { "productSymbol": "TRANSPORT", "quantity": 1, "priceNet": 25.00, "vatRate": "23" } ],
    "expectedTotalGross": 2170.95,
    "validateOnly": true
  }'
```

- Wymagane zawsze: `receiptIds` (1–50 PZ), `issueDate` (data faktury dostawcy, nie późniejsza niż dziś), forma odroczona
  dla zakupu (`paymentMethodId` albo `paymentMethod`) i termin (`dueDate` albo `dueDays`, 0–3650).
- Wymagane do zapisu (przy `validateOnly` można pominąć): `externalNumber` (numer faktury dostawcy, do 64 znaków; FZ tego
  dostawcy z tym numerem już w nexo → `400`, porównanie bez wielkości liter i bez spacji: „FV1/2023” = „FV 1/2023”; FZ
  dostawcy o tym samym NIP z tego samego dnia i z tym samym brutto → tylko ostrzeżenie w `warnings`) oraz `expectedTotalGross` i/lub `expectedAmountToPay` z `tolerance`
  (domyślnie 0.00, maks. 10.00). Dla WNT porównuj `expectedAmountToPay` (kwota do zapłaty = netto; brutto zawiera VAT
  naliczony samemu).
- PZ muszą: należeć do jednego dostawcy, magazynu i oddziału, być w PLN, mieć pozycje i termin fakturowania
  (`TerminFakturowania`; bez niego nexo odmawia fakturowania, endpoint go nie ustawia), nie mieć korekty (KPZ), nie być
  zrealizowane, powiązane ani skojarzone z żadną FZ. PZ, która ma już dokument powiązany (`DokumentPowiazany`) z innym
  dokumentem, jest odrzucana na wszelki wypadek.
- Opcjonalne: `mainReceiptId` (PZ, z której idzie nagłówek; domyślnie pierwsza), `entryDate` (data wprowadzenia, nie
  wcześniejsza niż `issueDate`; od niej ma zależeć miesiąc w numerze FZ — sprawdź numer w `validateOnly`; domyślnie
  `issueDate`), `saleDate` (data zakupu; bez niej nexo bierze ją z PZ i nie może być późniejsza niż dziś),
  `tradeTransactionSymbol` (transakcja, np. WNT; bez niej nexo bierze ją od dostawcy i z PZ), `notes`.
- `additionalItems`: pozycje, których nie ma na PZ (transport, usługi). Tylko asortyment bez stanów magazynowych
  (`RodzajAsortymentu.StanyMagazynowe` = false); cena netto i stawka VAT wymagane.
- Pozycje z PZ mają ceny z PZ i nie da się ich tu zmienić. PZ skorygowane (z KPZ) nie są jeszcze obsługiwane.
- Każda linia PZ musi być zrealizowana przez dokładnie jedną pozycję FZ (rekordy realizacji nexo) i w całej ilości:
  ilość pozycji FZ w jednostce bazowej (`lines[].baseQuantity`) musi równać się ilości linii PZ w jednostce bazowej.
  Ilości są równe, gdy po zaokrągleniu do 6 miejsc (tyle zapisuje nexo) są tym samym liczbą; dwie zapisane ilości
  różniące się o 0,000001 to dwie różne ilości. Linia PZ z dodatnią ilością, a ilością bazową 0 lub ujemną, ma ilość
  bazową nieznaną → odmowa. Rekordy realizacji PZ→FZ nexo tworzy bez ilości (0), także po zapisie (produkcja: FZ 2023/01/2,
  `recordQuantity` 0.0, 13.12.2026), więc ich ilość nie jest brana pod uwagę. FZ bez powiązań albo z realizacją
  częściową (albo większą niż PZ) nigdy nie jest zapisywana.
- `validateOnly: true` → `200`: FZ jest wypełniona i sprawdzona, ale nie zapisana i bez rezerwacji numeru. Odpowiedź
  pokazuje pozycje (`lines`, z której PZ każda), sumy, płatność, transakcję i numer przewidywany przez nexo
  (`PodajPrzewidywanyNumer`, `numberIsPreview`; inny dokument zapisany w międzyczasie może go zająć). Odmowa w trybie
  `validateOnly` → `400` z tym samym opisem i listą przyczyn.
- Zapis → `201` z tym samym opisem oraz `document` (kształt `GET /api/documents/{id}`), `payments` i `settlement`
  odczytanymi z bazy, `realizedReceiptIds` i `savedRealization` (dla każdej linii PZ: ilość bazowa, pozycje FZ, ilość
  bazowa pozycji FZ, ilość w rekordach realizacji). Jeśli odczyt płatności lub dokumentu albo zwolnienie obiektu nexo się
  nie uda, odpowiedź i tak ma `201`, id i numer, a problem trafia do `warnings`.
- Zapis, po którym odczyt z bazy nie pokazuje FZ realizującej dokładnie żądane PZ (powiązanie dokumentów
  `DokumentyRealizowane`: brak którejś PZ albo dokument, o który nie proszono) albo każdej linii PZ zrealizowanej
  w całości przez nową FZ, albo któregoś z tych odczytów nie da się wykonać → `500` z `notKept`, id i numerem zapisanej
  FZ. FZ jest zapisana: sprawdź ją w Subiekcie, zanim pójdziesz dalej. Bez powiązania dokumentów ponowienie
  zafakturowałoby tę PZ drugi raz, dlatego to nie jest już ostrzeżenie przy `201`. Rekord realizacji z ilością
  w jednostce pozycji zamiast bazowej (2 opakowania zamiast 24 szt.) też jest `notKept`.
- Odmowa `400`, nic nie jest zapisane: każda niezgodność (oddział, dostawca, magazyn, daty, numer obcy, transakcja,
  realizacja linii PZ, płatność, kwoty) albo błąd nexo. `404` z jednym komunikatem: PZ nie istnieje albo jest w oddziale
  nienadanym kluczowi. `branchSymbol` i `documentNumber` → `400`: FZ trafia do oddziału swoich PZ, numer nadaje nexo.
- Klient sprawdza `GET /api/documents/capabilities` → `purchaseInvoiceFromReceipts` i `purchaseInvoiceFromReceiptsOptions`.

### Korekta faktury zakupu (KFZ) i korekta PZ (KPZ)

`POST /api/documents/purchase-invoice-correction` koryguje zapisaną FZ (KFZ), `POST /api/warehouse-documents/pz-correction`
zapisaną PZ, której nie realizuje żadna FZ (KPZ). Obie ścieżki są typowane (`PurchaseCorrectionWriter`), działają
w całości albo wcale i odczytują pozycje przed zapisem i po nim. Szczegóły, lista odmów i rzeczy niesprawdzonych:
`docs/BRIDGE-EDIT-CAPABILITIES.md` §3.5.1.

```json
{
  "originalDocumentId": 113535,
  "expectedNumber": "FZ 2026/11/12",
  "externalNumber": "KOR/12/2026",
  "outsideKsefReason": "dostawca zagraniczny",
  "issueDate": "2026-12-02",
  "receiptDate": "2026-12-03",
  "expectedGrossChange": -253.38,
  "validateOnly": true,
  "items": [
    { "originalPositionId": 501, "quantityCorrection": -2 },
    { "originalPositionId": 502, "priceNetCorrection": 24.00 }
  ]
}
```

- Pozycja: `originalPositionId` i zmiana ilości (`quantityCorrection`, -2 = dwie sztuki z powrotem) albo cena netto po
  korekcie (`priceNetCorrection`). Zamiana asortymentu: pozycja zastępowana do 0 w tym samym żądaniu plus linia
  z `replacesPositionId`, `productId` albo `productSymbol`, ilością i ceną netto (ta sama jednostka, stawka VAT i magazyn).
  Zamiana nie była jeszcze sprawdzona na prawdziwej FZ: najpierw `validateOnly`.
- KFZ wymaga numeru i dat korekty dostawcy (`externalNumber`, `issueDate`, `receiptDate`; `warehouseDate` domyślnie
  `receiptDate`), a do zapisu `expectedNumber` (aktualny numer FZ, inny → `409`) i `expectedGrossChange` (zmiana brutto
  z korekty dostawcy; porównywana z tabelą VAT nexo, `tolerance` najwyżej 0.05). KPZ: `issueDate`, do zapisu
  `expectedNumber` i `expectedNetChange`.
- KFZ i KSeF: wymagane jedno z dwóch. `ksefNumber` (korekta jest w KSeF) → zawsze `400`: korekty z KSeF nie wpisuje się
  ręcznie (bez numeru KSeF w JPK, a późniejszy import z KSeF zrobiłby drugą KFZ); odpowiedź mówi, gdzie nexo ją ma
  (dokument z tym numerem KSeF, bufor KSeF) i odsyła do importu (Subiekt albo `POST /api/ksef/inbox/{id}/import`).
  `outsideKsefReason` mówi, dlaczego korekty nie ma w KSeF: dostawca zagraniczny; korekta wystawiona przed datą
  obowiązku KSeF dostawcy (dokumenty historyczne); dostawca zwolniony do 1.01.2027; całkowita awaria KSeF. Listę
  potwierdza księgowa. Dostawca krajowy objęty KSeF wystawia korektę w KSeF także wtedy, gdy korygowana faktura była poza
  nim. Odmowa, gdy w buforze KSeF jest e-faktura dostawcy z tym samym numerem albo bufora nie da się odczytać;
  ostrzeżenie, gdy dostawca ma polski NIP, a korekta ma datę wystawienia lub otrzymania od 1.04.2026. Polski NIP to
  10 cyfr (opcjonalnie z `PL`) i: kraj rejestracji kontrahenta (`Podmiot.PanstwoRejestracji`) Polska, a gdy nexo nie ma
  kraju, poprawna cyfra kontrolna (mod 11). Kontrahent z innym krajem rejestracji nie dostaje ostrzeżenia.
- Odmowa przed nexo (nic nie jest otwierane): dokument spoza oddziałów klucza (`404`), inny typ, anulowany, nie w PLN,
  zaksięgowany (status księgowy 3–5), już korygowany, w okresie zablokowanym; data magazynowa KFZ w okresie
  zablokowanym; FZ, której PZ ma KPZ; numer korekty dostawcy już na innej KFZ albo w buforze KSeF; PZ powiązana z FZ
  lub KFZ (PZ zafakturowaną koryguje się przez fakturę — wtedy KFZ; nexo blokuje edycję KPZ powiązanej z dokumentem
  handlowym); zmiana ceny na pozycji z rabatem albo na dokumencie liczonym od brutto. Dokumenty z oddziałów, których
  klucz nie widzi, są tylko liczone, nigdy nazwane.
- Odmowa po przeliczeniu przez nexo (nic nie jest zapisane): data korekty w okresie zablokowanym, pozycja inna niż
  w żądaniu, towar do zdjęcia niewolny w dniu magazynowym (`IloscWolna`) albo braki nexo, towar, którego nie zostało
  już w dostawie, z której przyszedł (PZ korygowanej pozycji: `IloscWolna` partii i `IloscDostepna` przyjęcia, od dnia
  magazynowego do dziś; odmowa także, gdy któregokolwiek z tych czterech stanów nie da się odczytać albo gdy dostawy
  którejś powiązanej pozycji, `PozycjaDokumentu.Przyjecie`, nie da się odczytać), KFZ bez tabeli VAT albo z tabelą VAT
  różną od sumy pozycji o więcej niż max(0.05; 0.01 × (zmienione pozycje + stawki VAT)), zmiana kwoty poza tolerancją,
  błędy nexo (`MoznaZapisac`).
- `validateOnly: true` → `200` bez zapisu i bez rezerwacji numeru: pozycje przed i po, zmiana dokumentu (tabela VAT,
  `changeSource`) i suma zmian pozycji, VAT wg stawek, numer przewidywany, data ujęcia korekty, stany i dostawy,
  komunikaty nexo i ostrzeżenia; płatność KFZ (forma, kwota, termin, kwota do zapłaty) jest w `trace`, krok `payment`.
  Zapis → `201`.
- Stary kształt żądania (`customerId`, `customerNIP`, `correctionReason`, `dryRun`, `unit`…) jest odrzucany z nazwą
  pola i powodem: korekty zakupu bez dokumentu korygowanego nie są już tworzone.

### Cena albo wartość pozycji zapisanego PW (`line-price`)

`POST /api/warehouse-documents/{id}/line-price` zmienia cenę netto (`priceNet`) albo wartość netto (`valueNet`) jednej
pozycji zapisanego PW, np. gdy PW przyjęło wyrób po innym koszcie niż RW, z którego powstał. Bez `apply: true` nic nie
zapisuje.

```json
{ "lineId": 163443, "expectedProductSymbol": "DMSZEKM00391", "expectedQuantity": 4, "expectedPriceNet": 298.81,
  "valueNet": 1235.27, "apply": false }
```

- `expected…` to pozycja taka, jaka jest teraz; inna (towar, ilość, cena) albo z rabatem → `400`, nic nie zmienione.
  Wysyła się jedno z dwóch: `priceNet` albo `valueNet`.
- Liczy nexo, most niczego nie zaokrągla. Cena: nexo zaokrągla ją do precyzji ceny dokumentu, a wartość to cena ×
  ilość w precyzji waluty. Wartość: nexo ją zostawia, a cenę wylicza (wartość / ilość). Na PW w produkcji ceny mają
  2 miejsca, więc `priceNet: 308.8175` da 308,82 i 1 235,28, a `valueNet: 1235.27` zostawi 1 235,27 przy cenie 308,82.
  Odpowiedź pokazuje cenę, wartość i sumy przed i po oraz `roundedByNexo`.
- W całości albo wcale: zmienia się tylko cena i wartość tej pozycji, a sumy dokumentu o tyle samo. Inne pozycje
  i nagłówek muszą zostać bez zmian. Tylko PW: PZ ma `pz-correction` (KPZ), FZ korektę KFZ. Dokument spoza oddziałów
  klucza → `404`. Odmowa nexo (otwarcie, zmiana, `MoznaZapisac`, `Zapisz()`) → `400` z komunikatem nexo.
- `issues` to rozchody z dostawy tej pozycji (dokument, data, ilość, koszt magazynowy). Ich koszt nie zmienia się sam:
  `costCorrection` podaje magazyn i zakres dat do `POST /api/inventory/cost-correction` (najpierw bez `apply`).
  Endpoint sam korekty kosztów nie robi.

### Pozycje zapisanego PZ (`receipt-lines`)

`PUT /api/warehouse-documents/{id}/receipt-lines` zmienia pozycje zapisanego PZ w jednym zapisie: `change` (ilość i/lub
cena netto), `add` (nowa pozycja), `remove` (usunięcie). Do tego, by PZ wprowadzone „na zaślepkę” (dostawca [DMS], ceny
tymczasowe) stało się prawdziwą dostawą, gdy przyjdzie faktura. Szczegóły, dowody i przepis na rozbicie PZ:
`docs/BRIDGE-EDIT-CAPABILITIES.md` §3.6.

```json
{
  "expectedNumber": "PZ MG/2026/09/82",
  "expectedLines": [ { "lineId": 141851, "productSymbol": "DMSZEKM00434", "quantity": 4, "priceNet": 30.00 } ],
  "operations": [
    { "op": "change", "lineId": 141851, "quantity": 1, "priceNet": 31.22 },
    { "op": "add", "productSymbol": "DMSPIST001", "quantity": 1, "priceNet": 10.15 },
    { "op": "remove", "lineId": 141852 }
  ],
  "validateOnly": true
}
```

- Zapis wymaga `expectedNumber` i `expectedLines` (wszystkie pozycje PZ teraz: id, towar, ilość, cena netto; odpowiedź
  `validateOnly` je podaje). Inny numer albo inne pozycje → `409`, nic nie jest otwierane. Nieznane pole → `400`.
- `add` nie jest idempotentne: wysłane drugi raz ze świeżym `expectedLines` (odczytanym po pierwszym zapisie) doda
  pozycję drugi raz. Po `500` albo przerwanym połączeniu najpierw `GET /api/documents/{id}` i porównanie pozycji.
- Nexo nie przelicza kosztu rozchodów po zmianie ceny: odmawia edycji ceny pozycji, z której dostawy coś już wydano
  („Nie można edytować, jeśli przyjęcie pozycji jest już rozchodowane.”). Most odmawia wcześniej: zmiany ceny i usunięcia
  pozycji, z której dostawy coś wzięto (wydania i dyspozycje), oraz ilości poniżej tego, co wzięto. Odpowiedź pokazuje
  przy pozycji `taken` i `issues` (dokument, data, ilość, koszt), a `costCorrection` zakres KK. Najpierw
  `POST /api/inventory/lot-swap` przenosi wydania na inną dostawę (np. nowe PZ z datą nie późniejszą niż wydania), potem
  cena, potem `POST /api/inventory/cost-correction`.
- Odmowa `400` przed otwarciem: inny typ niż PZ (PW ma `line-price`, FZ korektę KFZ), anulowane, nie PLN, liczone od
  brutto, VAT albo kwota do zapłaty nie wyliczane przez nexo (`WyliczVAT`, `WyliczKwoteDoZaplaty`), zaksięgowane,
  wysłane do biura (`StatusWysylki` 2), z KPZ, powiązane z dokumentem handlowym (FZ, KFZ, FW, KFW…), realizujące lub
  realizowane (np. ZD), automatyczne, z kosztem dodanym przez inny dokument, opłacone albo rozliczone, w okresie
  zablokowanym (Subiekt **lub** księgowość); cena z więcej niż 2 miejscami, jakakolwiek zmiana pozycji z rabatem, ilość albo cena powyżej 10 000 000,
  towar nieznany/niejednoznaczny/w koszu/usługa, brak jednostki; zmieniana pozycja, której przyjęcia nie dają jej ilości
  albo której koszt dostawy nie jest jej wartością netto (korekta kosztu, koszt dodatkowy); towar do zdjęcia (po
  odjęciu tego, co zmiana dokłada tego samego towaru) niewolny w dniu PZ albo teraz, albo potrzebny rezerwacjom
  ilościowym; PZ bez pozycji.
- Kopia nexo po otwarciu musi mieć te same pozycje, powiązania, KPZ i płatności co odczyt SQL. Po przeliczeniu musi mieć
  dokładnie plan: pozostałe pozycje bez zmian, zmienione i nowe z planowaną ilością i ceną, netto = ilość × cena, brutto
  = netto × (1 + stawka VAT), po jednej nowej na `add`, nagłówek bez zmian, suma netto = suma pozycji, suma brutto
  według sposobu przeliczania dokumentu (`OperacjePrzeliczaniaDokumentu`): od pozycji = suma brutto pozycji, w stawkach
  = suma zaokrągleń netto każdej stawki (np. PZ MG/2026/12/107: 2999,29 przy 2999,30 na pozycjach); nieznany sposób →
  odmowa; kwota do zapłaty = brutto.
- Stan magazynowy (`stockBefore`, `stockAfter`: partie, przyjęcia, wydania, rezerwacje, koszty dostawy) jest czytany
  przed zmianą, ponownie tuż przed `Zapisz()` (wydanie wprowadzone w Subiekcie w międzyczasie: plan liczony od nowa,
  różnica jako ostrzeżenie) i po zapisie. Po zapisie: wydania i rezerwacje bez zmian, przyjęcia i koszt zmienionych
  i nowych pozycji zgodne z zapisaną ilością i wartością netto, przyjęcia usuniętych pozycji zniknęły. Każda inna
  różnica → `500` z `notKept` (`saved: true`). Wyjątek w `Zapisz()` → `500` bez `saved`: najpierw odczytaj dokument.
  Wyjątek przed zapisem → `500` z `saved: false`.
- Dokument wydania z oddziału, do którego klucz nie ma dostępu, jest pokazany bez id, numeru i kosztu
  (`documentAccessible: false`), tu i w `line-price`.
- `GET /api/documents/capabilities` → `receiptLineEdit`, `receiptLineEditOperations`, `receiptLineEditFields`.

### Paragony z NIP-em do zafakturowania (`receipts-to-invoice`)

`GET /api/documents/receipts-to-invoice?dateFrom=2027-01-01&dateTo=2027-01-31` zwraca PA z NIP-em nabywcy, do których
trzeba wystawić FS „do paragonu” (od 1.01.2027). Reguła jest ta sama co w kolumnie „Wymaga fakturowania” listy
„Paragony i faktury uproszczone” Subiekta 63. Odczyt działa na bazie nexo 62 i 63. `includeInvoiced=true` dokłada PA
już zafakturowane. `GET /api/documents/{id}` paragonu ma pola `receiptInvoicing` i `invoiceForReceipt`. Kontrakt
i reguła: [docs/receipts-to-invoice.md](docs/receipts-to-invoice.md).

### Odbiór faktur z KSeF (bufor) i import do Subiekta

```bash
# 1. Pobierz nowe e-Faktury z KSeF do bufora (bez body = przyrostowo; można podać zakres dat)
curl -X POST http://localhost:5000/api/ksef/receive -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" -d '{ "dateFrom": "2026-09-01", "dateTo": "2026-09-04" }'

# 2. Co czeka na przetworzenie w Subiekcie
curl "http://localhost:5000/api/ksef/inbox?pendingOnly=true" -H "Authorization: Bearer your-api-key"

# 3. Import jednej e-Faktury jako FZ/KFZ (SDK wypełnia kontrahenta, pozycje i tabelę VAT z treści e-Faktury)
curl -X POST http://localhost:5000/api/ksef/inbox/1234/import -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" -d '{ "warehouseSymbol": "MG" }'

# 4. Automat: zaimportuj wszystkie oczekujące (do użycia w harmonogramie razem z krokiem 1)
curl -X POST "http://localhost:5000/api/ksef/inbox/import-pending?maxCount=50" -H "Authorization: Bearer your-api-key"
```

`POST /api/ksef/receive/{numerKSeF}` pobiera pojedynczą fakturę po numerze KSeF.

Nieznany `warehouseSymbol` w `import` i `import-pending` → `400`, nic nie jest importowane (`import-pending`: żadna z
oczekujących). Wcześniej faktura trafiała do magazynu domyślnego.

#### Powiązanie e-Faktury z istniejącą FZ/KFZ (`POST /api/ksef/inbox/{id}/link`)

Gdy FZ już jest (np. z PZ przez `POST /api/documents/purchase-invoice/from-receipts`), e-Faktury z bufora nie importuje
się drugi raz, tylko wiąże z tą FZ, tak jak „Powiąż ręcznie” w Subiekcie (`IDokumentImportowanyEFaktury.Powiaz`).
Domyślnie wyłączone: wymaga `"Ksef": { "InboxLinkEnabled": true }` w ustawieniach mostu (inaczej 404); stan produkcji:
`src/appsettings.json`.

- Bez `apply` i `validateOnly`: suchy przebieg, tylko odczyt i sprawdzenia, nic nie otwiera.
- `validateOnly: true`: nexo wiąże w pamięci i waliduje (komunikaty nexo w odpowiedzi), nic nie zapisuje.
- `apply: true` (wymaga `expectedDocumentNumber` i `expectedKsefNumber`): jeden `Zapisz()`, potem odczyt z bazy:
  FZ wskazuje e-Fakturę (`ReczniePowiazanyDokumentElektronicznyId`), e-Faktura ma status `ProcessedManually`.
- Odmowa (400, wszystkie powody naraz): inny NIP sprzedawcy, inny numer faktury (bez względu na wielkość liter i spacje),
  brutto różne o więcej niż 0,01 (KFZ: zmiana brutto z tabeli VAT), inna waluta, korekta do FZ albo faktura do KFZ,
  dokument nie FZ/KFZ albo unieważniony, cokolwiek już powiązane po którejkolwiek stronie, status e-Faktury, którego
  nexo nie wiąże, e-Faktura spoza produkcyjnego KSeF. 409: `expectedDocumentNumber` albo `expectedKsefNumber` się nie
  zgadza. 200 z `alreadyLinked: true`: już powiązane z tym dokumentem.

```bash
curl -X POST http://localhost:5000/api/ksef/inbox/1234/link -H "Authorization: Bearer your-api-key" \
  -H "Content-Type: application/json" -d '{ "documentId": 5678 }'
```

### RW realizujące zamówienie od klienta

```bash
curl -X POST http://localhost:5000/api/warehouse-documents/rw/from-order \
  -H "Content-Type: application/json" -H "Authorization: Bearer your-api-key" \
  -d '{ "orderId": 5120, "lineIds": [9001, 9002], "warehouseSymbol": "MG", "consolidationMethod": 0 }'
```

Nieznany `warehouseSymbol` → `400`; bez pola RW powstaje w magazynie zamówienia.

### Powiązanie dokumentów (np. RW z PW)

Skojarzenie (`Skojarzenie`, „Dokumenty skojarzone”), to samo co `POST /api/documents/{id}/associate`: odczytane z bazy po
zapisie, tylko `relationType: related`, dokument spoza oddziałów klucza API → `404`.

```bash
curl -X POST http://localhost:5000/api/warehouse-documents/109622/associate \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{ "targetDocumentId": 109623, "relationType": "related" }'
```

### Operacje kasowe KP i KW: nieobsługiwane

`POST /api/payments/cash/kp` i `/kw` odpowiadają zawsze `400` („amount: KP and KW are not supported…”) i niczego nie
tworzą: most nie umie zapisać kwoty operacji kasowej, a wcześniej mógł zapisać ją bez kwoty i odpowiedzieć `201`. KP i KW wystaw w
Subiekcie. Odczyt (`GET /api/payments/cash`) działa jak dotąd; BP i BW opisuje następny punkt.

### Wpłata bankowa BP rozliczająca faktury (BW: zakupowe)

`POST /api/payments/bank/bp` tworzy operację bankową i rozlicza nią należności z `settlements` (FS, KFS zwiększająca,
KFZ ze zwrotem od dostawcy); `POST /api/payments/bank/bw` tak samo zobowiązania (FZ, KFZ zwiększająca, KFS ze zwrotem
dla klienta). Wszystko w jednym `Zapisz()`; każda odmowa = `400`, nic nie jest zapisane.

```bash
curl -X POST http://localhost:5000/api/payments/bank/bp \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "type": 2,
    "amount": 1500.00,
    "paymentDate": "2024-05-14",
    "bankAccountSymbol": "Rachunek podstawowy",
    "contractorNIP": "1234563218",
    "title": "Zapłata FS 12/2024, FS 13/2024",
    "externalReference": "ILUO-BP-2024-0412",
    "settlements": [
      { "documentId": 812, "amount": 1000.00 },
      { "documentId": 813, "amount": 500.00 }
    ],
    "dryRun": true
  }'
```

- `bankAccountId` albo `bankAccountSymbol` (rachunek nie ma symbolu w nexo: nazwa rachunku albo jego numer, z
  separatorami lub bez) oraz `contractorId` albo `contractorNIP` są wymagane przy rozliczaniu. Brak rachunku, kilka
  pasujących albo rachunek innego właściciela niż moja firma → `400` (bez „pierwszego z brzegu”).
- Każdy dokument: FS, KFS, FZ albo KFZ z należnością (BP) albo zobowiązaniem (BW), płatnik rozrachunku = kontrahent
  wpłaty, waluta rozrachunku = waluta rachunku, jedna rata, kwota ≤ pozostała do zapłaty. Suma `settlements` = `amount`;
  z `allowUnsettledRemainder: true` suma może być mniejsza, a reszta zostaje nierozliczona na operacji
  (`unsettledAmount` w odpowiedzi). Kwota ponad saldo dokumentu jest odrzucana zawsze. Inny rodzaj dokumentu jest
  odrzucany z nazwy.
- `vatAmount`: kwota VAT podzielonej płatności, większa od 0 i mniejsza od `amount` (`OperacjaBankowa.KwotaVAT`).
  - nexo robi z operacji podzieloną płatność, gdy to jest domyślny rodzaj wpłaty albo wypłaty kontrahenta, i wtedy
    wymaga kwoty VAT. Żądanie bez `vatAmount` dostaje `400` z polem `"code": "vat_amount_required"`, w `dryRun` i w
    zapisie. Klient sprawdza `code`, nie treść komunikatu.
  - Przy BW nexo potrafi samo wstawić kwotę: mniejszą z dwóch, kwoty operacji i salda rachunku VAT. Most tej kwoty nie
    przyjmuje, bo to nie jest VAT płaconych faktur.
  - Przy operacji, która nie jest podzieloną płatnością, `vatAmount` → `400`.
  - Kwotę zwracają `201`, `dryRun` i `GET /api/payments/bank` (także `/{id}`). Gdy nexo jej nie ma, pola nie ma.
  - Przy zapisie nexo dodaje do podzielonej płatności dwa transfery na kwotę VAT, na rachunku operacji i na powiązanym
    z nim rachunku VAT, chyba że parametry bankowości mają tworzenie tych operacji wyłączone. Tak samo dzieje się przy
    operacji wpisanej w Subiekcie. Przy BW kwota transferów nie przekracza salda rachunku VAT, a przy saldzie 0 ich nie
    ma. `dryRun` ich nie pokazuje.
- `paymentDate` trafia do `Data` i `DataEfektywna`; data rozliczenia w nexo = późniejsza z dat powstania obu rozrachunków.
- `title` jest ustawiany po rozliczeniach (nexo nadpisuje tytuł numerami rozliczonych dokumentów); bez `title` zostaje
  tytuł nexo.
- `externalReference` → `OperacjaBankowa.TNR`. Ponowne żądanie z tym samym kluczem → `409` z istniejącą operacją w
  `data`, nic nie jest zapisane. Wyszukiwanie: `GET /api/payments/bank?externalReference=ILUO-BP-2024-0412`.
- `dryRun: true` → `200`: wszystkie sprawdzenia i rozliczenie w pamięci, w `data.settledDocuments` kwoty i saldo
  dokumentu wyliczone przez nexo; nic nie jest zapisane.
- `201`: operacja odczytana z nexo po zapisie: `id`, data, kwota, rachunek, `externalReference` i `settledDocuments`
  (`documentId`, `documentNumber`, `settledAmount`, `remainingAmount` = saldo dokumentu po zapisie, `settlementDate`).
  Operacja bankowa nie ma numeru w nexo (`number` = `null`).
- `nexoMessages` (`201` i `dryRun`): ostrzeżenia i informacje nexo o operacji i jej rozliczeniach, odczytane przed
  zapisem; nie blokują go. Od SDK 63 są tu ostrzeżenia o identyfikatorze zbiorczym KSeF (np. „rozliczenia spoza
  identyfikatora zbiorczego”, brak identyfikatora w tytule). Odczyt operacji (`GET`) tego pola nie ma.
- Oddziały: operacja bankowa nie ma oddziału, a nexo nie sprawdza oddziału przy rozliczaniu, więc BP z rachunku centrali
  może rozliczyć FS oddziału IT. `branchSymbol` → `400` (jak na innych endpointach bez oddziału). Klucz API z oddziałami
  (`DefaultBranch` / `AllowedBranches`) rozlicza tylko dokumenty oddziałów, które mu nadano. Dokument spoza nich dostaje
  ten sam komunikat co nieistniejący (`documentId N: not found, or not in a branch this API key was granted.`) i nic
  więcej: ani numeru, ani płatnika, salda czy waluty, także w parze i w kompensacie (wtedy nic o żadnym z dokumentów).
  Przy `409` klucz z częścią oddziałów dowiaduje się tylko, że `externalReference` jest użyte, bez wskazania gdzie.
- Klient sprawdza `GET /api/documents/capabilities` → `bankSettlement`: starszy most zignorowałby `settlements` i
  zapisał nierozliczoną operację.
- `GET /api/payments/bank` i `/bank/{id}` zwracają `settledDocuments` (wcześniej zawsze `[]`) oraz `unsettledAmount`
  (ile zostało do rozliczenia), `source` (`manual`, `mt940`, `csv`, `online`, `custom`), `reconciled`,
  `importedContractorName` i `counterpartyAccountNumber` (dane kontrahenta z wyciągu). Filtry: `amount` (dokładna
  kwota) i `unsettledOnly=true`.

### Transfer między rachunkiem głównym a rachunkiem VAT

`POST /api/payments/bank/vat-transfers` przesuwa kwotę między rachunkiem głównym a jego rachunkiem VAT. Powstają dwie
powiązane operacje bankowe, po jednej na każdym rachunku, w jednym `Zapisz()`: obie albo żadna.

```bash
curl -X POST http://localhost:5000/api/payments/bank/vat-transfers \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "direction": "to_vat",
    "amount": 230.00,
    "paymentDate": "2024-05-14",
    "bankAccountId": 100003,
    "title": "Przekazanie własne",
    "externalReference": "WF-VAT-2024-0007",
    "dryRun": true
  }'
```

- `direction`: `to_vat` (z rachunku głównego na VAT) albo `from_vat` (z VAT na główny).
- `bankAccountId` to rachunek główny. Rachunek VAT wynika z niego (`RachunekBankowy.RachunekBankowyVAT`).
- Wymagane są wszystkie pola oprócz `title` (niepusty, do 500 znaków) i `dryRun`. `amount` jest większe od 0 i ma najwyżej 2
  miejsca po przecinku. Pole spoza listy → `400` z jego nazwą.
- `externalReference` (do 100 znaków) trafia do `OperacjaBankowa.TNR` operacji na rachunku głównym. Ponowne żądanie z tą
  samą referencją → `409` z istniejącą parą w `data`, nic nie jest zapisane. Referencja jest sprawdzana jako pierwsza,
  więc powtórka dostaje `409` także wtedy, gdy parametr nexo zmienił się w międzyczasie.
- `201`: `operationId` (rachunek główny), `vatOperationId` (rachunek VAT), `operation` i `vatOperation` odczytane z nexo
  po zapisie oraz `nexoMessages`. Gdy sam odczyt po zapisie się nie uda, `operation` albo `vatOperation` jest puste, a
  transfer i tak jest zapisany, co mówi `message`.
- Ostrzeżenie o ujemnym saldzie rachunku VAT jest w `nexoMessages` tylko w `201`: nexo liczy saldo dopiero w trakcie
  zapisu, więc `dryRun` go nie pokaże.
- `dryRun: true` → `200`: wszystkie sprawdzenia i obie operacje w pamięci (`operation`, `vatOperation` bez ID); nic nie
  jest zapisane. Kontrole, które nexo robi dopiero w `Zapisz()`, mogą odrzucić prawdziwy zapis.
- `500` oznacza nieznany wynik: powtórz żądanie z tą samą referencją. Przy `409` porównaj `data` ze swoim transferem.
  Referencję może mieć też inna operacja, np. BP, a drugą stronę mógł ktoś usunąć; `vatOperationId` jest wtedy puste.
- **Usunięcie strony głównej zwalnia referencję.** Gdy ktoś w Subiekcie usunie operację na rachunku głównym, a operację na
  rachunku VAT zostawi, powtórka z tą samą referencją dostaje `201` i tworzy nową parę, a pozostawiona operacja dalej
  liczy się do salda VAT. Przed powtórką sprawdź w `vat-account`, czy nie ma operacji z pustym `counterpartOperationId`.
  Subiekt pyta przy usuwaniu, czy usunąć też powiązane operacje transferu, a domyślna odpowiedź to „NIE”. „TAK” usuwa
  obie strony (sprawdzone przy usuwaniu od strony VAT).
- Okna „Wpłata” i „Wypłata” w Subiekcie nie mają rachunku VAT na liście, więc transferu `to_vat` nie da się w nich wpisać.
  Ręcznie działa kierunek `from_vat`: „Operacje na rachunku VAT” → „Transfer VAT -> RR”. `vat-account` pokazuje taki
  transfer z pustym `pairReference`.

Odmowa to zawsze `400` z polem `code`, a nic nie jest zapisane. Klient sprawdza `code`, nie treść komunikatu:

| `code` | Kiedy | `vat-transfers` | `vat-account` |
|---|---|---|---|
| `invalid_request` | brak pola, zły typ albo wartość, pole spoza listy; pola wymienia `errors` | tak | tak |
| `bank_account_not_found` | firma nie ma rachunku o tym ID | tak | tak |
| `bank_account_unusable` | `bankAccountId` sam jest rachunkiem VAT | tak | tak |
| `bank_account_unusable` | rachunek główny albo VAT jest nieaktywny lub przyjmuje operacje tylko z wyciągu | tak | nie |
| `vat_account_missing` | rachunek nie ma w nexo rachunku VAT | tak | tak |
| `vat_transfers_created_by_nexo` | parametr nexo ma wartość inną niż „nie twórz” (`on` albo `ask`), także w `dryRun` | tak | nie |
| `refused_by_nexo` | nexo odrzuciło operację; powody są w `errors` | tak | nie |

Parametr to `TworzOperacjeBankowaNaWartoscVATDlaPP` w parametrach bankowości: czy nexo tworzy operacje bankowe na kwotę VAT
podzielonej płatności. Przy `on` nexo samo dopisuje transfery do podzielonej płatności, więc transfer
z mostu byłby drugi. „Pytaj” działa przez most jak `on`, bo nie ma kogo zapytać. Most czyta parametr z bazy przy każdym
żądaniu, a samo nexo trzyma go w pamięci do 5 minut: BP albo BW z `vatAmount` zapisane tuż po wyłączeniu parametru może
jeszcze dostać transfery od nexo, choć `vat-account` podaje już `off`. Po wyłączeniu odczekaj ponad 5 minut, zanim
zapiszesz podzieloną płatność.

### Rachunek VAT: saldo i operacje

`GET /api/payments/bank/vat-account?bankAccountId=100003&dateFrom=2024-05-01` zwraca rachunek VAT podanego rachunku
głównego. Oba parametry są wymagane. W `data`:

```json
{
  "bankAccountId": 100003,
  "vatAccountId": 100004,
  "vatAccountName": "Rachunek VAT",
  "vatAccountNumber": "…",
  "automaticVatTransfers": "off",
  "dateFrom": "2024-05-01T00:00:00",
  "balanceBefore": 1000.00,
  "balance": 1230.00,
  "operations": [
    { "id": 4413, "date": "2024-05-14T00:00:00", "amount": 230.00, "direction": "to_vat",
      "vatTransferType": "vat_account_side", "counterpartOperationId": 4412, "pairReference": "WF-VAT-2024-0007",
      "reconciled": true }
  ]
}
```

- `automaticVatTransfers`: parametr opisany wyżej, `off`, `on` albo `ask`, czytany z bazy przy każdym żądaniu.
- `balanceBefore` to saldo sprzed `dateFrom`, `balance` to saldo wszystkich operacji, także z datą w przyszłości. Oba
  liczą się tak jak w nexo: według `Data` i bez operacji nieuzgodnionych (`reconciled: false`). nexo nie zna salda
  początkowego rachunku.
- `operations` to wszystkie operacje od `dateFrom`, od najstarszej, bez stronicowania.
- `counterpartOperationId` to druga strona transferu na rachunku głównym. Jest puste, gdy tej operacji już nie ma w nexo
  albo operacja nie jest transferem. `pairReference` to `externalReference` drugiej strony.
- `vatTransferType` mówi, na którym rachunku stoi operacja, a nie w którą stronę poszły pieniądze: `main_account_side`
  (rachunek główny) albo `vat_account_side` (rachunek VAT), w obu kierunkach tak samo (`TypTransferuVAT`). `own_transfer`
  to przekazanie własne między dwoma rachunkami głównymi; jego transfery VAT są osobnymi operacjami. Kierunek podaje
  `direction`, a w `GET /api/payments/bank` typ `BP`/`BW`.
- `GET /api/payments/bank` i `/bank/{id}` też podają `vatTransferType` i `counterpartOperationId`. Operacja, która nie
  jest transferem VAT, nie ma tych pól.
- Klient sprawdza `GET /api/documents/capabilities` → `bankVatTransfers` (lista obu adresów); starszy most go nie ma.

### Rozliczenie istniejącej operacji bankowej (np. z zaimportowanego wyciągu)

`POST /api/payments/bank/{id}/settlements` rozlicza operację, która już jest w nexo, dokumentami z `settlements`. Można
rozliczać w kilku wywołaniach, aż do `unsettledAmount` operacji.

```bash
curl -X POST http://localhost:5000/api/payments/bank/4411/settlements \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "settlements": [
      { "documentId": 812, "amount": 1000.00 },
      { "documentId": 813, "amount": 499.99 }
    ],
    "externalReference": "ILUO-PAY-2022-0412",
    "dryRun": true
  }'
```

- Dokumenty jak wyżej (należności dla BP, zobowiązania dla BW, waluta operacji, jedna rata, kwota ≤ saldo dokumentu).
  Suma ≤ `unsettledAmount` operacji; reszta zostaje nierozliczona.
- Kontrahent: jeśli operacja go ma, każdy dokument musi być jego; `contractorId`/`contractorNIP` w żądaniu jest wtedy
  opcjonalny, ale musi się zgadzać. Jeśli operacja z wyciągu nie ma kontrahenta, żądanie musi go podać (płatnik
  dokumentów) i most przypisuje go operacji.
- `TNR` (identyfikator transakcji z banku) i tytuł z wyciągu zostają bez zmian; `externalReference` trafia do opisu sesji
  rozliczeniowej (`SesjaRozliczeniowa.Opis`). Ponowne użycie tego samego klucza → `409` z informacją, gdzie jest użyty.
- `200`: operacja odczytana z nexo po zapisie: wszystkie rozliczenia (także wcześniejsze) i `unsettledAmount`.
  `dryRun: true` → `200`, nic nie jest zapisane. `404`: nie ma takiej operacji. W obu `nexoMessages` jak wyżej.
- Operacja bankowa w nexo nie należy do żadnego oddziału, więc istniejącą rozlicza tylko klucz całej firmy: bez
  oddziałów albo taki, którego `DefaultBranch` + `AllowedBranches` obejmują wszystkie jednostki z
  `GET /api/organization/branches` (centrala i każdy oddział, także usunięty; lista czytana przy każdym żądaniu). Klucz
  z częścią oddziałów dostaje `403` z nazwą brakujących. Nowy oddział, którego klucz nie wymienia, znów daje `403`.

### Rozliczenie dokumentów między sobą (kompensata, korekta)

`POST /api/payments/settlements` rozlicza dokumenty tego samego kontrahenta: jedną parę albo jedną kompensatę wielu
dokumentów.

```bash
curl -X POST http://localhost:5000/api/payments/settlements \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "documentId": 812,
    "againstDocumentId": 1907,
    "amount": 1845.00,
    "date": "2022-03-31",
    "externalReference": "ILUO-KOMP-2022-07",
    "dryRun": true
  }'
```

- FS/KFS z FZ/KFZ → kompensata: dokument `Kompensata` w nexo, z numerem, wystawiony i zrealizowany w dniu `date`
  (wymagana, nie wcześniej niż powstanie obu rozrachunków). W odpowiedzi `kind: "compensation"`, `compensationId`,
  `compensationNumber`.
- FS z KFS, FZ z KFZ → `kind: "correction"`: bezpośrednie rozliczenie rozrachunków, bez osobnego dokumentu. Datę
  rozliczenia ustawia nexo (późniejsza z dat obu dokumentów), więc `date` jest odrzucana.
- Zawsze: ten sam płatnik, jedna należność i jedno zobowiązanie, ta sama waluta, jedna rata, `amount` ≤ saldo każdego
  z dokumentów. `externalReference` → opis kompensaty albo sesji rozliczeniowej; ponowne użycie → `409`.
- `200`: oba dokumenty z saldem (`remainingAmount`) odczytanym z nexo po zapisie, a w `nexoMessages` ostrzeżenia
  i informacje nexo o kompensacie albo rozliczeniu (także przy `dryRun`), np. o identyfikatorze zbiorczym KSeF
  rozrachunku faktury (SDK 63). Nie blokują zapisu.
- Czy nexo sam rozlicza KFS z fakturą przy zapisie korekty, zależy od parametru rozrachunków
  `AutomatyczneRozliczanieRozrachunkowKorektDokumentowSprzedazy` (zakup: `…Zakupu`); wtedy ta korekta ma saldo 0 i
  ten endpoint ją odrzuci jako rozliczoną.
- Kompensata wielu dokumentów (np. FS kompensowana z pięcioma FZ jednego dnia): zamiast `documentId`,
  `againstDocumentId`, `amount` wysyła się `receivables` i `payables` (każda pozycja `{documentId, amount}`). Powstaje
  jeden dokument `Kompensata` z pozycją dla każdego dokumentu, jedno `externalReference`.

```bash
curl -X POST http://localhost:5000/api/payments/settlements \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer your-api-key" \
  -d '{
    "receivables": [{ "documentId": 9017, "amount": 1000.00 }],
    "payables": [
      { "documentId": 9021, "amount": 200.00 },
      { "documentId": 9022, "amount": 200.00 },
      { "documentId": 9023, "amount": 200.00 },
      { "documentId": 9024, "amount": 300.00 },
      { "documentId": 9025, "amount": 100.00 }
    ],
    "date": "2022-05-31",
    "externalReference": "ILUO-KOMP-2022-05-31",
    "dryRun": true
  }'
```

  - `receivables`: dokumenty, których rozrachunek jest należnością (FS, KFS zwiększająca, KFZ zmniejszająca);
    `payables`: zobowiązania (FZ, KFZ zwiększająca, KFS zmniejszająca). Dokument po złej stronie jest odrzucany.
  - Sumy obu stron muszą być równe; najwyżej 100 dokumentów; każdy dokument raz; dokumenty sprzedaży (FS, KFS) przeciw
    dokumentom zakupu (FZ, KFZ); jeden kontrahent, jedna waluta (waluta systemowa, PLN: most nie ustawia kursów);
    `amount` ≤ saldo dokumentu; `date` wymagana, nie wcześniej niż powstanie każdego rozrachunku.
  - Odpowiedź: `compensationId`, `compensationNumber`, `amount` (suma jednej strony) i `documents` (najpierw należności,
    potem zobowiązania) z kwotą i saldem odczytanym z nexo po zapisie.
- `dryRun` wykonuje wszystkie kroki oprócz `Zapisz()` i całą walidację nexo sprzed zapisu (`MoznaZapisac`). Kontrole,
  które nexo robi dopiero przy zapisie kompensaty (uprawnienia do zapisu, numeracja, rozrachunki z płatnością podzieloną,
  dokument do księgowania, rozrachunki księgowe z nieksięgowymi), mogą odrzucić prawdziwy zapis; wtedy też nic nie jest
  zapisane. `WalutaWartosci` ustawia wyłącznie nexo, więc jej brak przed zapisem nie jest błędem.
- Odmowa nexo podaje krok, na którym nastąpiła: `Nexo refused the compensation at <krok>: <komunikat nexo>`. Kroki to
  `Podmiot`, `WalutaNaleznosci`, `WalutaZobowiazan`, `DodajPozycjeKompensaty (documentId N)`, `DataWystawienia`, `Opis`,
  `Zrealizuj`, `MoznaZapisac` (dryRun) i `Zapisz`; dla faktury z korektą `Rozlicz`.
- Klient sprawdza `GET /api/documents/capabilities` → `bankOperationSettlement`, `documentSettlement`
  (`documentSettlementKinds`, `documentSettlementOptions`: `receivables`, `payables`) i `bankSettlementOptions`
  (`allowUnsettledRemainder`, `vatAmount`).
- `GET /api/finance/bank-accounts` zwraca rachunki firmy z `symbol` = nazwa rachunku (wartość dla `bankAccountSymbol`),
  numerem, walutą, bankiem, `isDefault` i `manualOperationsAllowed`; `ownOnly=false` dodaje rachunki kontrahentów.

## 🔬 Architektura i uwagi techniczne

### Struktura projektu

```
nexo-sfera-api/
├── src/
│   ├── Controllers/         # 61 kontrolerów REST
│   ├── Services/            # SferaService (wątek STA), synchronizator SDK
│   ├── Models/              # Dto / Requests / Responses
│   ├── Helpers/             # DynamicPropertyHelper, walidacja stanów
│   ├── Authentication/      # API Key auth (Bearer / X-API-Key)
│   ├── Configuration/       # SferaSettings, ApiKeySettings
│   ├── Middleware/          # Obsługa błędów
│   ├── Mcp/                 # Narzędzia MCP dla agentów AI (patrz MCP.md)
│   └── Program.cs
├── lib/nexo-sdk/            # DLL-e SDK Nexo
├── docs/
│   ├── nexoSDK_63.0.0.9652/ # Oficjalna dokumentacja SDK (nieśledzona w git)
│   └── AUDIT-2026-06-12.md  # Audyt jakości i mapa pokrycia SDK
└── scripts/                 # Skrypty deploy/diagnostyka
```

### Entity Framework 6, STA i .NET 8

SDK Nexo Sfera używa EF6 i był projektowany pod aplikacje desktopowe:

1. **Dedykowany wątek STA** — wszystkie operacje SDK wykonuje jeden wątek z `WindowsFormsSynchronizationContext` (wymóg EF6)
2. **`ExecuteWithLockAsync`** — każdy dostęp do SDK z kontrolera musi przejść przez ten wrapper (serializacja pracy na wątku STA); obiekty `dynamic` SDK **nie mogą opuścić** lambdy
3. **Rekonekcja** — `POST /api/health/reconnect` bezpiecznie ubija i odtwarza połączenie na wątku STA

### Wzorzec tworzenia dokumentów (SDK)

```csharp
// 1. Ustaw magazyn na Dokument (nie na Dane!)
faktura.Dokument.Magazyn = magazyn;

// 2. Zarezerwuj numer PRZED dodaniem pozycji
faktura.ZarezerwujNumer();

// 3. Dodaj pozycje przez ID produktu
var pozycja = faktura.Pozycje.Dodaj(towarId);
pozycja.Ilosc = quantity;

// 4. Zapisz dokument
faktura.Zapisz();
```

### Walidacja stanów magazynowych dla usług

API pomija walidację stanów dla produktów typu **usługa** (`Rodzaj_Id = 1`) — usługi można dodawać do dokumentów sprzedaży bez sprawdzania stanów. Walidacja działa normalnie dla towarów (0), kompletów (2) i materiałów (3).

### Stan na dzień i podgląd numeru (tylko odczyt)

Trzy odczyty, które niczego nie zapisują ani nie rezerwują (wymagają klucza API):

- `GET /api/inventory/stock-at-date?symbol=SYM&warehouse=MG&date=2024-06-11`: stan karty na dzień z
  `IMagazynier`. Pola: `iloscWolnaD`, `iloscWolnaEndOfDay`, `iloscDostepnaD`, a obok `iloscDostepnaToday`, czyli
  wartość, którą kontrola stanu sprawdza przed zapisem. Błędy: 404 dla nieznanej karty albo magazynu, 400 dla złej
  daty. Tło: [docs/stock-at-date.md](docs/stock-at-date.md).
- `GET /api/inventory/free-quantity?productId=1&warehouseSymbol=MG&date=2024-06-11`: `IloscWolna` przez typowane
  przeciążenie. Bez `date` liczy „na dowolny dzień”, z `date` do końca dnia. `source` mówi, skąd liczba; błąd to 500,
  nigdy podstawiona wartość.
- `GET /api/documents/next-number?type=KFS&date=2024-02-29&warehouse=MG`: numer, jaki Nexo nada
  następnemu dokumentowi typu FS, PA, KFS, ZW, RW lub PW w dniu `date`.
  - Most czyta go z `IZrodloNumerow.PodajPrzewidywanyNumer` na dokumencie utworzonym tylko w pamięci, którego nie
    zapisuje i któremu nie rezerwuje numeru.
  - `warehouse` (domyślnie MG) ustawia magazyn przed numerem, tak jak endpointy tworzące.
  - KFS i ZW to **przybliżenie**: korekta powstaje bez dokumentu korygowanego (most nie ładuje prawdziwego dokumentu
    ani nie uruchamia zdarzeń korekty), więc seria wynika z daty i magazynu, a `basis` to mówi.
  - Odpowiedź: `fullNumber`, `sequence` i `basis`.

### Stan magazynu na koniec dnia, wszystkie karty (`stock-history`)

`GET /api/inventory/stock-history?date=2025-12-31&warehouse=MG&onlyNonZero=true` (tylko odczyt): dla
każdej karty magazynu stan na **koniec** dnia `date`, policzony z ruchu magazynowego tak, jak liczy go raport Nexo
„Remanent na dzień”. Do porównania stanów na koniec roku z ILUO. `stock-at-date` odpowiada „ile można wydać”, nie
„ile było na koniec dnia”. Tło, różnice wobec raportu i lista niezweryfikowanych: [docs/stock-history.md](docs/stock-history.md).

- Reguła: przychody (`Przychody`, ze zwrotami i przyjęciami MM) z datą do końca dnia minus rozchody z nich, które są
  wydaniem (`Rozchody` z `Wydanie`), z datą do końca dnia. Rezerwacje i dyspozycje (`Rozchody` bez `Wydanie`) się nie
  liczą. Ruch, który Nexo trzyma jeszcze dla anulowanych dokumentów (`StatusDokumentu.Uniewazniony`), liczy się jak w
  raporcie Nexo i jest wymieniony jako ostrzeżenie w `cancelledDocumentMovements` z ilościami na kartę
  (`products[]`; oczekiwane zero).
- Pozycja: `receivedQuantity`, `issuedQuantity`, `stockQuantity`, `receivedValue`, `issuedCost`, `stockValue`, `unit`,
  `receiptRows`, `issueRows`. Ilości w jednostce magazynowej karty. Wartości w PLN kosztem dostawy na ten dzień
  (ostatnia korekta kosztu do tego dnia albo koszt pierwotny, plus koszty dodatkowe), zaokrąglone do groszy.
- Nagłówek: `movementsBefore` (granica: D + 1 dzień, 00:00), `dateField`, `rule`, `totals` (po wszystkich stronach),
  `warnings` (godzina w datach ruchu, anulowane dokumenty, ujemne stany, przychody bez dostawy), `readAt`.
- `productSymbol` zawęża do jednej karty (karta bez ruchu: zera), `page`/`pageSize` (domyślnie 1 i 20000, czyli cały
  magazyn w jednym wywołaniu; każda strona liczy wszystko od nowa), `onlyNonZero`.
- Jedno wywołanie trzyma wątek SDK mostu; każde zapytanie SQL działa pod limitem czasu polecenia z SDK (bez ustawienia
  30 s z ADO.NET [unverified]); przekroczenie to 500. Wywołuj poza godzinami pracy, jedno naraz.
- `groupBy=documentSymbol` (opcjonalnie `from=yyyy-MM-dd`, domyślnie od pierwszego ruchu): każda karta dostaje
  `byDocumentSymbol[]` = przyjęte i wydane w okresie od `from` do końca `date` według symbolu dokumentu, którego pozycja
  trzyma ruch (`Dokument.Symbol`: PZ, WZ, MMW przy wydaniu MM i MMP przy przyjęciu MM, KWZ…, dokładne napisy
  [unverified]; `unknown`, gdy żadna albo gdy przychód z rozchodu nie ma `Zwrot`), oraz `periodReceivedQuantity`,
  `periodIssuedQuantity` i `breakdownAddsUp` (false: rozbicie nie sumuje się do ruchu w okresie, nie używać).
  `totals.byDocumentSymbol` sumuje tylko karty, których rozbicie się sumuje; pozostałe są w
  `totals.unreliableByDocumentSymbol`, a `totals.breakdownAddsUp` mówi, czy takich nie ma. Stan liczy się zawsze od
  pierwszego ruchu. Bez `groupBy` rozbicie i sumy okresu nie są liczone. Na koniec roku: `from` = 1 stycznia tego
  roku; wywołanie z `groupBy` mierz osobno.
- Klucz z `AllowedBranches` widzi magazyn, gdy ma oddział, który go używa (`Magazyn.JednostkiOrganizacyjne`), albo gdy
  magazynu nie używa żadna jednostka (nie należy do żadnego oddziału, jak dokumenty w #126); inaczej 404 jak dla
  nieistniejącego magazynu.
- **Pierwsze użycie** (poza godzinami pracy, WolfFire i migrator stoją, jedno wywołanie naraz; 500 z limitu czasu =
  stop, bez ponawiania):
  1. dzisiejsza data, **cała lista** wobec `GET /api/inventory/stock?warehouseSymbol=MG&pageSize=20000&refresh=true`,
     po `productId`; `stockQuantity` po obu stronach to stan fizyczny, więc rezerwacje i dyspozycje nie tłumaczą
     różnicy; każda niewyjaśniona różnica = stop;
  2. jeden koniec roku, **cała lista** wobec eksportu raportu Nexo „Remanent na dzień” (MG, według symbolu, towary na
     magazynie, bez rezerwacji dostaw): ilość dokładnie, wartość do 0,01 zł na kartę (więcej = stop);
  3. dopiero potem pozostałe lata.

  Klucz z oddziałami: MG bez jednostki organizacyjnej czyta każdy klucz, MG z jednostkami tylko klucz z jedną z nich.
  Pełny protokół w [docs/stock-history.md](docs/stock-history.md#pierwsze-użycie-protokół).

### Partie: kto wziął dostawę i zamiana dostawy na wydaniu

- `GET /api/inventory/lot-trace?symbol=SYM&warehouse=MG` (tylko odczyt, SQL w transakcji wycofywanej na końcu): każdy
  przychód karty (`Przychody`) z dokumentem, który go przyjął, i każdym rozchodem (`Rozchody.PrzychodZrodlowy_Id`),
  który z niego wziął, z dokumentem wydania (przez `Wydania`) albo rezerwacji (przez `Rezerwacje`) i ilością, która
  została (`remaining`). Mówi, czemu dokument z datą wsteczną nie ma wolnego stanu: starą dostawę zabrał późniejszy
  rozchód albo rezerwacja. Klucz z oddziałami widzi numer dokumentu tylko ze swoich oddziałów; inny dokument zostaje na
  swoim miejscu z typem i ilościami, bez numeru („WZ in a branch this API key was not granted”), jak w `line-links`.
- `POST /api/inventory/lot-swap` `{ "issueId": <Rozchody.Id>, "toReceiptId": <Przychody.Id>, "quantity": 2,
  "apply": false }`: przenosi część wydania na inną dostawę tej samej karty i magazynu przez egzekutor Nexo
  (`IMagazynier.Znajdz(Wydanie)`, `IWydanie.Wycofaj` z obecnej dostawy, `IWydanie.Zadysponuj` z nowej,
  `IMagazynier.Zapisz`). Dokument, data i ilość zostają; koszt magazynowy wydania idzie za nową dostawą.
  - Bez `apply: true` tylko sprawdza (nic nie wywołuje na egzekutorze).
  - Odmowa (400): rezerwacja zamiast wydania, ilość większa niż rozchód, inna karta albo magazyn, ta sama dostawa,
    dostawa późniejsza niż rozchód.
  - Do czego: migracja ILUO, gdy późniejsze wydanie zabrało starą dostawę i blokuje dokument z datą wsteczną.
  - Odmawia też dyspozycji sesji i wydaniu, które ma zwrot (przychód z `RozchodZrodlowy`), chyba że żądanie ma
    `"moveReturn": true`. Wtedy wydanie zwrócone w całości jednym zwrotem z jednego dnia (np. WZ anulowany przez KWZ),
    z którego zwrotu nikt nic nie wziął, przechodzi na nową dostawę razem ze zwrotem: `IZwrot.Wycofaj` zdejmuje zwrot,
    wydanie przechodzi jak zwykle, a `IZwrot.DodajPrzychod` dodaje zwrot z jego datą, dla przeniesionej części i dla
    reszty. Ten sam `Zwrot`, więc dokument korekty zostaje powiązany. Odmowa przy zwrocie częściowym, dwóch zwrotach
    albo dniach, przychodzie bez zwrotu (np. MM), wydaniu ze zwrotu i KK na przychodach zwrotu. Po zapisie korekta
    kosztów za dzień wydania i dzień zwrotu. Odpowiedź: `returnReceiptIds`, `returnDocument`, `returnDate`,
    `movedReturn`.
- `POST /api/inventory/lot-swap/returned-reissue` `{ "returnedIssueId": <Rozchody.Id>, "reissueIssueId": <Rozchody.Id>,
  "apply": false }`: przypadek „wydane na stare dostawy, zwrócone w całości, wydane ponownie” (np. WZ 2026/09/32
  skorygowany do zera i WZ 2026/09/34). Zwrot robi nowe przychody z datą zwrotu, więc stare dostawy zostają zużyte.
  Pozycja zwrócona przejmuje dostawę ponownego wydania i zachowuje zwrot (ten sam `Zwrot`, dokument korekty zostaje
  powiązany), a ponowne wydanie bierze nowy przychód ze zwrotu. Jeden `IMagazynier`, jeden `Zapisz`. Ilości i daty
  dokumentów zostają; po zapisie korekta kosztów za ten dzień. Odmowa, gdy zwrot nie jest pełny albo jest z niego coś
  wydane, ilości się różnią, daty nie pozwalają, chodzi o rezerwację albo inną kartę.
- `POST /api/inventory/cost-correction` `{ "warehouse": "MG", "dateFrom": "2026-09-18", "dateTo": "2026-09-18",
  "apply": false }`: dokument Nexo „korekta kosztów magazynowych” (`IKorektyKosztow.UtworzKorekteKosztowMagazynowych`,
  `Przelicz`) dla magazynu i zakresu dat; zwraca dokumenty, którym zmienił się koszt: `documentId`, `documentNumber`
  i `correction` z częściami `WartoscKosztu` w PLN (`goodsIssued`, `goodsReceived`, `packagingIssued`,
  `packagingReceived`, `services`, `additional`, `toRecognize`; plus podnosi koszt dokumentu). Zapis tylko z `apply`.
- Wszystkie trzy, także bez `apply`, wymagają klucza całej firmy: bez oddziałów albo takiego, którego `DefaultBranch` +
  `AllowedBranches` obejmują wszystkie jednostki z `GET /api/organization/branches`, jak przy rozliczaniu istniejącej
  operacji bankowej. Oddziały mają wspólne dostawy i KK, więc te operacje zmieniają i pokazują dokumenty każdego
  oddziału. Klucz z częścią oddziałów dostaje `403` z nazwą brakujących, zanim most cokolwiek policzy; `403` jest też,
  gdy jednostek nie da się odczytać. Nowy oddział w Nexo trzeba dopisać do `AllowedBranches` klucza.
- Zapis (`apply: true`) wszystkich trzech: tylko z `Inventory:LotSwapEnabled=true` i tylko na bazach z listy
  `Inventory:LotSwapDatabases` (bez listy wszędzie tylko symulacja; najpierw kopia bazy; stan produkcji:
  `src/appsettings.json`). Każdy zapis
  w logu mostu (`LOT SWAP`, `RETURNED REISSUE`, `COST CORRECTION`).

### Statusy dokumentów w odpowiedziach

```json
{ "id": 12345, "number": "FS/2026/01/123", "statusId": 3, "status": "Zrealizowano", "statusSymbol": "ZREAL" }
```

### Uwagi (`notes`) na nowych dokumentach

Zapisują je FS, PA, ZK, ZD, oferty, dokumenty magazynowe i korekty zakupu (KFZ, KPZ). Faktura zaliczkowa, VAT marża i
`POST /api/documents/purchase-invoice` z `type` 1, 2, 4, 10 albo 11 odmawiają pola (`400`, nic nie jest zapisane; wcześniej
było pomijane): uwagi ustawia potem `PATCH /api/documents/{id}`. Korekta FS i zwrot do paragonu nadal je pomijają (i logują).

## 📄 Licencja

Projekt wymaga ważnej licencji InsERT Nexo z modułem Sfera. Licencja komercyjna DMservice.

---

⭐ Jeśli projekt jest przydatny, zostaw gwiazdkę!
