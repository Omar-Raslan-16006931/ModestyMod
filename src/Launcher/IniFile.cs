using System.IO;
namespace ModestyLauncher;

/// Reads/writes single keys in ModestyMod.ini while keeping comments and layout.
static class IniFile
{
    public static string Get(string path, string section, string key)
    {
        if (!File.Exists(path)) return null;
        string cur = "";
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("[") && line.EndsWith("]")) { cur = line[1..^1].Trim(); continue; }
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith(";")) continue;
            if (cur.Equals(section, StringComparison.OrdinalIgnoreCase) &&
                line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                return line[(eq + 1)..].Trim();
        }
        return null;
    }

    public static bool GetBool(string path, string section, string key, bool fallback)
    {
        var v = Get(path, section, key);
        return v == null ? fallback : v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";
    }

    public static void Set(string path, string section, string key, string value)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        string cur = "";
        int sectionEnd = -1;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                cur = line[1..^1].Trim();
                if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) sectionEnd = i + 1;
                continue;
            }
            if (!cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            sectionEnd = i + 1;
            int eq = line.IndexOf('=');
            if (eq > 0 && !line.StartsWith(";") && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key} = {value}";
                File.WriteAllLines(path, lines);
                return;
            }
        }

        if (sectionEnd < 0)
        {
            lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key} = {value}");
        }
        else lines.Insert(sectionEnd, $"{key} = {value}");

        File.WriteAllLines(path, lines);
    }
}
