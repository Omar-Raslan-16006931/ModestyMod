using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Diagnostics;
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
    public static async Task InstallShvdnAsync(string game, IProgress<string> log, IProgress<double> pct = null)
    {
        log.Report("Looking up latest Script Hook V .NET Enhanced...");
        var rel = await GitHub.LatestReleaseAsync(ShvdnRepo)
                  ?? throw new InvalidOperationException("Couldn't reach GitHub.");
        var asset = rel.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("No zip in the latest SHVDN Enhanced release.");

        log.Report($"Downloading {asset.Name} ({rel.Tag})...");
        var tmp = Path.Combine(Path.GetTempPath(), "shvdne_" + Guid.NewGuid().ToString("N") + ".zip");
        await GitHub.DownloadAsync(asset.Url, tmp, pct);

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

    // ---------------- mods loader (RageOpenV, user downloads it: its author asks not to redistribute) ----------------
    public const string RageOpenVPage = "https://github.com/Chiheb-Bacha/RageOpenV/releases/latest";

    public static bool HasModsLoader(string g) =>
        File.Exists(Path.Combine(g, "RageOpenV.asi")) || File.Exists(Path.Combine(g, "OpenRPF.asi"));

    public static void InstallRageOpenV(string game, string pickedFile)
    {
        var dest = Path.Combine(game, "RageOpenV.asi");
        if (pickedFile.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(pickedFile, dest, true);
            return;
        }
        using var zip = ZipFile.OpenRead(pickedFile);
        // the plain one at the top of the zip, not the RageOpenV_MoreLogs one
        var e = zip.Entries.FirstOrDefault(x => x.FullName.Equals("RageOpenV.asi", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(x => x.Name.Equals("RageOpenV.asi", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("That zip doesn't contain RageOpenV.asi.");
        e.ExtractToFile(dest, overwrite: true);
    }

    // ---------------- forced clothes (ped model replacement into the mods folder) ----------------
    const string F = "s_f_y_scrubs_01", M = "a_m_y_business_01";
    public static readonly string ClothesMap = string.Join(",", new[]
    {
        "a_f_y_beach_01", "a_f_y_beach_02", "a_f_m_beach_01", "a_f_y_topless_01", "s_f_y_stripper_01", "s_f_y_stripper_02",
        "s_f_y_stripperlite", "csb_stripper_01", "csb_stripper_02", "u_f_y_poppymich", "a_f_m_fatcult_01",
    }.Select(t => t + "=" + F).Concat(new[]
    {
        "a_m_y_beach_01", "a_m_y_beach_02", "a_m_y_beach_03", "a_m_m_beach_01", "a_m_m_beach_02", "a_m_y_musclbeac_01",
        "a_m_y_musclbeac_02", "a_m_m_acult_01", "a_m_o_acult_01", "a_m_o_acult_02", "a_m_y_acult_01", "a_m_y_acult_02",
        "u_m_y_justin",
    }.Select(t => t + "=" + M)));

    static string ClothesMarker(string g) => Path.Combine(g, "mods", "modestyclothes.txt");
    public static bool HasForcedClothes(string g) => File.Exists(ClothesMarker(g));
    static string ClothesMapFile(string g) => Path.Combine(g, "mods", "modestyclothes.map");
    // false when the NPC list grew since the last Apply (needs a Redo)
    public static bool ForcedClothesUpToDate(string g)
    {
        try { return File.Exists(ClothesMapFile(g)) && File.ReadAllText(ClothesMapFile(g)) == ClothesMap; }
        catch { return true; }
    }

    public static bool GameRunning() =>
        Process.GetProcessesByName("GTA5_Enhanced").Length > 0 || Process.GetProcessesByName("GTA5").Length > 0;

    public static async Task ApplyForcedClothesAsync(string game, IProgress<string> log, IProgress<double> pct = null)
    {
        if (GameRunning()) throw new InvalidOperationException("Close GTA V first.");

        var toolDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModestyLauncher", "tools");
        Directory.CreateDirectory(toolDir);
        var zipPath = Path.Combine(toolDir, "ModestyClothes-win-x64.zip");
        log.Report("Downloading the clothing tool...");
        await GitHub.DownloadAsync($"https://github.com/{Updater.Repo}/releases/download/tools/ModestyClothes-win-x64.zip", zipPath,
            pct == null ? null : new Progress<double>(v => pct.Report(v * 0.15))); // download = first 15%
        var exeDir = Path.Combine(toolDir, "ModestyClothes");
        if (Directory.Exists(exeDir)) Directory.Delete(exeDir, true);
        ZipFile.ExtractToDirectory(zipPath, exeDir);
        var exe = Path.Combine(exeDir, "ModestyClothes.exe");

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            WorkingDirectory = exeDir,
        };
        foreach (var a in new[] { "apply", "--game", game, "--mods", Path.Combine(game, "mods"), "--map", ClothesMap })
            psi.ArgumentList.Add(a);

        log.Report("Making clothed copies (a few minutes)...");
        using var p = Process.Start(psi)!;
        var all = new System.Text.StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) all.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        string line;
        while ((line = await p.StandardOutput.ReadLineAsync()) != null)
        {
            all.AppendLine(line);
            if (line.StartsWith("PROGRESS "))
            {
                var nm = line.Substring(9).Split(' ')[0].Split('/');
                if (nm.Length == 2 && double.TryParse(nm[0], out var a) && double.TryParse(nm[1], out var b) && b > 0)
                    pct?.Report(0.15 + 0.85 * (a - 1) / b);
                log.Report("Clothing models " + line.Substring(9).Split(' ')[0]);
            }
        }
        await p.WaitForExitAsync();
        File.WriteAllText(Path.Combine(toolDir, "last-run.log"), all.ToString());
        if (p.ExitCode != 0)
        {
            var err = all.ToString().Split('\n').LastOrDefault(l => l.StartsWith("ERROR")) ?? "see last-run.log";
            throw new InvalidOperationException("The clothing tool failed: " + err.Trim());
        }
        File.WriteAllText(ClothesMapFile(game), ClothesMap);
    }

    public static void RemoveForcedClothes(string game)
    {
        if (GameRunning()) throw new InvalidOperationException("Close GTA V first.");
        var marker = ClothesMarker(game);
        if (!File.Exists(marker)) return;
        foreach (var l in File.ReadAllLines(marker))
        {
            if (l.StartsWith("#") || l.Trim().Length == 0) continue;
            var f = Path.Combine(game, "mods", l.Trim());
            if (File.Exists(f)) File.Delete(f);
        }
        File.Delete(marker);
        if (File.Exists(ClothesMapFile(game))) File.Delete(ClothesMapFile(game));
        // tidy up folders we created if they're empty now
        foreach (var d in Directory.GetDirectories(Path.Combine(game, "mods"), "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
            if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
    }

    static Stream Embedded(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidOperationException("Missing embedded file: " + name);
}
