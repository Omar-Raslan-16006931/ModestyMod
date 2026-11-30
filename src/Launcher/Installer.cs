using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace ModestyLauncher;

/// Installs Script Hook V, Script Hook V .NET Enhanced and the mod into the game folder.
static class Installer
{
    public const string ScriptHookVPage = "http://www.dev-c.com/gtav/scripthookv/";
    const string ShvdnRepo = "Chiheb-Bacha/ScriptHookVDotNetEnhanced";

    public static string Scripts(string game) => Path.Combine(game, "scripts");
    public static string ModDll(string game) => Path.Combine(Scripts(game), "ModestyMod.dll");
    public static string ModIni(string game) => Path.Combine(Scripts(game), "ModestyMod.ini");

    // ---------------- status ----------------
    // Enhanced loads Script Hook through xinput1_4.dll, Legacy through dinput8.dll
    public static bool HasScriptHookV(string g) =>
        File.Exists(Path.Combine(g, "ScriptHookV.dll")) &&
        File.Exists(Path.Combine(g, GameFinder.IsEnhanced(g) ? "xinput1_4.dll" : "dinput8.dll"));

    public static bool HasShvdn(string g) =>
        File.Exists(Path.Combine(g, "ScriptHookVDotNet.asi")) && File.Exists(Path.Combine(g, "ScriptHookVDotNet3.dll"));

    public static bool HasMod(string g) => File.Exists(ModDll(g));

    public static bool ModUpToDate(string g)
    {
        if (!HasMod(g)) return false;
        using var a = Embedded("ModestyMod.dll");
        using var b = File.OpenRead(ModDll(g));
        return SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }

    // ---------------- Script Hook V (can't be redistributed -> user picks the zip) ----------------
    public static void InstallScriptHookVFromZip(string game, string zipPath)
    {
        // same as the official HOW_TO_INSTALL: copy everything from bin\ to the game folder
        var wanted = new[] { "ScriptHookV.dll", "dinput8.dll", "xinput1_4.dll", "args.txt" }; // NativeTrainer left out on purpose (F8 menu replaces it)
        using var zip = ZipFile.OpenRead(zipPath);
        bool gotHook = false;
        foreach (var e in zip.Entries)
        {
            if (!wanted.Contains(e.Name, StringComparer.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(game, e.Name);
            // keep the user's own launch args if they already have them
            if (e.Name.Equals("args.txt", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
            e.ExtractToFile(dest, overwrite: true);
            if (e.Name.Equals("ScriptHookV.dll", StringComparison.OrdinalIgnoreCase)) gotHook = true;
        }
        if (!gotHook)
            throw new InvalidOperationException("That zip doesn't look like Script Hook V (ScriptHookV.dll not found).");
    }

    // ---------------- Script Hook V .NET Enhanced (open source, auto-download) ----------------
    public static async Task InstallShvdnAsync(string game, IProgress<string> log)
    {
        log.Report("Looking up latest Script Hook V .NET Enhanced...");
        var rel = await GitHub.LatestReleaseAsync(ShvdnRepo)
                  ?? throw new InvalidOperationException("Couldn't reach GitHub.");
        var asset = rel.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("No zip in the latest SHVDN Enhanced release.");

        log.Report($"Downloading {asset.Name} ({rel.Tag})...");
        var tmp = Path.Combine(Path.GetTempPath(), "shvdne_" + Guid.NewGuid().ToString("N") + ".zip");
        await GitHub.DownloadAsync(asset.Url, tmp);

        try
        {
            using var zip = ZipFile.OpenRead(tmp);
            foreach (var e in zip.Entries)
            {
                if (string.IsNullOrEmpty(e.Name)) continue; // folder
                bool wanted = e.Name.StartsWith("ScriptHookVDotNet", StringComparison.OrdinalIgnoreCase) ||
                              e.Name.StartsWith("MinHook", StringComparison.OrdinalIgnoreCase);
                if (!wanted) continue;
                var dest = Path.Combine(game, e.Name);
                // keep the user's own SHVDN config if they already have one
                if (e.Name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                e.ExtractToFile(dest, overwrite: true);
            }
        }
        finally { try { File.Delete(tmp); } catch { } }

        Directory.CreateDirectory(Scripts(game));
        log.Report("Script Hook V .NET Enhanced installed.");
    }

    // ---------------- the mod ----------------
    public static void InstallMod(string game)
    {
        Directory.CreateDirectory(Scripts(game));
        using (var src = Embedded("ModestyMod.dll"))
        using (var dst = File.Create(ModDll(game)))
            src.CopyTo(dst);

        if (!File.Exists(ModIni(game)))
        {
            using var src = Embedded("ModestyMod.ini");
            using var dst = File.Create(ModIni(game));
            src.CopyTo(dst);
        }
    }

    public static void UninstallMod(string game)
    {
        // keep ModestyMod.ini so saved outfits survive a reinstall
        if (File.Exists(ModDll(game))) File.Delete(ModDll(game));
    }

    static Stream Embedded(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidOperationException("Missing embedded file: " + name);
}
