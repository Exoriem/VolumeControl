# VolumeControl

Mikser głośności dla Windows z limitem, który ścisza za głośne dźwięki. Autor: [Exoriem](https://github.com/Exoriem).

Pobierz `VolumeControl.exe` z [wydań](https://github.com/Exoriem/VolumeControl/releases/latest) i uruchom. To jeden plik, bez instalacji. Wymaga Windows 10/11 64-bit i [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).

## Funkcje

- **Mikser:** głośność systemu i każdej aplikacji osobno, wyciszanie, zmiana urządzenia wyjściowego; wartość można przeciągnąć, zmienić kółkiem myszy albo wpisać
- **Osobne urządzenie dla aplikacji:** np. gra na słuchawkach, a muzyka na głośnikach (menu „…” przy aplikacji)
- **Limit:** dla całego systemu albo osobno dla aplikacji; podgłaśniasz ciche dźwięki (np. kroki w grze), a głośne (strzały) są ściszane do ustawionego poziomu
- **Powrót po głośnym dźwięku:** natychmiast, szybki, normalny lub wolny
- **Wyciszanie w tle:** aplikacja milknie, gdy jej okno nie jest aktywne
- **Zasobnik:** ikona obok zegara może zastąpić systemowy głośnik; fale robią się żółte, gdy limit działa
- **Skróty klawiszowe:** działają też w grach
- **Języki:** polski i angielski

Ikona: lewy przycisk otwiera mikser, środkowy wycisza, prawy pokazuje menu, a kółko zmienia głośność.

Gdy mikser jest otwarty, kółko zmienia głośność systemu na całym ekranie, dopóki nie klikniesz gdzie indziej. Nad suwakiem aplikacji zmienia głośność tej aplikacji.

## Jak działa limit

- Program co około 4 ms czyta poziom każdej aplikacji i ścisza tylko tę, która przekracza limit. Głośności systemu nie rusza.
- Reakcja trwa około 12 ms, więc sam początek głośnego dźwięku przechodzi.
- Limit jest w skali suwaka systemu: 20 znaczy „nigdy głośniej niż przy głośności systemu 20”.
- Po zamknięciu programu, także po awarii i ponownym uruchomieniu, aplikacje wracają do swojej głośności.

## Budowanie

`build.ps1` (potrzebny .NET 10 SDK), wynik w `dist\VolumeControl.exe`. Do uruchomienia wystarczy Windows 10/11 64-bit i .NET 10 Desktop Runtime.

- `src\Audio\` - silnik: sesje i urządzenia Windows (`AudioEngine.cs`), limiter (`Limiter.cs`), Core Audio (`CoreAudio.cs`)
- `src\Shell\` - ikona w zasobniku, skróty klawiszowe, autostart
- `src\UI\` - okno, suwaki i mierniki, kolory
- `src\Loc.cs` - teksty PL/EN

Parametry: `--tray` uruchamia bez okna, `--quit` zamyka działający program. Ustawienia i log: `%APPDATA%\VolumeControl`. Zmienna `VOLUMECONTROL_DATA` wskazuje inny folder, np. do testów.
