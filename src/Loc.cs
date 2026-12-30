using System.Globalization;
using System.Windows;

namespace VolumeControl;

/// Interface texts. XAML uses {DynamicResource L.key}, so switching the language updates open windows at once.
public static class Loc
{
    static readonly Dictionary<string, (string Pl, string En)> Texts = new()
    {
        ["More"] = ("Więcej opcji", "More options"),
        ["Limit"] = ("Limit", "Limit"),
        ["LimitTip"] = ("Ściszaj tę aplikację, gdy przekroczy ustawiony poziom", "Turn this app down when it goes over the level you set"),
        ["LimitBarTip"] = ("Przeciągnij żółty znacznik: głośniej niż tu nie będzie", "Drag the yellow marker: it won't get louder than this"),
        ["LimitName"] = ("Limit głośności", "Volume limit"),
        ["Mute"] = ("Wycisz", "Mute"),
        ["MuteAll"] = ("Wycisz wszystko", "Mute everything"),
        ["Settings"] = ("Ustawienia", "Settings"),
        ["Pin"] = ("Przypnij", "Pin"),
        ["PinTip"] = ("Przypnij: okno zostaje na wierzchu i można je przesuwać", "Pin: the window stays on top and can be moved"),
        ["DeviceTip"] = ("Zmień urządzenie wyjściowe", "Change output device"),
        ["SoundPanel"] = ("Urządzenia dźwięku: głośniki, mikrofony", "Sound devices: speakers, microphones"),
        ["NoDevice"] = ("Brak urządzenia wyjściowego", "No output device"),
        ["Master"] = ("Głośność systemu", "System volume"),
        ["GlobalLimit"] = ("Limit dla wszystkiego", "Limit everything"),
        ["GlobalOff"] = ("Podgłaśniaj śmiało: nic nie przebije ustawionego poziomu", "Turn it up safely: nothing gets past the level you set"),
        ["GlobalOn"] = ("Głośne dźwięki są ściszane do żółtego znacznika", "Loud sounds are turned down to the yellow marker"),
        ["GlobalTip"] = ("Przeciągnij żółty znacznik. 20 znaczy: nigdy głośniej niż przy głośności systemu 20.", "Drag the yellow marker. 20 means: never louder than at system volume 20."),
        ["Conflict"] = ("Sound Lock też jest włączony i sam rusza głośnością systemu. Zamknij go, żeby programy sobie nie przeszkadzały.", "Sound Lock is also running and moves the system volume by itself. Close it so the two don't get in each other's way."),
        ["Empty"] = ("Nic teraz nie gra. Aplikacje pojawią się tutaj, gdy odtworzą dźwięk.", "Nothing is playing. Apps show up here once they make a sound."),
        ["BackTip"] = ("Wróć do miksera", "Back to the mixer"),
        ["Back"] = ("Wróć", "Back"),
        ["Language"] = ("Język", "Language"),
        ["Release"] = ("Powrót po głośnym dźwięku", "Recovery after a loud sound"),
        ["Instant"] = ("Natychmiast", "Instant"),
        ["Fast"] = ("Szybki", "Fast"),
        ["Normal"] = ("Normalny", "Normal"),
        ["Slow"] = ("Wolny", "Slow"),
        ["InstantHint"] = ("Pełna głośność wraca od razu. Przy serii strzałów może skakać.", "Full volume returns at once. It may jump around during rapid fire."),
        ["FastHint"] = ("Do gier: zaraz po strzale znów słychać kroki.", "For games: footsteps are back right after a shot."),
        ["NormalHint"] = ("Uniwersalny: seria strzałów ścisza raz, bez pompowania.", "All-round: a burst of shots is turned down once, without pumping."),
        ["SlowHint"] = ("Do filmów i muzyki: głośność zmienia się najłagodniej.", "For films and music: the gentlest volume changes."),
        ["Autostart"] = ("Uruchamiaj z Windows", "Start with Windows"),
        ["Replace"] = ("Zastąp ikonę głośności Windows", "Replace the Windows volume icon"),
        ["SpeakerExperiment"] = ("Windows 11 • Funkcja testowa. Moduł zmienia widoczność głośnika w Eksploratorze Windows.", "Windows 11 • Experimental. A module changes speaker visibility in Windows Explorer."),
        ["SpeakerHidden"] = ("Głośnik Windows ukryty. Wyłącz opcję, aby go przywrócić.", "Windows speaker hidden. Turn this off to restore it."),
        ["SpeakerFailed"] = ("Nie potwierdzono ukrycia głośnika. Ta wersja paska może być nieobsługiwana.", "Could not confirm the speaker was hidden. This taskbar version may be unsupported."),
        ["ReplaceHint"] = ("Ukrywa systemowy głośnik, dopóki działa VolumeControl. Naszą ikonę przeciągnij spod strzałki ^ na pasek.", "Hides the system speaker while VolumeControl runs. Drag our icon from under the ^ arrow to the taskbar."),
        ["Hotkeys"] = ("Skróty klawiszowe", "Keyboard shortcuts"),
        ["HotkeysHint"] = ("Działają też w grach. Kliknij pole i wciśnij kombinację, Backspace usuwa.", "They work in games too. Click a field and press a combination, Backspace clears it."),
        ["HkOpen"] = ("Otwórz mikser", "Open the mixer"),
        ["HkLimit"] = ("Włącz lub wyłącz limit", "Turn the limit on or off"),
        ["HkMute"] = ("Wycisz aktywne okno", "Mute the active window"),
        ["HkUp"] = ("Aktywne okno głośniej", "Active window louder"),
        ["HkDown"] = ("Aktywne okno ciszej", "Active window quieter"),
        ["HkNone"] = ("Brak", "None"),
        ["HkPress"] = ("Wciśnij skrót…", "Press a shortcut…"),
        ["HkNeedMod"] = ("Dodaj Ctrl, Alt lub Win", "Add Ctrl, Alt or Win"),
        ["HkAltGr"] = ("Ctrl+Alt+litera blokuje polskie znaki", "Ctrl+Alt+letter blocks Polish characters"),
        ["HkDuplicate"] = ("Ten skrót jest już użyty wyżej lub niżej", "This shortcut is already used above or below"),
        ["HkTaken"] = ("Ten skrót zajmuje inny program", "Another program uses this shortcut"),
        ["MenuOutput"] = ("Urządzenie: ", "Device: "),
        ["MenuOutputDefault"] = ("Domyślne", "Default"),
        ["MenuOutputGone"] = ("odłączone", "disconnected"),
        ["MenuBackground"] = ("Wycisz, gdy okno jest w tle", "Mute while in the background"),
        ["MenuSkip"] = ("Pomijaj w limicie dla wszystkiego", "Leave out of “Limit everything”"),
        ["Quit"] = ("Zamknij VolumeControl", "Quit VolumeControl"),
        ["TypeTip"] = ("Kliknij, żeby wpisać wartość", "Click to type a value"),
        ["Version"] = ("Wersja ", "Version "),
        ["UpdateCheck"] = ("Sprawdź aktualizacje", "Check for updates"),
        ["UpdateBusy"] = ("Sprawdzam…", "Checking…"),
        ["UpdateFound"] = ("Dostępna aktualizacja do v", "Update available: v"),
        ["UpdateLatest"] = ("Używasz najnowszej wersji", "You are using the latest version"),
        ["UpdateFailed"] = ("Nie udało się sprawdzić. Spróbuj ponownie", "Could not check. Try again"),
        ["Creator"] = ("Twórca: ", "Created by: "),
        ["BuiltOn"] = ("Zbudowano w oparciu o .NET i WPF.", "Built with .NET and WPF."),
        ["SystemSounds"] = ("Dźwięki systemu", "System sounds"),
        ["TipNoDevice"] = ("brak urządzenia", "no device"),
        ["TipMuted"] = ("wyciszone", "muted"),
        ["TipLimit"] = ("limit", "limit"),
    };

    public static string Language { get; private set; } = "pl";
    public static event Action? Changed;

    /// <param name="language">"pl", "en", or null to follow Windows</param>
    public static void Use(string? language)
    {
        language ??= CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Language = language == "pl" ? "pl" : "en";
        foreach (var key in Texts.Keys) Application.Current.Resources["L." + key] = T(key);
        Changed?.Invoke();
    }

    public static string T(string key) => Language == "pl" ? Texts[key].Pl : Texts[key].En;
}
