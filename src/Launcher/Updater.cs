using System.IO;
using System.Diagnostics;
using System.Reflection;

namespace ModestyLauncher;

/// Self-update from this project's GitHub Releases.
/// Trick: Windows lets you rename a running .exe, so we rename it to .old,
/// drop the new exe in its place, restart, and delete .old on the next launch.
static class Updater
{
    public const string AssetName = "ModestyLauncher.exe";

    public static string Repo =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "OWNER/REPO";

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    static string ExePath => Environment.ProcessPath!;

    public static void CleanupOldExe()
    {
        try
        {
            var old = ExePath + ".old";
            if (File.Exists(old)) File.Delete(old);
        }
        catch { }
    }

    /// Returns the newer release, or null if up to date / offline / repo not set.
    public static async Task<Release> CheckAsync()
    {
        if (Repo.Contains("OWNER/REPO")) return null;
        var rel = await GitHub.LatestReleaseAsync(Repo);
        if (rel == null) return null;
        if (GitHub.ParseTag(rel.Tag) <= Current) return null;
        if (!rel.Assets.Any(a => a.Name.Equals(AssetName, StringComparison.OrdinalIgnoreCase))) return null;
        return rel;
    }

    public static async Task ApplyAsync(Release rel, IProgress<double> pct = null)
    {
        var asset = rel.Assets.First(a => a.Name.Equals(AssetName, StringComparison.OrdinalIgnoreCase));
        var exe = ExePath;
        var fresh = exe + ".new";
        var old = exe + ".old";

        await GitHub.DownloadAsync(asset.Url, fresh, pct);

        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);      // allowed while running
        File.Move(fresh, exe);

        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        System.Windows.Application.Current.Shutdown();
    }
}
