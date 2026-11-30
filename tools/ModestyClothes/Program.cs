// ModestyClothes: gives "revealing" ped models the body + clothes of a modest donor ped,
// written into copies of the game archives inside the mods folder (originals untouched).
// The game still loads the same ped name, so AI, missions and animations stay the same.
//
//   ModestyClothes scan  --game <gta dir> --names a_f_y_beach_01,s_f_y_scrubs_01
//   ModestyClothes apply --game <gta dir> --mods <mods dir> --map a_f_y_beach_01=s_f_y_scrubs_01,... [--dry]

using CodeWalker.GameFiles;

static class Program
{
    static string Arg(string[] a, string name, string def = null)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : def;
    }

    static int Main(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine("usage: scan|apply ..."); return 1; }
        try
        {
            string game = Arg(args, "--game") ?? throw new ArgumentException("--game missing");
            InitKeys(game);

            if (args[0] == "scan")
            {
                var names = (Arg(args, "--names") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                                                        .Select(n => n.Trim().ToLowerInvariant()).ToHashSet();
                var index = Scan(game, names);
                foreach (var n in names.OrderBy(x => x))
                {
                    Console.WriteLine($"== {n}");
                    foreach (var hit in index.Where(h => h.Ped == n).OrderBy(h => h.EntryPath))
                        Console.WriteLine($"   [{Rank(hit.EntryPath)}] {hit.EntryPath}  ({hit.Kind})");
                }
                return 0;
            }

            if (args[0] == "apply")
            {
                string mods = Arg(args, "--mods") ?? Path.Combine(game, "mods");
                bool dry = args.Contains("--dry");
                var map = (Arg(args, "--map") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Split('='))
                    .Where(p => p.Length == 2)
                    .ToDictionary(p => p[0].Trim().ToLowerInvariant(), p => p[1].Trim().ToLowerInvariant());
                Apply(game, mods, map, dry);
                return 0;
            }

            Console.WriteLine("unknown command " + args[0]);
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("ERROR: " + ex);
            return 2;
        }
    }

    // ------------------------------------------------------------------ keys
    static void InitKeys(string game)
    {
        var exe = Directory.GetFiles(game, "*.exe")
            .FirstOrDefault(f => Path.GetFileName(f).Equals("GTA5_Enhanced.exe", StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("GTA5_Enhanced.exe not found in " + game);
        Console.WriteLine("Reading keys from " + Path.GetFileName(exe) + " ...");
        GTA5Keys.GenerateV2(File.ReadAllBytes(exe), null);
        var key = Convert.ToBase64String(GTA5Keys.PC_AES_KEY ?? throw new Exception("AES key not found in exe"));
        GTA5Keys.LoadFromPath(game, true, key);
        RpfManager.IsGen9 = true;
        Console.WriteLine("Keys OK");
    }

    // ------------------------------------------------------------------ scanning
    record Hit(string Ped, string Kind, string EntryPath, string TopRel, string TopFull);

    // kinds of files a ped model is made of
    static readonly string[] Kinds = { ".ydd", ".ytd", ".yft", ".ymt", "_p.ydd", "_p.ytd" };

    static string KindOf(string fileName, string ped)
    {
        foreach (var k in Kinds.OrderByDescending(k => k.Length))
            if (fileName == ped + k) return k;
        return null;
    }

    // higher = loaded later by the game = wins
    static int Rank(string path)
    {
        if (path.Contains("\\dlcpacks\\")) return path.Contains("patch") ? 3 : 2;
        if (path.StartsWith("update\\")) return 1;
        return 0;
    }

    static IEnumerable<RpfFile> Walk(RpfFile f)
    {
        yield return f;
        if (f.Children != null)
            foreach (var c in f.Children)
                foreach (var x in Walk(c)) yield return x;
    }

    static List<string> TopArchives(string game) =>
        Directory.GetFiles(game, "*.rpf", SearchOption.AllDirectories)
            .Where(p =>
            {
                var rel = Path.GetRelativePath(game, p).Replace('/', '\\').ToLowerInvariant();
                return !rel.StartsWith("mods\\") && !rel.StartsWith("_disabled");
            })
            .ToList();

    static string Rel(string game, string full) => Path.GetRelativePath(game, full).Replace('/', '\\');

    static List<Hit> Scan(string game, HashSet<string> peds)
    {
        var hits = new List<Hit>();
        foreach (var full in TopArchives(game))
        {
            string rel = Rel(game, full);
            RpfFile rpf;
            try
            {
                rpf = new RpfFile(full, rel);
                rpf.ScanStructure(null, e => { });
                if (rpf.LastException != null) continue;
            }
            catch { continue; }

            foreach (var f in Walk(rpf))
            {
                if (f.AllEntries == null) continue;
                foreach (var e in f.AllEntries)
                {
                    if (e is not RpfFileEntry) continue;
                    foreach (var ped in peds)
                    {
                        if (!e.NameLower.StartsWith(ped)) continue;
                        var kind = KindOf(e.NameLower, ped);
                        if (kind != null) hits.Add(new Hit(ped, kind, e.Path, rel, full));
                    }
                }
            }
        }
        return hits;
    }

    // ------------------------------------------------------------------ apply
    static void Apply(string game, string mods, Dictionary<string, string> map, bool dry)
    {
        var names = map.Keys.Concat(map.Values).ToHashSet();
        Console.WriteLine($"Scanning game archives for {names.Count} models ...");
        var hits = Scan(game, names);

        // 1. donor data, taken from the copy the game actually uses (highest rank)
        var donorData = new Dictionary<string, Dictionary<string, byte[]>>();
        foreach (var donor in map.Values.Distinct())
        {
            var dh = hits.Where(h => h.Ped == donor).ToList();
            if (!dh.Any(h => h.Kind == ".ydd")) throw new Exception("donor " + donor + " has no .ydd in the game files");
            var files = new Dictionary<string, byte[]>();
            foreach (var kind in Kinds)
            {
                var best = dh.Where(h => h.Kind == kind).OrderByDescending(h => Rank(h.EntryPath)).FirstOrDefault();
                if (best == null) continue;
                files[kind] = ReadEntry(best);
                Console.WriteLine($"   donor {donor}{kind} <- {best.EntryPath} ({files[kind]?.Length ?? 0} bytes)");
            }
            donorData[donor] = files;
        }

        // 2. every place a target file lives gets the donor's file of the same kind
        var targetHits = hits.Where(h => map.ContainsKey(h.Ped)).ToList();
        foreach (var t in map.Keys.Where(t => !targetHits.Any(h => h.Ped == t)))
            Console.WriteLine($"   WARNING: {t} not found in the game files, skipped");

        // archives we made last time (safe to overwrite); anything else in mods belongs to another mod
        string marker = Path.Combine(mods, "modestyclothes.txt");
        var ours = File.Exists(marker)
            ? File.ReadAllLines(marker).Where(l => !l.StartsWith("#") && l.Trim().Length > 0).Select(l => l.Trim().ToLowerInvariant()).ToHashSet()
            : new HashSet<string>();
        var created = new List<string>();
        var groups = targetHits.GroupBy(h => h.TopRel).ToList();
        int gi = 0;

        foreach (var group in groups)
        {
            gi++;
            Console.WriteLine($"PROGRESS {gi}/{groups.Count} {group.Key}");
            string rel = group.Key;
            string src = group.First().TopFull;
            string dst = Path.Combine(mods, rel.Replace('\\', Path.DirectorySeparatorChar));
            Console.WriteLine($"== {rel}  ({group.Count()} files) -> {dst}");
            foreach (var h in group) Console.WriteLine($"   {h.EntryPath}  <= {map[h.Ped]}{h.Kind}");
            if (dry) continue;

            if (File.Exists(dst) && !ours.Contains(rel.ToLowerInvariant()))
                throw new Exception($"{dst} already exists and belongs to another mod. Remove it first, then try again.");

            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            Console.WriteLine("   copying archive ...");
            File.Copy(src, dst, true);
            created.Add(rel);

            var copy = new RpfFile(dst, rel);
            copy.ScanStructure(null, e => Console.WriteLine("   scan: " + e));
            if (copy.LastException != null) throw new Exception("couldn't read copied archive " + dst, copy.LastException);

            // like CodeWalker's editor: switch the copy (and every nested archive) to the open mod format first,
            // since the original NG encryption can't be re-applied
            Console.WriteLine("   converting copy to mod format ...");
            RpfFile.EnsureValidEncryption(copy, null, true);

            var byPath = new Dictionary<string, RpfFileEntry>();
            foreach (var f in Walk(copy))
                if (f.AllEntries != null)
                    foreach (var e in f.AllEntries)
                        if (e is RpfFileEntry fe) byPath[fe.Path] = fe;

            var changed = new HashSet<RpfFile>();
            foreach (var h in group)
            {
                if (!byPath.TryGetValue(h.EntryPath, out var entry)) { Console.WriteLine("   missing in copy: " + h.EntryPath); continue; }
                var dir = entry.Parent;
                var owner = entry.File;
                var donorFiles = donorData[map[h.Ped]];
                if (donorFiles.TryGetValue(h.Kind, out var data) && data != null)
                {
                    RpfFile.CreateFile(dir, entry.Name, (byte[])data.Clone(), true);
                    Console.WriteLine($"   replaced {entry.Name}");
                }
                else
                {
                    RpfFile.DeleteEntry(entry); // donor has no such file (e.g. no props): drop the target's
                    Console.WriteLine($"   removed {entry.Name} (donor has none)");
                }
                changed.Add(owner);
            }

            // defragment children before parents, like CodeWalker's converter
            var order = Walk(copy).ToList();
            order.Reverse();
            foreach (var f in order)
            {
                if (!changed.Contains(f)) continue;
                RpfFile.Defragment(f, null, false);
                if (f.Parent != null) changed.Add(f.Parent);
            }
            Console.WriteLine("   done");
        }
        if (!dry)
        {
            Directory.CreateDirectory(mods);
            File.WriteAllLines(marker, new[] { "# ModestyMod forced clothes - archives created by ModestyClothes",
                                               "# map: " + string.Join(",", map.Select(kv => kv.Key + "=" + kv.Value)) }
                                       .Concat(created.Select(c => c.ToLowerInvariant())));
        }
        Console.WriteLine(dry ? "DRY RUN finished" : "ALL DONE");
    }

    static byte[] ReadEntry(Hit h)
    {
        var top = new RpfFile(h.TopFull, h.TopRel);
        top.ScanStructure(null, e => { });
        foreach (var f in Walk(top))
            if (f.AllEntries != null)
                foreach (var e in f.AllEntries)
                    if (e.Path == h.EntryPath && e is RpfFileEntry fe)
                    {
                        var data = f.ExtractFile(fe) ?? throw new Exception("couldn't extract " + h.EntryPath);
                        if (fe is RpfResourceFileEntry rfe)
                        {
                            data = ResourceBuilder.Compress(data);
                            data = ResourceBuilder.AddResourceHeader(rfe, data);
                        }
                        return data;
                    }
        throw new Exception("entry not found again: " + h.EntryPath);
    }
}
