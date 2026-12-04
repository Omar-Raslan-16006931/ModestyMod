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

    // ---------------- BattlEye (args.txt) ----------------
    // GTA reads args.txt at launch: "-nobattleye -noBE" = BattlEye off (mods load, no Online).
    static readonly string[] NoBeFlags = { "-nobattleye", "-noBE" };
    static string ArgsFile(string g) => Path.Combine(g, "args.txt");

    public static bool BattlEyeOn(string g)
    {
        var f = ArgsFile(g);
        if (!File.Exists(f)) return true;
        var t = File.ReadAllText(f);
        return !NoBeFlags.Any(x => t.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    public static void SetBattlEye(string g, bool on)
    {
        if (GameRunning()) throw new InvalidOperationException("Close GTA V first. BattlEye is picked when the game starts.");
        var f = ArgsFile(g);
        var words = File.Exists(f)
            ? File.ReadAllText(f).Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList()
            : new List<string>();
        words.RemoveAll(w => NoBeFlags.Any(x => x.Equals(w, StringComparison.OrdinalIgnoreCase)));
        if (!on) words.AddRange(NoBeFlags);
        if (words.Count == 0) { if (File.Exists(f)) File.Delete(f); }
        else File.WriteAllText(f, string.Join(" ", words));
    }

    // ---------------- online mode: park every mod file outside the game folder ----------------
    // Moving (not copying) inside the same drive is instant, even for the 5 GB mods folder.
    const string ParkDir = "_modestymod_offline";
    static string ParkList(string g) => Path.Combine(g, ParkDir, "moved.txt");

    static readonly string[] ModFiles =
    {
        "xinput1_4.dll", "dinput8.dll", "ScriptHookV.dll",
        "ScriptHookVDotNet.asi", "ScriptHookVDotNet.ini", "ScriptHookVDotNet.pdb",
        "ScriptHookVDotNet2.dll", "ScriptHookVDotNet2.pdb", "ScriptHookVDotNet2.xml",
        "ScriptHookVDotNet3.dll", "ScriptHookVDotNet3.pdb", "ScriptHookVDotNet3.xml",
        "RageOpenV.asi", "RageOpenV.ini", "MinHook.x64.dll", "MinHookLicense.txt",
        "args.txt", // has -nobattleye; without it BattlEye runs again for Online
    };
    static readonly string[] ModDirs = { "scripts", "mods" };

    public static bool IsOnlineMode(string g) => File.Exists(ParkList(g));

    public static int EnterOnlineMode(string game)
    {
        if (GameRunning()) throw new InvalidOperationException("Close GTA V first.");
        if (IsOnlineMode(game)) return 0;
        string park = Path.Combine(game, ParkDir);
        Directory.CreateDirectory(park);

        var names = ModFiles.Concat(Directory.GetFiles(game, "*.asi").Select(Path.GetFileName))
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var moved = new List<string>();
        try
        {
            foreach (var n in names)
            {
                string src = Path.Combine(game, n);
                if (!File.Exists(src)) continue;
                File.Move(src, Path.Combine(park, n), true);
                moved.Add(n);
            }
            foreach (var d in ModDirs)
            {
                string src = Path.Combine(game, d), dst = Path.Combine(park, d);
                if (!Directory.Exists(src) || Directory.Exists(dst)) continue;
                Directory.Move(src, dst);
                moved.Add(d + "/");
            }
            File.WriteAllLines(ParkList(game), moved);
        }
        catch
        {
            // put back whatever already moved, so the game is never left half-modded
            foreach (var n in moved) TryMoveBack(game, park, n);
            throw;
        }
        return moved.Count;
    }

    public static void ExitOnlineMode(string game)
    {
        if (GameRunning()) throw new InvalidOperationException("Close GTA V first.");
        string park = Path.Combine(game, ParkDir);
        if (!File.Exists(ParkList(game))) return;
        foreach (var n in File.ReadAllLines(ParkList(game)))
            if (n.Trim().Length > 0) TryMoveBack(game, park, n.Trim());
        File.Delete(ParkList(game));
        if (Directory.Exists(park) && !Directory.EnumerateFileSystemEntries(park).Any()) Directory.Delete(park);
    }

    static void TryMoveBack(string game, string park, string name)
    {
        if (name.EndsWith("/"))
        {
            string d = name.TrimEnd('/');
            string src = Path.Combine(park, d), dst = Path.Combine(game, d);
            if (Directory.Exists(src) && !Directory.Exists(dst)) Directory.Move(src, dst);
        }
        else
        {
            string src = Path.Combine(park, name), dst = Path.Combine(game, name);
            if (File.Exists(src) && !File.Exists(dst)) File.Move(src, dst);
        }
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
