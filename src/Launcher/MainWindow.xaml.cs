using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace ModestyLauncher;

public partial class MainWindow : Window
{
    string game;
    bool loading;
    bool? setupOpen;   // null = automatic (open while something required is missing)
    bool busy;
    int toastId;
    TaskCompletionSource<bool> dialogTcs;
    readonly List<(CheckBox box, string section, string key, bool def, FrameworkElement row)> toggles = new();

    static readonly (string label, string sub, string key, bool def)[] SettingRows =
    {
        ("Looks-only mode", "Changes clothes only, never replaces an NPC", "LooksOnly", true),
        ("Dress NPCs", "Puts saved covered outfits on NPCs", "DressPeds", true),
        ("Swap if no outfit", "Replaces uncovered NPCs with clothed ones", "SwapNpcs", true),
        ("Shirtless men", "Covers shirtless beach guys and cult members", "IncludeMale", true),
        ("Strip club", "Dresses dancers and blocks private dances", "StripClub", true),
        ("Cutscene clothes", "Dresses characters live without skipping", "CutsceneClothes", true),
        ("Hide if no outfit", "Hides uncovered characters during cutscenes", "CutsceneHideFallback", true),
        ("Replace story NPCs", "Puts a clothed stand-in over story NPCs", "HideMissionPeds", true),
    };
    // these only do something when Looks-only mode is off
    static readonly HashSet<string> NeedsSwapping = new() { "SwapNpcs", "HideMissionPeds" };

    Brush B(string key) => (Brush)FindResource(key);

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + Updater.Current;
        BuildSettings();
        MasterToggle.Checked += (_, _) => OnMaster(true);
        MasterToggle.Unchecked += (_, _) => OnMaster(false);
        Loaded += async (_, _) => { PlayEntrance(); await StartupAsync(); };
    }

    // =====================================================================
    // animation helpers
    // =====================================================================
    static void Anim(IAnimatable target, DependencyProperty prop, double to, int ms, int delay = 0)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        target.BeginAnimation(prop, a);
    }

    void PlayEntrance()
    {
        Anim(Root, OpacityProperty, 1, 300);
        Anim(RootY, TranslateTransform.YProperty, 0, 360);
    }

    async void Toast(string msg)
    {
        int id = ++toastId;
        ToastText.Text = msg;
        Anim(ToastBox, OpacityProperty, 1, 160);
        Anim(ToastY, TranslateTransform.YProperty, 0, 200);
        await Task.Delay(2200);
        if (id != toastId) return;
        Anim(ToastBox, OpacityProperty, 0, 200);
        Anim(ToastY, TranslateTransform.YProperty, 10, 200);
    }

    Task<bool> Ask(string title, string text, string yes = "OK", string no = null)
    {
        DialogTitle.Text = title;
        DialogText.Text = text;
        DialogYes.Content = yes;
        DialogNo.Content = no ?? "";
        DialogNo.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
        DialogLayer.Visibility = Visibility.Visible;
        Anim(DialogLayer, OpacityProperty, 1, 150);
        DialogScale.ScaleX = DialogScale.ScaleY = 0.97;
        Anim(DialogScale, ScaleTransform.ScaleXProperty, 1, 180);
        Anim(DialogScale, ScaleTransform.ScaleYProperty, 1, 180);
        dialogTcs = new TaskCompletionSource<bool>();
        return dialogTcs.Task;
    }

    async void CloseDialog(bool result)
    {
        Anim(DialogLayer, OpacityProperty, 0, 130);
        await Task.Delay(140);
        DialogLayer.Visibility = Visibility.Collapsed;
        dialogTcs?.TrySetResult(result);
    }

    void DialogYes_Click(object s, RoutedEventArgs e) => CloseDialog(true);
    void DialogNo_Click(object s, RoutedEventArgs e) => CloseDialog(false);

    Task Error(Exception ex) => Ask("Something went wrong", ex.Message);

    // =====================================================================
    // progress bar
    // =====================================================================
    void ShowProgress(string label)
    {
        busy = true;
        ProgressLabel.Text = label;
        ProgressPct.Text = "";
        ProgressFill.Width = 0;
        ProgressShimmer.Visibility = Visibility.Visible;  // indeterminate until a % arrives
        ShimmerX.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-70, Math.Max(200, ProgressTrack.ActualWidth), TimeSpan.FromMilliseconds(1100))
        { RepeatBehavior = RepeatBehavior.Forever });
        if (ProgressPanel.Visibility != Visibility.Visible)
        {
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressPanel.Opacity = 0;
            Anim(ProgressPanel, OpacityProperty, 1, 180);
        }
        SetupPanel.IsEnabled = false;
    }

    void SetProgress(double v)
    {
        v = Math.Clamp(v, 0, 1);
        if (ProgressShimmer.Visibility == Visibility.Visible)
        {
            ProgressShimmer.Visibility = Visibility.Collapsed;
            ShimmerX.BeginAnimation(TranslateTransform.XProperty, null);
        }
        ProgressPct.Text = $"{v * 100:0}%";
        Anim(ProgressFill, WidthProperty, ProgressTrack.ActualWidth * v, 200);
    }

    void SetProgressLabel(string text) => ProgressLabel.Text = text;

    async void HideProgress()
    {
        busy = false;
        SetupPanel.IsEnabled = true;
        Anim(ProgressPanel, OpacityProperty, 0, 220);
        await Task.Delay(230);
        if (!busy)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            ShimmerX.BeginAnimation(TranslateTransform.XProperty, null);
        }
    }

    Progress<double> Pct() => new(SetProgress);
    Progress<string> Label() => new(SetProgressLabel);

    // =====================================================================
    // window chrome
    // =====================================================================
    void TitleBar_Drag(object s, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    async void Close_Click(object s, RoutedEventArgs e)
    {
        if (busy && !await Ask("Still working", "A download or install is running. Close anyway?", "Close", "Wait")) return;
        Anim(Root, OpacityProperty, 0, 150);
        Anim(RootY, TranslateTransform.YProperty, 10, 150);
        await Task.Delay(160);
        Close();
    }

    // =====================================================================
    // rows
    // =====================================================================
    Button Btn(string text, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)FindResource(primary ? "Primary" : "Ghost"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    FrameworkElement Row(UIElement left, string title, string sub, UIElement right, bool last, bool subIsInstruction = false)
    {
        var g = new Grid { Margin = new Thickness(16, 12, 12, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (left != null) { Grid.SetColumn(left, 0); g.Children.Add(left); }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = title, Foreground = B("Text1"), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(sub))
            text.Children.Add(new TextBlock
            {
                Text = sub,
                Foreground = subIsInstruction ? B("Accent") : B("Text2"),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        if (right != null) { Grid.SetColumn(right, 2); g.Children.Add(right); }

        return new Border { Child = g, BorderBrush = B("Line"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
    }

    UIElement Dot(bool ok, bool optional = false)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8,
            Fill = B(ok ? "Good" : optional ? "Text3" : "Warn"),
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        return dot;
    }

    static StackPanel Buttons(params Button[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    void BuildSettings()
    {
        for (int i = 0; i < SettingRows.Length; i++)
        {
            var (label, sub, key, def) = SettingRows[i];
            var cb = new CheckBox { Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Center };
            cb.Checked += (_, _) => SaveToggle("Features", key, true);
            cb.Unchecked += (_, _) => SaveToggle("Features", key, false);
            var row = Row(null, label, sub, cb, i == SettingRows.Length - 1);
            toggles.Add((cb, "Features", key, def, row));
            SettingsPanel.Children.Add(row);
        }
    }

    // =====================================================================
    // state
    // =====================================================================
    async Task StartupAsync()
    {
        game = GameFinder.Find();
        Refresh();

        if (game != null && Installer.HasMod(game) && !Installer.ModUpToDate(game))
        {
            try { Installer.InstallMod(game); Toast("Mod updated to the latest version"); Refresh(); }
            catch { Toast("Close GTA to finish the mod update"); }
        }

        await CheckUpdates(manual: false);
    }

    void Refresh()
    {
        bool hasGame = game != null && GameFinder.IsGameFolder(game);
        bool online = hasGame && Installer.IsOnlineMode(game);

        OnlinePanel.Children.Clear();
        OnlinePanel.Children.Add(Row(null,
            online ? "Online mode is on" : "Play GTA Online",
            online
                ? "Every mod is parked outside the game folder and BattlEye is back on, so Online is safe. Click Back to story to get your mods back. Nothing was deleted"
                : "Turning this on removes Script Hook V, ModestyMod, the mods loader, your scripts and forced clothes from the game folder and turns BattlEye on, so you can play Online without risking a ban. Nothing gets deleted and one click brings it all back",
            Buttons(online
                ? Btn("Back to story", async () => await SetOnline(false), true)
                : Btn("Go online", async () => await SetOnline(true))),
            false));

        bool be = hasGame && Installer.BattlEyeOn(game);
        var beBox = new CheckBox { Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Center, IsChecked = be, IsEnabled = hasGame && !online };
        beBox.Checked += (_, _) => SetBattlEye(true, beBox);
        beBox.Unchecked += (_, _) => SetBattlEye(false, beBox);
        OnlinePanel.Children.Add(Row(null, "BattlEye",
            online ? "On while Online mode is on"
                   : be ? "On · mods won't load next launch. Turn off for story mode with mods"
                        : "Off · mods load, Online is blocked. Applies next time GTA starts",
            beBox, true));
        OnlinePanel.IsEnabled = hasGame;
        StoryPanel.Visibility = online ? Visibility.Collapsed : Visibility.Visible;
        if (online)
        {
            MasterToggle.IsEnabled = false;
            HeroTitle.Text = "Online mode";
            HeroSub.Text = "Mods are off. Switch back to story mode to use them";
            StatusDot.Fill = B("Accent");
            StatusText.Text = "Online";
            return;
        }

        bool shv = hasGame && Installer.HasScriptHookV(game);
        bool shvdn = hasGame && Installer.HasShvdn(game);
        bool mod = hasGame && Installer.HasMod(game);
        bool fresh = mod && Installer.ModUpToDate(game);
        bool loader = hasGame && Installer.HasModsLoader(game);
        bool clothes = hasGame && Installer.HasForcedClothes(game);
        bool clothesFresh = clothes && Installer.ForcedClothesUpToDate(game);

        int required = new[] { hasGame, shv, shvdn, mod }.Count(x => !x);
        string next = !hasGame ? "game" : !shv ? "shv" : !shvdn ? "shvdn" : !mod ? "mod" : !loader ? "loader" : !clothes ? "clothes" : "";
        int done = new[] { hasGame, shv, shvdn, mod, loader, clothes }.Count(x => x);

        SetupPanel.Children.Clear();
        int step = 1;

        SetupPanel.Children.Add(Row(Dot(hasGame),
            hasGame ? (GameFinder.IsEnhanced(game) ? "GTA V Enhanced" : "GTA V Legacy") : $"{step}. Find GTA V",
            hasGame ? ShortPath(game) : "Click Find and pick the folder with GTA5_Enhanced.exe",
            Buttons(Btn(hasGame ? "Change" : "Find", BrowseGame, next == "game")), false, !hasGame));
        step++;

        SetupPanel.Children.Add(Row(Dot(shv), shv ? "Script Hook V" : $"{step}. Script Hook V",
            shv ? "Installed" : "Click Get, download the zip, then click Pick zip",
            Buttons(shv
                ? new[] { Btn("Update", PickScriptHookVZip) }
                : new[] { Btn("Get", () => Open(Installer.ScriptHookVPage)), Btn("Pick zip", PickScriptHookVZip, next == "shv") }),
            false, !shv));
        step++;

        SetupPanel.Children.Add(Row(Dot(shvdn), shvdn ? "Script Hook V .NET" : $"{step}. Script Hook V .NET",
            shvdn ? "Installed" : "Click Install, it downloads by itself",
            Buttons(Btn(shvdn ? "Update" : "Install", async () => await InstallShvdn(), next == "shvdn")), false, !shvdn));
        step++;

        SetupPanel.Children.Add(Row(Dot(mod), mod ? "ModestyMod" : $"{step}. ModestyMod",
            !mod ? "Click Install" : fresh ? "Installed · latest" : "Update ready",
            Buttons(mod
                ? new[] { Btn("Folder", OpenScripts), Btn("Remove", RemoveMod) }
                : new[] { Btn("Install", InstallMod, next == "mod") }),
            false, !mod));
        step++;

        SetupPanel.Children.Add(Row(Dot(loader, optional: true), loader ? "Mods loader" : $"{step}. Mods loader (optional)",
            loader ? "RageOpenV installed" : "For forced clothes: click Get, download RageOpenV.zip, then Pick file",
            Buttons(loader
                ? new[] { Btn("Update", PickRageOpenV) }
                : new[] { Btn("Get", () => Open(Installer.RageOpenVPage)), Btn("Pick file", PickRageOpenV, next == "loader") }),
            false, !loader));
        step++;

        SetupPanel.Children.Add(Row(Dot(clothes, optional: true), clothes ? "Forced clothes" : $"{step}. Forced clothes (optional)",
            !clothes ? "Close GTA, then click Apply (about 5 GB, a few minutes)"
                : clothesFresh ? "On · nude-only NPCs wear full clothes" : "New NPCs added · close GTA, then click Redo",
            Buttons(clothes
                ? new[] { Btn("Redo", async () => await ApplyClothes(), !clothesFresh), Btn("Remove", RemoveClothes) }
                : new[] { Btn("Apply", async () => await ApplyClothes(), next == "clothes") }),
            true, !clothesFresh));

        for (int i = 1; i < SetupPanel.Children.Count; i++) SetupPanel.Children[i].IsEnabled = hasGame;

        // fold setup away once the required steps are done (unless the user opened it)
        bool open = setupOpen ?? required > 0;
        SetupPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SetupSummary.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        SetupSummaryText.Text = done == 6 ? "Everything is installed · tap to show" : $"Ready · {done}/6 installed · tap to show";
        SetupToggleText.Text = open ? "Hide" : "Show";
        SetupToggleText.Visibility = required > 0 ? Visibility.Collapsed : Visibility.Visible;

        // settings + master switch
        var ini = mod ? Installer.ModIni(game) : null;
        bool canEdit = ini != null && File.Exists(ini);
        loading = true;
        MasterToggle.IsEnabled = canEdit;
        MasterToggle.IsChecked = canEdit && IniFile.GetBool(ini, "General", "Enabled", true);
        foreach (var (box, section, key, def, _) in toggles)
        {
            box.IsEnabled = canEdit;
            box.IsChecked = canEdit ? IniFile.GetBool(ini, section, key, def) : def;
        }
        loading = false;
        UpdateSettingsVisibility();
        UpdateHero(canEdit, required);
    }

    void UpdateSettingsVisibility()
    {
        bool looksOnly = toggles.First(t => t.key == "LooksOnly").box.IsChecked == true;
        foreach (var t in toggles)
            if (NeedsSwapping.Contains(t.key))
                t.row.Visibility = looksOnly ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateHero(bool canEdit, int required)
    {
        bool on = MasterToggle.IsChecked == true;
        string title = !canEdit ? "Almost ready" : on ? "Protection on" : "Protection off";
        string sub = !canEdit ? "Finish the setup steps below" : on ? "Applies live in-game · F10 toggles" : "Paused until you turn it back on";
        HeroTitle.Text = title;
        HeroSub.Text = sub;

        // status indicator in the title bar
        if (required > 0) { StatusDot.Fill = B("Warn"); StatusText.Text = required == 1 ? "1 step left" : $"{required} steps left"; }
        else if (!on) { StatusDot.Fill = B("Text3"); StatusText.Text = "Paused"; }
        else { StatusDot.Fill = B("Good"); StatusText.Text = "Ready"; }
    }

    static string ShortPath(string p) => p.Length <= 40 ? p : p[..3] + "…" + p[^34..];

    void SetupToggle_Click(object s, MouseButtonEventArgs e)
    {
        bool open = SetupPanel.Visibility != Visibility.Visible;
        setupOpen = open;
        Refresh();
    }

    // =====================================================================
    // actions
    // =====================================================================
    void OnMaster(bool on)
    {
        if (loading) return;
        SaveToggle("General", "Enabled", on);
        Refresh();
    }

    void SaveToggle(string section, string key, bool value)
    {
        if (loading || game == null || !File.Exists(Installer.ModIni(game))) return;
        try
        {
            IniFile.Set(Installer.ModIni(game), section, key, value ? "true" : "false");
            if (key == "LooksOnly") UpdateSettingsVisibility();
            Toast("Saved · applies in-game in ~2s");
        }
        catch (Exception ex) { _ = Error(ex); }
    }

    void BrowseGame()
    {
        var dlg = new OpenFolderDialog { Title = "Pick the folder with GTA5_Enhanced.exe" };
        if (dlg.ShowDialog(this) != true) return;
        if (!GameFinder.IsGameFolder(dlg.FolderName))
        {
            _ = Ask("Wrong folder", "There's no GTA5_Enhanced.exe or GTA5.exe in that folder.");
            return;
        }
        game = dlg.FolderName;
        GameFinder.Save(game);
        Refresh();
        Toast("Game folder saved");
    }

    void PickScriptHookVZip()
    {
        var dlg = new OpenFileDialog { Filter = "Script Hook V zip|*.zip", Title = "Pick the Script Hook V zip" };
        if (dlg.ShowDialog(this) != true) return;
        try { Installer.InstallScriptHookVFromZip(game, dlg.FileName); Toast("Script Hook V installed"); }
        catch (IOException) { _ = Ask("File in use", "Close GTA V and try again."); }
        catch (Exception ex) { _ = Error(ex); }
        Refresh();
    }

    async Task InstallShvdn()
    {
        ShowProgress("Downloading Script Hook V .NET");
        try { await Installer.InstallShvdnAsync(game, Label(), Pct()); Toast("Script Hook V .NET installed"); }
        catch (Exception ex) { await Error(ex); }
        HideProgress();
        Refresh();
    }

    void InstallMod()
    {
        try { Installer.InstallMod(game); Toast("Installed · press F11 in-game to test"); }
        catch (IOException) { _ = Ask("File in use", "Close GTA V and try again."); }
        catch (Exception ex) { _ = Error(ex); }
        Refresh();
    }

    async void RemoveMod()
    {
        if (!await Ask("Remove ModestyMod?", "Your settings and saved outfits are kept.", "Remove", "Cancel")) return;
        try { Installer.UninstallMod(game); Toast("ModestyMod removed"); }
        catch (IOException) { await Ask("File in use", "Close GTA V and try again."); }
        catch (Exception ex) { await Error(ex); }
        Refresh();
    }

    void PickRageOpenV()
    {
        var dlg = new OpenFileDialog { Filter = "RageOpenV (zip or asi)|*.zip;*.asi", Title = "Pick the RageOpenV.zip you downloaded" };
        if (dlg.ShowDialog(this) != true) return;
        try { Installer.InstallRageOpenV(game, dlg.FileName); Toast("Mods loader installed"); }
        catch (IOException) { _ = Ask("File in use", "Close GTA V and try again."); }
        catch (Exception ex) { _ = Error(ex); }
        Refresh();
    }

    async Task ApplyClothes()
    {
        if (!Installer.HasModsLoader(game))
        {
            await Ask("Mods loader needed", "Install the mods loader first (the step above), otherwise GTA won't load the clothes.");
            return;
        }
        if (Installer.GameRunning())
        {
            await Ask("Close GTA first", "Forced clothes can only be applied while GTA V is closed.");
            return;
        }
        if (!await Ask("Apply forced clothes?",
                "Makes clothed copies of the beach, stripper and nude-only NPC models in your mods folder (about 5 GB, a few minutes). " +
                "Your original game files aren't touched.", "Apply", "Cancel")) return;

        ShowProgress("Downloading the clothing tool");
        try
        {
            await Installer.ApplyForcedClothesAsync(game, Label(), Pct());
            Toast("Forced clothes on · start GTA to see it");
        }
        catch (Exception ex) { await Error(ex); }
        HideProgress();
        Refresh();
    }

    async void RemoveClothes()
    {
        if (!await Ask("Remove forced clothes?", "Deletes the clothed copies from your mods folder.", "Remove", "Cancel")) return;
        try { Installer.RemoveForcedClothes(game); Toast("Forced clothes removed"); }
        catch (Exception ex) { await Error(ex); }
        Refresh();
    }

    async void SetBattlEye(bool on, CheckBox box)
    {
        try
        {
            Installer.SetBattlEye(game, on);
            Toast(on ? "BattlEye on next launch · mods off" : "BattlEye off next launch · mods on");
        }
        catch (Exception ex)
        {
            await Error(ex);
        }
        _ = Dispatcher.BeginInvoke(new Action(Refresh));
    }

    async Task SetOnline(bool on)
    {
        if (Installer.GameRunning())
        {
            await Ask("Close GTA first", "Mods can only be switched on or off while GTA V is closed.");
            return;
        }
        if (on && !await Ask("Switch to online?",
                "Moves Script Hook V, the mod, the mods loader, your scripts and the forced clothes out of the game folder, " +
                "and turns BattlEye back on. Your settings and outfits are kept. Switching back takes one click.",
                "Switch", "Cancel")) return;
        try
        {
            if (on) { Installer.EnterOnlineMode(game); Toast("Online mode on · mods parked"); }
            else { Installer.ExitOnlineMode(game); Toast("Story mode · mods are back"); }
        }
        catch (Exception ex) { await Error(ex); }
        Refresh();
    }

    void OpenScripts()
    {
        Directory.CreateDirectory(Installer.Scripts(game));
        Open(Installer.Scripts(game));
    }

    async void Update_Click(object s, RoutedEventArgs e) => await CheckUpdates(manual: true);

    async Task CheckUpdates(bool manual)
    {
        UpdateBtn.IsEnabled = false;
        UpdateSpin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = RepeatBehavior.Forever });
        UpdateText.Text = "Checking…";
        try
        {
            var rel = await Updater.CheckAsync();
            if (rel == null) { UpdateText.Text = "Up to date"; if (manual) Toast("You're on the latest version"); return; }

            UpdateText.Text = $"{rel.Tag} available";
            if (!await Ask("Update available", $"{rel.Tag} is out (you have v{Updater.Current}).", "Update", "Later")) return;
            ShowProgress($"Downloading {rel.Tag}");
            await Updater.ApplyAsync(rel, Pct()); // restarts the launcher
        }
        catch (Exception ex)
        {
            UpdateText.Text = "Offline";
            HideProgress();
            if (manual) await Error(ex);
        }
        finally
        {
            UpdateSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            UpdateBtn.IsEnabled = true;
        }
    }

    static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}
