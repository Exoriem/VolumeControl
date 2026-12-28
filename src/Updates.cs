using System.Net.Http;
using System.Text.Json;

namespace VolumeControl;

/// <summary>Asks GitHub for the latest release, only when the user clicks the link in the settings.</summary>
static class Updates
{
    public const string Repo = "https://github.com/Exoriem/VolumeControl";
    static string _api = "https://api.github.com/repos/Exoriem/VolumeControl/releases/latest";

    public static string Current => typeof(Updates).Assembly.GetName().Version!.ToString(3);

    /// <returns>The newer version, or null when this one is the latest</returns>
    public static async Task<string?> Check()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Add("User-Agent", "VolumeControl");
        using var json = JsonDocument.Parse(await http.GetStringAsync(_api));
        var latest = json.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v', 'V');
        return Version.Parse(latest) > Version.Parse(Current) ? latest : null;
    }
}
