## Kopiowanie plików i biała lista (`confuscsharpnator.copy`)

Ze względów bezpieczeństwa narzędzie działa w modelu **ścisłej białej listy** (opt-in). Zapobiega to przypadkowemu wyciekowi plików deweloperskich, konfiguracji lokalnych, sekretów (np. `secrets.json`, `.env`) oraz historii repozytorium (`.git`).

### Pliki zapisywane domyślnie
Bez dodatkowej konfiguracji do katalogu wyjściowego (lub roboczego przed pakowaniem) trafiają **wyłącznie**:
* główny plik solucji (`.sln` lub `.slnx`),
* pliki projektów (`.csproj`),
* przetworzone pliki kodu źródłowego C# (`.cs`) z pamięci Roslyna (z pominięciem artefaktów z `bin/`, `obj/` oraz plików wstrzykiwanych z pakietów NuGet — te są pomijane przy obfuskacji i zapisie, a kompilacja/pakowanie odtwarza je automatycznie przez `PackageReference`).

Wszystkie inne pliki — w tym pliki MSBuild/NuGet (`Directory.Build.props`, `Directory.Packages.props`, `nuget.config`, `global.json`), konfiguracje (`appsettings.json`), zasoby (`.resx`, grafiki, czcionki) czy pliki XAML — **nie są kopiowane domyślnie**.

### Dodatkowe pliki (`confuscsharpnator.copy`)
Aby dołączyć inne pliki wymagane do działania lub zbudowania solucji, utwórz plik `confuscsharpnator.copy` **w tym samym katalogu co plik `.sln` / `.slnx`**.

**Zasady składni:**
* Jedna reguła na linię (ścieżka względna wobec katalogu solucji lub wzorzec glob, np. `*`, `**`).
* Linie puste oraz zaczynające się od `#` są ignorowane.
* Pliki dopasowane przez `confuscsharpnator.copy` są kopiowane binarnie (1:1).
* Katalogi `bin/`, `obj/`, `.git/` oraz `.nuget/` są zawsze zablokowane i nie można ich dołączyć (plik `nuget.config` w katalogu głównym nadal można dołączyć).
* Próby wyjścia poza katalog solucji (np. `../`) są odrzucane.
* Pliki zmodyfikowane przez Roslyna (`.cs`, `.csproj`, `.sln`/`.slnx`) mają zawsze pierwszeństwo — szeroka maska w `.copy` nie nadpisze zobfuskowanego kodu.

**Przykładowy plik `confuscsharpnator.copy`:**
```text
# Pliki sterujące budowaniem i NuGetem (wymagane, jeśli solucja z nich korzysta)
Directory.Build.props
Directory.Packages.props
nuget.config
global.json

# Konfiguracja i zasoby aplikacji
**/appsettings.json
Assets/**/*.png
**/*.resx
README.md
```

---

## Pakowanie i kompresja (krok końcowy)

Krok pakowania uruchamia się jako ostatni etap procesu. 

### Wymagania
* Zainstalowane **.NET SDK** dostępne w zmiennej środowiskowej `PATH`.
* Projekt docelowy musi być aplikacją wykonywalną (`OutputType` ustawiony na `Exe` lub `WinExe`). Biblioteki klas są budowane automatycznie jako zależności aplikacji, ale nie są publikowane jako osobne pliki wykonywalne.
* **Minimalna obsługiwana wersja docelowa: .NET 6.0.** Kompresja pojedynczego pliku nie jest wspierana w .NET Framework (`net4x`), .NET Core (`netcoreapp*`) ani .NET 5.0.

### Zachowanie automatyczne i ograniczenia
* **Wykrywanie TFM i platformy (RID):** Narzędzie samo odczytuje docelowe wersje .NET (`TargetFramework` / `TargetFrameworks`) z plików projektu.
  * Dla uniwersalnych TFM (np. `net8.0`, `net9.0`, `net10.0`) aplikacja jest publikowana pod bieżący system operacyjny i architekturę hosta (np. `win-x64`, `linux-x64`, `osx-arm64`).
  * Dla TFM powiązanych z Windows (np. `net8.0-windows`) automatycznie dobierany jest target Windows (przy uruchamianiu na Linux/macOS dołączana jest flaga `EnableWindowsTargeting=true`).
  * Nieobsługiwane TFM (wersje poniżej .NET 6.0 oraz platformy mobilne typu `-android`, `-ios`, `-maccatalyst`) są pomijane z ostrzeżeniem.
  * Jeśli w solucji nie ma żadnego projektu wykonywalnego, krok zostaje pominięty z ostrzeżeniem.
* **Struktura katalogu wyjściowego:**
  * Pojedyncza aplikacja i jeden TFM: `{out}/`
  * Wiele aplikacji lub wiele TFM: `{out}/{NazwaProjektu}/{TFM}/`
* **Uwaga dla macOS:** Binarki zbudowane dla macOS na systemie Windows lub Linux mogą wymagać na docelowym komputerze nadania uprawnień wykonywania (`chmod +x`) oraz podpisania (`codesign`).
* **Błędy kompilacji:** Jeśli wygenerowany kod nie kompiluje się (np. z powodu brakującego pliku w `confuscsharpnator.copy` lub konfliktu obfuskacji), proces kończy się błędem zawierającym pełną diagnostykę z kompilatora `dotnet`.
