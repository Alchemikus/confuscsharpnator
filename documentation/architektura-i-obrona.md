# Przewodnik po architekturze projektu `confuscsharpnator` (ściągawka do obrony)

Ten dokument krok po kroku tłumaczy, jak zbudowana jest aplikacja `confuscsharpnator`, po co istnieje każda klasa i warstwa oraz jakie decyzje inżynierskie za nimi stoją. Został napisany tak, abyś mógł łatwo opanować całość i pewnie odpowiadać na pytania podczas obrony projektu.

---

## 1. Co właściwie robi ten program?

**`confuscsharpnator`** to narzędzie (obfuskator) dla projektów w języku C#, działające **na poziomie kodu źródłowego** z wykorzystaniem kompilatora **Roslyn** (`Microsoft.CodeAnalysis`).

W odróżnieniu od klasycznych obfuskatorów działających na skompilowanym kodzie pośrednim (IL w plikach `.dll`/`.exe`), tutaj:
1. Otwieramy całą solucję docelową (`.sln` / `.slnx`) przez `MSBuildWorkspace` — dzięki temu mamy pełny **model semantyczny** (wiemy nie tylko jaki jest tekst, ale też jakie są typy, klasy, metody, atrybuty i powiązania między projektami).
2. Przepuszczamy niemutowalny obiekt `Solution` przez wybrane przez użytkownika kroki obfuskacji (passy).
3. Zapisujemy wynikowy, zaciemniony kod (plus opcjonalne pliki z `confuscsharpnator.copy`) na dysk — albo bezpośrednio do katalogu docelowego, albo do katalogu tymczasowego, z którego ostatni krok buduje gotowy, skompresowany plik wykonywalny (`dotnet publish`).

---

## 2. Architektura projektu (Clean Architecture + MVP + DI)

Projekt jest podzielony na 4 warstwy (projekty `.csproj`) + 2 projekty testowe:

```mermaid
flowchart TD
    Shared["confuscsharpnator.Shared<br/>(wspólne kontrakty UI/Core, np. IObfuscationFeatureInfo)"]
    Core["confuscsharpnator.Core<br/>(logika obfuskacji, abstrakcje, infrastruktura, passy, workery)"]
    UI["confuscsharpnator.UI.WinForms<br/>(widok WinForms: MainView, IMainView, IObfuscatorMetadata)"]
    Pres["confuscsharpnator.Presentation<br/>(MainPresenter + Program.cs jako Composition Root / DI)"]

    Core --> Shared
    UI --> Shared
    Pres --> Core
    Pres --> UI
```

### Dlaczego taki podział?
1. **`confuscsharpnator.Shared`** — zawiera minimalny wspólny kontrakt (`IObfuscationFeatureInfo`), dzięki któremu okno WinForms (`UI.WinForms`) potrafi wyświetlić checkboxy dla passów bez posiadania bezpośredniej zależności od całego `Core` ani Roslyna.
2. **`confuscsharpnator.Core`** — całe „serce” aplikacji. Nie wie nic o WinForms, nie wie nic o kontenerze DI i **nie wie nic o projektach testowych** (brak `InternalsVisibleTo`). Wewnątrz dzieli się na:
   - **`Abstractions/`** — czyste interfejsy. **Ważna zasada Clean Architecture:** żaden interfejs w `Abstractions/` nie zależy od konkretnych klas z `Models/`, `Infrastructure/`, `Passes/` ani `Workers/`. Dlatego np. wprowadziliśmy `IObfuscationContext` zamiast przekazywać w interfejsach konkretną klasę `ObfuscationContext`.
   - **`Models/`** — główny orkiestrator (`ObfuscationService`), implementacja kontekstu (`ObfuscationContext`) oraz lekkie modele danych (`PublishModels`).
   - **`Infrastructure/`** — operacje techniczne i systemowe: zapis/kopiowanie plików (`FileWriter`), katalog tymczasowy (`TemporaryDirectory`), uruchamianie procesów (`ProcessRunner`), wybór dodatkowych plików (`AdditionalFileSelector`, `SafeFileEnumerator`, `GlobMatcher`, `PathValidator`), odczyt `.csproj` (`ProjectMetadataReader`), walidacja TFM/RID (`TargetFrameworkResolver`).
   - **`Passes/`** — konkretne techniki obfuskacji (`IObfuscatorStep`) oraz krok końcowy (`PackingAndCompressionPass : IPostSaveObfuscatorStep`).
   - **`Workers/`** — wyspecjalizowane klasy wykonawcze dla passów (np. `DotNetPublishWorker`).
   - **`Extensions/`** — reużywalne metody rozszerzające, np. interpretacja atrybutu `[Obfuscation]` (`ObfuscationRulesExtensions`).
3. **`confuscsharpnator.UI.WinForms`** — wyłącznie warstwa widoku (wzorzec **MVP — Model-View-Presenter**). `MainView` nie ma logiki biznesowej: zbiera ścieżki i zaznaczone opcje, emituje zdarzenia (`Obfuscate`, `ViewClosing`) i potrafi wyświetlić okienko z komunikatem (`ShowMessage`).
4. **`confuscsharpnator.Presentation`** — zawiera:
   - `MainPresenter` — łączy widok z `IObfuscationService`, waliduje dane wejściowe, blokuje UI na czas pracy (`FreezeActions`), łapie błędy krytyczne i wyświetla ostrzeżenia.
   - `Program.cs` — tzw. **Composition Root** (jedyne miejsce, gdzie spinamy interfejsy z konkretnymi implementacjami w kontenerze Dependency Injection). Dzięki skanowaniu przez refleksję dodanie nowego passa (`IObfuscatorStep` lub `IPostSaveObfuscatorStep`) automatycznie rejestruje go w DI i sprawia, że jego checkbox sam pojawia się w UI (zasada **Open/Closed — OCP**).

### Dlaczego NIE każda klasa ma interfejs?
W Clean Architecture interfejsy tworzymy tam, gdzie istnieje **granica warstwy** albo **operacja wejścia/wyjścia (I/O, system plików, procesy OS)**, którą chcemy móc podmienić lub zamockować w testach:
- **Mają interfejs:** `IFileWriter`, `ISafeFileEnumerator`, `IAdditionalFileSelector`, `IProcessRunner`, `IDotNetPublishWorker`, `IObfuscationService`, `IObfuscationContext`, `IObfuscatorStep`, `IPostSaveObfuscatorStep`.
- **Nie mają interfejsu (celowo!):** `GlobMatcher`, `PathValidator`, `TargetFrameworkResolver`, `ProjectMetadataReader`, `TemporaryDirectory`. To proste, jednofunkcyjne klasy pomocnicze (czysta logika deterministyczna albo cienki wrapper korzystający już z `IProcessRunner`). Tworzenie dla nich interfejsów 1:1 byłoby zbędnym komplikowaniem kodu (*over-engineering*).

---

## 3. Przepływ działania programu krok po kroku

Poniższy schemat pokazuje dokładnie, co dzieje się od kliknięcia przycisku **„Zaciemnij”** do końca operacji:

```mermaid
flowchart TD
    Start["Użytkownik klika 'Zaciemnij' w MainView"] --> Val["MainPresenter waliduje ścieżki i zaznaczone kroki"]
    Val --> Init["ObfuscationService.InitializeAsync<br/>(MSBuildWorkspace otwiera .sln / .slnx)"]
    Init --> Obf["ObfuscationService.Obfuscate<br/>(uruchamia wybrane w UI IObfuscatorStep<br/>rosnąco wg ExecutionOrder, potem Name)"]
    Obf --> Branch{"Czy wybrano w UI jakiś<br/>IPostSaveObfuscatorStep<br/>(np. Pakowanie i Kompresja)?"}

    Branch -- "NIE (tryb zwykły)" --> DirectSave["SaveSolutionToDirectoryAsync({out})<br/>Tor 1: pliki z Roslyna (tekst)<br/>Tor 2: pliki z .copy (binarnie 1:1)"]
    DirectSave --> WarnCheck

    Branch -- "TAK (tryb z pakowaniem)" --> TempDir["using var temp = new TemporaryDirectory()<br/>tworzy {temp}/confuscsharpnator/{guid}"]
    TempDir --> TempSave["SaveSolutionToDirectoryAsync(temp)<br/>zapisuje pełną solucję (Roslyn + .copy)"]
    TempSave --> PostSteps["Uruchamia wybrane IPostSaveObfuscatorStep.ProcessAsync<br/>(rosnąco wg ExecutionOrder, potem Name)<br/>np. dotnet publish -> wynik w {out}"]
    PostSteps --> DisposeTemp["Dispose() usuwa katalog tymczasowy"]
    DisposeTemp --> WarnCheck

    WarnCheck{"Czy w ObfuscationContext<br/>są ostrzeżenia?"}
    WarnCheck -- "TAK" --> ShowWarn["MainPresenter pokazuje okno<br/>'Zakończono z ostrzeżeniami' (zgrupowane wg passa)"]
    WarnCheck -- "NIE" --> ShowOk["MainPresenter pokazuje okno<br/>'Zaciemnianie zakończyło się pomyślnie!'"]
```

### Kluczowe reguły kolejności i sterowania
- **UI jest nadrzędnym włącznikiem:** uruchamiają się wyłącznie kroki zaznaczone przez użytkownika w interfejsie.
- **Deterministyczna kolejność:** zarówno passy w pamięci (`IObfuscatorStep`), jak i kroki końcowe (`IPostSaveObfuscatorStep`), wykonują się **rosnąco po `ExecutionOrder`**, a gdy dwa kroki mają ten sam numer — **alfabetycznie po `Name`**.
- **Jawne rozgałęzienie zamiast ukrytych flag:** w `ObfuscationContext` nie ma żadnych ukrytych flag w stylu `FilesWritten`. Orkiestrator (`ObfuscationService.SaveAsync`) sam jawnie decyduje, czy zapisuje od razu do `{out}`, czy do `{temp}` i przekazuje pałeczkę krokom `IPostSaveObfuscatorStep`.

---

## 4. Omówienie poszczególnych modułów (co robią i po co)

### 4.1. Zapis dwutorowy (`FileWriter` + `ObfuscationService.SaveSolutionToDirectoryAsync`)
**Problem, który rozwiązujemy:**
Zapisując zobfuskowaną solucję, mamy dwa różne typy plików:
1. Pliki tekstowe z Roslyna (zmodyfikowany kod `.cs`) oraz strukturalne (`.sln`/`.slnx`, `.csproj`).
2. Dodatkowe pliki projektu wskazane w `confuscsharpnator.copy` — często **binarne** (`.png`, `.ico`, `.ttf`, `.dll`, bazy danych).

Gdybyśmy wszystko czytali przez `File.ReadAllTextAsync` i zapisywali jako tekst UTF-8, **pliki binarne zostałyby trwale uszkodzone**.

**Rozwiązanie (dwa tory w `IFileWriter` / `FileWriter`):**
- **Tor 1 (`WriteAllFilesAsync`):** zapisuje równolegle pliki tekstowe z pamięci Roslyna i pliki strukturalne.
- **Tor 2 (`CopyFilesAsync`):** kopiuje pliki z `confuscsharpnator.copy` **binarnie 1:1** strumieniami (`FileStream.CopyToAsync`), bez żadnego dekodowania znaków.

**Dodatkowe zabezpieczenia w zapisie:**
- **Ścisły priorytet Roslyna:** przed uruchomieniem Toru 2 odfiltrowujemy z listy `.copy` wszystkie ścieżki obecne już w słowniku Roslyna (`outputFiles`). Dzięki temu nawet bardzo szeroka maska `**/*` w `confuscsharpnator.copy` **nigdy nie nadpisze** zobfuskowanego kodu oryginalnym `.cs`.
- **Obsługa multi-targeting:** jeśli jeden `.csproj` ma `<TargetFrameworks>net8.0;net10.0</TargetFrameworks>`, Roslyn tworzy dla niego **dwa obiekty `Project`** wskazujące na te same pliki `.csproj` i `.cs`. Słownik `outputFiles` deduplikuje ścieżki (na Windows bez rozróżniania wielkości liter), unikając wielokrotnego czytania i konfliktów.
- **Zaciemnianie w miejscu (`source == target`):** jeśli użytkownik wybierze jako folder wyjściowy ten sam katalog co wejściowy, w `FileWriter.CopyFilesAsync` porównujemy kanoniczne ścieżki (`Path.GetFullPath`). Gdy źródło i cel to ten sam plik, kopiowanie jest pomijane — w przeciwnym razie jednoczesne otwarcie strumienia odczytu i zapisu (`FileMode.Create`) na tym samym pliku wywołałoby `IOException` albo wyzerowało plik do 0 bajtów!

---

### 4.2. Bezpieczne dołączanie zasobów (`confuscsharpnator.copy`)
**Problem, który rozwiązujemy:**
Kopiowanie „jak leci” całego folderu solucji grozi wyciekiem sekretów (`secrets.json`, `.env`), historii repozytorium (`.git`) oraz śmieci kompilacji (`bin/`, `obj/`).

Dlatego przyjęto model **ścisłej białej listy (opt-in)**: domyślnie trafiają tylko `.sln`/`.slnx`, `.csproj` i `.cs`, a dodatkowe pliki użytkownik dopisuje w opcjonalnym pliku `confuscsharpnator.copy` w katalogu docelowej solucji.

Logika została rozbita na 4 małe klasy (zasada **Single Responsibility — SRP**):
1. **`AdditionalFileSelector`** (`IAdditionalFileSelector`) — czyta `confuscsharpnator.copy`, pomija puste linie i komentarze `#`, pilnuje twardej blokady katalogów `bin`, `obj`, `.git` oraz łączy pozostałe komponenty.
2. **`GlobMatcher`** — zamienia wzorce glob (`*`, `**`, `?`) na wyrażenia regularne `Regex` (np. `**/*.png` pasuje zarówno na poziomie głównym, jak i w dowolnym podkatalogu, a `*.json` tylko w katalogu głównym).
3. **`PathValidator`** — ochrona bezpieczeństwa przed atakiem **Path Traversal**:
   - `IsSafeRelativePattern` odrzuca ścieżki bezwzględne (`C:\...`, `/etc/...`) oraz zawierające `..`.
   - `IsPathWithinRoot` sprawdza kanoniczne ścieżki przez `Path.GetFullPath` z dopisanym separatorem katalogu na końcu `rootPath`. **Dlaczego ten separator na końcu jest kluczowy?** Bo bez niego prefiks `C:\proj` fałszywie pasowałby do `C:\proj_tajne\hasla.txt`!
4. **`SafeFileEnumerator`** (`ISafeFileEnumerator`) — przechodzi drzewo katalogów iteracyjnie (na stosie `Stack<string>`), od razu **nie wchodząc** do `bin`, `obj`, `.git` (szybkość!) oraz **pomijając dowiązania symboliczne / punkty ponownej analizy (`FileAttributes.ReparsePoint`)**, aby symlink nie wyprowadził programu poza katalog solucji.

---

### 4.3. System ostrzeżeń (`ObfuscationContext` / `IObfuscationContext`)
**Problem, który rozwiązujemy:**
Nie każdy problem podczas obfuskacji powinien przerywać całą operację. Przykładowo: projekt multi-targeting ma `net8.0` i stary `net48`. `net8.0` da się spakować, a `net48` trzeba pominąć i poinformować o tym użytkownika.

**Rozwiązanie:**
- **Błędy krytyczne** (np. brak pliku solucji, błąd kompilacji w `dotnet publish`, brak `dotnet` w `PATH`) → **rzucają wyjątek** z polskim komunikatem i przerywają proces.
- **Problemy nieblokujące** (pominięty stary TFM, wykluczenie projektu atrybutem, brak projektów wykonywalnych) → trafiają przez `context.AddWarning(passName, message)` do `ConcurrentDictionary<string, ConcurrentQueue<string>>`.
  - Dlaczego `ConcurrentDictionary` + `ConcurrentQueue`? Bo gwarantuje bezpieczeństwo wątkowe (nawet gdyby passy działały równolegle) i pozwala zapisać **wiele ostrzeżeń z tego samego passa** w kolejności dodania (FIFO), bez nadpisywania poprzednich.
- Na koniec `MainPresenter` pyta `IObfuscationService.GetWarnings()` i jeśli lista jest niepusta, wyświetla jedno czytelne okno z ostrzeżeniami zgrupowanymi per pass.

---

### 4.4. Katalog tymczasowy (`TemporaryDirectory`)
Gdy włączone jest pakowanie, `dotnet publish` musi skompilować **zobfuskowany** kod (a nie oryginalny z dysku użytkownika) i nie powinien zaśmiecać katalogu wyjściowego `{out}` plikami pośrednimi `.cs`/`.csproj`.

- `TemporaryDirectory` tworzy unikalny katalog `{temp}/confuscsharpnator/{guid}`.
- Implementuje **`IDisposable`** i jest używana w bloku `using var tempDirectory = new TemporaryDirectory();` — dzięki temu katalog tymczasowy zostanie usunięty automatycznie **nawet wtedy, gdy w trakcie `dotnet publish` poleci wyjątek**.
- Posiada flagę `KeepOnDispose` (do ewentualnego debugowania) oraz przechwytuje `IOException`/`UnauthorizedAccessException` przy sprzątaniu, aby problem ze zwolnieniem uchwytu pliku nigdy nie zamaskował właściwego błędu z kompilacji.
- **Ważne:** przy włączonym pakowaniu nie kopiujemy ręcznie plików `.copy` ani z `temp` do `{out}` — pliki `.copy` trafiają do `temp`, a o tym, co ma wejść w finalną paczkę, decyduje `dotnet publish` zgodnie z regułami `.csproj`.

---

### 4.5. Sterowanie z poziomu kodu: atrybut `[Obfuscation]` (`ObfuscationRulesExtensions`)
Deweloper może włączyć dany krok w UI dla całej solucji, ale jednocześnie wyłączyć go dla jednego projektu, klasy albo metody w kodzie, korzystając ze standardowego atrybutu .NET: `System.Reflection.ObfuscationAttribute`.

Przykład użycia w docelowym projekcie C#:
```csharp
using System.Reflection;

// Wyłącz pakowanie tylko dla tego projektu:
[assembly: Obfuscation(Feature = "Packing_and_Compression", Exclude = true)]

// Albo wyłącz wszystko w projekcie, ale zostaw pakowanie włączone:
[assembly: Obfuscation(Feature = "all", Exclude = true)]
[assembly: Obfuscation(Feature = "Packing_and_Compression", Exclude = false)]

// Albo ustaw tryb framework-dependent (np. pod Docker z zainstalowanym runtime):
[assembly: Obfuscation(Feature = "Packing_and_Compression:SelfContained=false")]
```

**Reguły pierwszeństwa zaimplementowane w `ObfuscationRulesExtensions` (gotowe dla wszystkich przyszłych passów):**

| Reguła | Zasada działania | Przykład |
| :--- | :--- | :--- |
| **1. Specyficzność** | Konkretna nazwa passa (`Feature = "Rename"`) **zawsze wygrywa** z ogólnym `Feature = "all"`. | Assembly ma `all, Exclude = true` oraz `Rename, Exclude = false` → `Rename` się wykona. |
| **2. Hierarchia (od najbliższego)** | W ramach tej samej specyficzności poziom niższy nadpisuje poziom wyższy (`metoda` → `klasa` → `assembly`). | Klasa ma `Rename, Exclude = true`, a metoda w niej ma `Rename, Exclude = false` → metoda zostanie zobfuskowana. |
| **3. Dziedziczenie (`ApplyToMembers`)** | Domyślnie `ApplyToMembers = true` (reguła schodzi na elementy podrzędne). Gdy `ApplyToMembers = false`, reguła dotyczy **tylko bezpośrednio oznaczonego symbolu** i nie jest dziedziczona. | Klasa ma `Rename, Exclude = true, ApplyToMembers = false` → nazwa klasy nie zmieni się, ale jej metody już tak. |
| **4. Opcje konfiguracyjne** | Zapis `Feature = "<Pass>:<Klucz>=<Wartość>"` przekazuje opcję (np. `SelfContained=false`), **nie wyłączając przy tym passa** (mimo że w .NET domyślna wartość `ObfuscationAttribute.Exclude` to `true`!). | `[assembly: Obfuscation(Feature = "Packing_and_Compression:SelfContained=false")]` nie wyklucza projektu z pakowania, tylko przełącza `SelfContained` na `false`. |

---

### 4.6. Pakowanie i kompresja (`PackingAndCompressionPass` + komponenty)
Zgodnie z Clean Architecture krok 4 nie jest jedną wielką klasą, lecz zespołem 5 małych, wyspecjalizowanych klas:

1. **`PackingAndCompressionPass`** (`IPostSaveObfuscatorStep`, `ExecutionOrder = 1000`):
   - Wybiera z `Solution` wyłącznie projekty wykonywalne (`OutputKind.ConsoleApplication` i `OutputKind.WindowsApplication`). Biblioteki klas (`DynamicallyLinkedLibrary`) są pomijane jako główne cele (zostaną i tak dołączone automatycznie podczas publikacji aplikacji, która z nich korzysta).
   - Grupuje/deduplikuje projekty po `project.FilePath` (ochrona przed multi-targetingiem).
   - Sprawdza `[assembly: Obfuscation]` — jeśli projekt jest wykluczony, zapisuje ostrzeżenie i go pomija.
   - **Przelicza ścieżkę `.csproj` z oryginalnego repozytorium na katalog tymczasowy `{temp}`**, żeby kompilować kod po obfuskacji, a nie oryginalny!
   - Dobiera strukturę katalogu wyjściowego:
     - 1 projekt + 1 poprawny TFM → bezpośrednio do `{out}/`,
     - wiele projektów lub wiele TFM → podkatalogi `{out}/{NazwaProjektu}/{TFM}/` (żeby pliki `.exe` nie nadpisały się nawzajem).
   - Wyznacza `SelfContained` w kolejności: atrybut `[assembly: Obfuscation(...)]` → `<SelfContained>` w `.csproj` → domyślnie `true`.
   - **Ważny detal techniczny .NET:** kompresja pojedynczego pliku (`EnableCompressionInSingleFile=true`) jest wspierana przez .NET SDK **wyłącznie** przy `SelfContained=true`. Gdy deweloper wymusi `SelfContained=false` (np. pod kontener Docker), pass automatycznie ustawia `EnableCompressionInSingleFile=false` i dopisuje ostrzeżenie, zamiast wywołać błąd kompilacji `NETSDK`.
2. **`ProjectMetadataReader`**:
   - Odczytuje `<TargetFramework>`, `<TargetFrameworks>` i `<SelfContained>` za pomocą `dotnet msbuild -getProperty:...` (co poprawnie uwzględnia nawet właściwości odziedziczone z `Directory.Build.props`!).
   - Wyciąga blok JSON między pierwszą `{` a ostatnią `}` (odporność na ewentualne komunikaty ostrzegawcze MSBuild przed JSON-em) oraz posiada bezpieczny fallback na bezpośrednie parsowanie XML (`XDocument`).
3. **`TargetFrameworkResolver`**:
   - Wymaga minimum **`.NET 6.0`** (wcześniej `EnableCompressionInSingleFile` nie istniało).
   - Odrzuca z polskim komunikatem starsze platformy (`net48`, `netcoreapp3.1`, `net5.0`, `netstandard2.1`) oraz platformy mobilne (`-android`, `-ios`, `-maccatalyst`, `-tizen`).
   - Dobiera **RID (Runtime Identifier)**:
     - uniwersalne TFM (`net8.0`, `net10.0`) → RID bieżącego systemu i architektury (np. `win-x64`, `linux-x64`, `osx-arm64`),
     - TFM windowsowe (`net10.0-windows`) → `win-*` (a przy uruchomieniu na Linux/macOS dodatkowo flaga `EnableWindowsTargeting=true`).
4. **`DotNetPublishWorker`** (`IDotNetPublishWorker`):
   - Składa bezpieczną listę argumentów dla `dotnet publish` (`-c Release`, `-f`, `-r`, `-o`, `--self-contained`, `-p:PublishSingleFile=true`, `-p:EnableCompressionInSingleFile=...`) i przy niezerowym kodzie wyjścia rzuca wyjątek z pełną diagnostyką kompilatora.
5. **`ProcessRunner`** (`IProcessRunner`):
   - Jedyne miejsce w projekcie dotykające klasy `System.Diagnostics.Process`.
   - Przekazuje argumenty przez `ArgumentList` (odporność na spacje w ścieżkach i brak ryzyka *command injection*).
   - Czyta `StandardOutput` i `StandardError` **równolegle** (`ReadToEndAsync` przed `WaitForExitAsync`) — **dlaczego?** Bo w .NET synchroniczne czekanie na zakończenie procesu przed opróżnieniem buforów `stdout`/`stderr` prowadzi do klasycznego zakleszczenia (*deadlock*), gdy proces wypisze dużo tekstu!

---

## 5. Ściągawka na obronę — najczęstsze pytania komisji

### 1. Dlaczego użyto Roslyna zamiast modyfikacji skompilowanych plików IL (np. Mono.Cecil / dnlib)?
Bo Roslyn operuje na pełnym drzewie składni (AST) i modelu semantycznym kodu C#. Pozwala to bezpiecznie modyfikować kod źródłowy (np. zmieniać nazwy z zachowaniem wszystkich referencji, usuwać komentarze, zaciemniać wyrażenia), a wynikowy kod nadal jest poprawnym projektem C#, który można normalnie skompilować albo spakować przez `dotnet publish` z zachowaniem wszystkich optymalizacji kompilatora i JIT.

### 2. Dlaczego w `ObfuscationService.Obfuscate` za każdym razem przypisujemy `currentSolution = step.Process(currentSolution, _context)`?
Ponieważ obiekty Roslyna (`Solution`, `Project`, `Document`, `SyntaxTree`) są **niemutowalne (immutable)**. Każdy krok nie modyfikuje obiektu w miejscu, tylko zwraca nową wersję `Solution` z naniesionymi zmianami (współdzieląc niezmienione fragmenty pamięci). Gdyby nie przypisać wyniku, wszystkie modyfikacje zostałyby utracone.

### 3. Dlaczego rozdzielono `IObfuscatorStep` od `IPostSaveObfuscatorStep`?
Bo `IObfuscatorStep` działa w pamięci RAM na drzewie Roslyna przed zapisem na dysk, natomiast krok pakowania (`dotnet publish`) wymaga fizycznie zapisanych na dysku, już zobfuskowanych plików `.cs`, `.csproj` i zasobów `.copy`. Rozdzielenie interfejsów usuwa konieczność stosowania ukrytych flag w kontekście i wymusza poprawną fazę wykonania na poziomie typów. Oba interfejsy dziedziczą po `IObfuscationFeatureInfo`, więc w UI pojawiają się jednolicie jako opcje do zaznaczenia.

### 4. Jak spełniona jest zasada Clean Architecture i odwrócenia zależności (DIP)?
- `Core.Abstractions` zawiera wyłącznie abstrakcje i **nie ma żadnej zależności** od `Core.Models`, `Infrastructure`, `Passes` ani `Workers`.
- Warstwa `UI.WinForms` nie zależy od `Core` — zna tylko `Shared`.
- Wszystkie zależności wstrzykiwane są przez konstruktor, a spina je wyłącznie Composition Root w `Presentation/Program.cs`.
- Projekty produkcyjne nie mają żadnej wiedzy o projektach testowych (brak `InternalsVisibleTo`).

### 5. Dlaczego nie każda klasa w `Infrastructure` ma własny interfejs?
Interfejsy wprowadzamy tam, gdzie stanowią granicę warstwy lub operację I/O (dysk, procesy OS, orkiestrator), aby umożliwić podmianę implementacji i izolowane testy jednostkowe (np. `IFileWriter`, `IProcessRunner`, `ISafeFileEnumerator`, `IDotNetPublishWorker`). Czyste, deterministyczne klasy bez efektów ubocznych (`GlobMatcher`, `PathValidator`, `TargetFrameworkResolver`) są testowalne bezpośrednio jako konkretne klasy — dodawanie im interfejsów bez drugiej implementacji byłoby zbędną komplikacją.

### 6. Jak chronisz użytkownika przed atakiem Path Traversal i wyciekiem danych z `confuscsharpnator.copy`?
Wielowarstwowo (*defense in depth*):
1. Domyślnie działa biała lista (kopiowane są tylko pliki z Roslyna i strukturalne).
2. `PathValidator` odrzuca ścieżki bezwzględne i segmenty `..` oraz weryfikuje `Path.GetFullPath(candidate)` względem `rootPath + Path.DirectorySeparatorChar` (chroni przed kolizją prefiksów katalogów).
3. `SafeFileEnumerator` twardo pomija `bin`, `obj`, `.git` oraz dowiązania symboliczne (`FileAttributes.ReparsePoint`).
4. `ObfuscationService` odfiltrowuje z `.copy` wszystkie ścieżki już zapisane z Roslyna (priorytet Roslyna).

### 7. Dlaczego zapis w `FileWriter` ma dwa tory (tekstowy i binarny) i co się dzieje przy zaciemnianiu w miejscu?
Zapis tekstowy (`WriteAllTextAsync`) dekoduje/koduje tekst w UTF-8, co zniszczyłoby pliki binarne (obrazki, ikony, czcionki, DLL). Dlatego pliki z `.copy` są kopiowane strumieniowo 1:1 (`CopyFilesAsync`). Przy zaciemnianiu w miejscu (`źródło == cel`) `CopyFilesAsync` wykrywa identyczną ścieżkę kanoniczną i pomija kopiowanie, żeby uniknąć `IOException` i wyzerowania pliku.

### 8. Jak obsługujecie projekty multi-targeting (np. `<TargetFrameworks>net8.0;net10.0</TargetFrameworks>`)?
Roslyn tworzy osobny obiekt `Project` dla każdego TFM, mimo że wskazują na ten sam plik `.csproj` i te same pliki `.cs`.
- Podczas zapisu (`SaveSolutionToDirectoryAsync`) deduplikujemy ścieżki w `outputFiles`, żeby nie zapisywać i nie czytać tych samych plików wielokrotnie.
- Podczas pakowania (`PackingAndCompressionPass`) grupujemy projekty po `project.FilePath`, odczytujemy listę TFM raz na `.csproj`, pomijamy nieobsługiwane TFM z ostrzeżeniem, a poprawne publikujemy do rozdzielonych podkatalogów `{out}/{NazwaProjektu}/{TFM}/`.

### 9. Dlaczego przy `SelfContained=false` wyłączacie kompresję pojedynczego pliku?
Kompresja paczki pojedynczego pliku (`EnableCompressionInSingleFile=true`) w .NET wymaga wbudowanego hosta *self-contained*, który potrafi rozpakować zasoby przy starcie. W trybie *framework-dependent* (`SelfContained=false`, przydatnym np. w kontenerach Docker z gotowym runtime) MSBuild odrzuca tę flagę błędem. Dlatego automatycznie wyłączamy wtedy kompresję i informujemy o tym użytkownika ostrzeżeniem.

### 10. Dlaczego w `ProcessRunner` odczytujemy `StandardOutput` i `StandardError` asynchronicznie przed `WaitForExitAsync`?
Systemowy bufor potoku (*pipe*) ma ograniczony rozmiar (zwykle kilka kilobajtów). Jeśli proces potomny (`dotnet publish`) zapisze dużo logów na `stdout` lub `stderr`, a proces nadrzędny najpierw czeka na `WaitForExitAsync()`, proces potomny zablokuje się czekając na opróżnienie bufora, a nadrzędny będzie wiecznie czekał na zakończenie potomnego — powstaje zakleszczenie (*deadlock*). Równoległy `ReadToEndAsync` obu strumieni całkowicie eliminuje ten problem.

### 11. Dlaczego w projekcie pojawiło się `<RollForward>LatestMajor</RollForward>` i wczesne wywołanie `MSBuildLocator.RegisterDefaults()`?
- `MSBuildLocator.RegisterDefaults()` musi zostać wywołany na samym początku `Main()`, **zanim** CLR załaduje jakiekolwiek typy z `Microsoft.Build.*` / Roslyna (inaczej locator nie może podmienić ścieżki ładowania bibliotek MSBuild).
- `<RollForward>LatestMajor</RollForward>` rozwiązuje sytuację, gdy projekt celuje w `net10.0`, a na maszynie jest zainstalowane wyłącznie nowsze `.NET 11 SDK` — runtime podnosi się wtedy do `.NET 11`, dzięki czemu `MSBuildLocator` potrafi załadować `MSBuild.dll` z `.NET 11 SDK` (runtime `.NET 10` nie mógłby załadować bibliotek skompilowanych pod `.NET 11`).

### 12. Jak testujecie `PackingAndCompressionPass` bez uruchamiania prawdziwego `dotnet publish`?
Dzięki podziałowi na `Pass` + `IDotNetPublishWorker` + `IProcessRunner` oraz `ProjectMetadataReader` + `TargetFrameworkResolver`:
- Logikę reguł `[Obfuscation]` i doboru RID/TFM testujemy czysto w pamięci (milisekundy, bez dysku i bez procesów).
- W testach `PackingAndCompressionPass` tworzymy lekką solucję w pamięci przez Roslynowy `AdhocWorkspace`, mockujemy `IDotNetPublishWorker` i `IProcessRunner` przez `Moq` i weryfikujemy dokładnie: czy wywołano publikację dla właściwych projektów, czy przeliczono ścieżki na `{temp}`, czy utworzono poprawne katalogi wyjściowe i czy zapisano właściwe ostrzeżenia w `ObfuscationContext`.
