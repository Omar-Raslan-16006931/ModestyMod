using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModestyLauncher;

/// Finds the GTA V folder (Steam, Epic, Rockstar). Prefers the Enhanced edition.
static class GameFinder
{
    static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ModestyLauncher", "gamepath.txt");

    public static bool IsGameFolder(string dir) =>
        !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) &&
        (File.Exists(Path.Combine(dir, "GTA5_Enhanced.exe")) || File.Exists(Path.Combine(dir, "GTA5.exe")));

    public static bool IsEnhanced(string dir) => File.Exists(Path.Combine(dir, "GTA5_Enhanced.exe"));

    public static void Save(string dir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, dir);
    }

    public static string Find()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var saved = File.ReadAllText(SettingsFile).Trim();
                if (IsGameFolder(saved)) return saved;
            }
        }
        catch { }

        var found = new List<string>();
        Safe(() => found.AddRange(FromSteam()));
        Safe(() => found.AddRange(FromEpic()));
        Safe(() => found.AddRange(FromRockstar()));

        var valid = found.Where(IsGameFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return valid.FirstOrDefault(IsEnhanced) ?? valid.FirstOrDefault();
    }

    static void Safe(Action a) { try { a(); } catch { } }

    static IEnumerable<string> FromSteam()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrEmpty(steam)) yield break;

        var libs = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));

        foreach (var lib in libs)
            foreach (var name in new[] { "Grand Theft Auto V Enhanced", "Grand Theft Auto V", "Grand Theft Auto V Legacy" })
                yield return Path.Combine(lib, "steamapps", "common", name);
    }

    static IEnumerable<string> FromEpic()
    {
        var dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.GetFiles(dir, "*.item"))
        {
            string loc = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var name = root.TryGetProperty("DisplayName", out var n) ? n.GetString() ?? "" : "";
                if (name.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase) &&
                    root.TryGetProperty("InstallLocation", out var l))
                    loc = l.GetString();
            }
            catch { }
            if (loc != null) yield return loc;
        }
    }

    static IEnumerable<string> FromRockstar()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Rockstar Games");
        if (key == null) yield break;
        foreach (var sub in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(sub);
            if (k?.GetValue("InstallFolder") is string p) yield return p;
            if (k?.GetValue("InstallFolderSteam") is string ps) yield return Path.GetDirectoryName(ps) ?? ps;
            if (k?.GetValue("InstallFolderEpic") is string pe) yield return pe;
        }
    }
}
