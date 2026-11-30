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
    bool firstBuild = true;
    int toastId;
    TaskCompletionSource<bool> dialogTcs;
    readonly List<(CheckBox box, string section, string key, bool def)> toggles = new();

    static readonly (string label, string sub, string section, string key, bool def)[] SettingRows =
    {
        ("Looks-only mode", "Changes clothes only, never replaces an NPC", "Features", "LooksOnly", true),
        ("Dress NPCs", "Puts saved covered outfits on NPCs", "Features", "DressPeds", true),
        ("Swap if no outfit", "Replaces uncovered NPCs with clothed ones", "Features", "SwapNpcs", true),
        ("Shirtless men", "Covers shirtless beach guys and cult members", "Features", "IncludeMale", true),
        ("Strip club", "Dresses dancers and blocks private dances", "Features", "StripClub", true),
        ("Cutscene clothes", "Dresses characters live without skipping", "Features", "CutsceneClothes", true),
        ("Hide if no outfit", "Hides uncovered characters during cutscenes", "Features", "CutsceneHideFallback", true),
        ("Replace story NPCs", "Puts a clothed stand-in over story NPCs", "Features", "HideMissionPeds", true),
    };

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
        Anim(Root, OpacityProperty, 1, 320);
        Anim(RootY, TranslateTransform.YProperty, 0, 380);
    }

    static void Stagger(Panel panel, int startDelay)
    {
        int i = 0;
        foreach (UIElement child in panel.Children)
        {
            var t = new TranslateTransform(0, 8);
            child.RenderTransform = t;
            child.Opacity = 0;
            Anim(child, OpacityProperty, 1, 260, startDelay + i * 40);
            Anim(t, TranslateTransform.YProperty, 0, 300, startDelay + i * 40);
            i++;
        }
    }

    static void Pulse(UIElement e)
    {
        var a = new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        e.BeginAnimation(OpacityProperty, a);
    }

    async void Toast(string msg)
    {
        int id = ++toastId;
        ToastText.Text = msg;
        Anim(ToastBox, OpacityProperty, 1, 180);
        Anim(ToastY, TranslateTransform.YProperty, 0, 220);
        await Task.Delay(2200);
        if (id != toastId) return; // a newer toast took over
        Anim(ToastBox, OpacityProperty, 0, 220);
        Anim(ToastY, TranslateTransform.YProperty, 12, 220);
    }

    Task<bool> Ask(string title, string text, string yes = "OK", string no = null)
    {
        DialogTitle.Text = title;
        DialogText.Text = text;
        DialogYes.Content = yes;
        DialogNo.Content = no ?? "";
        DialogNo.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
        DialogLayer.Visibility = Visibility.Visible;
        Anim(DialogLayer, OpacityProperty, 1, 160);
        DialogScale.ScaleX = DialogScale.ScaleY = 0.96;
        Anim(DialogScale, ScaleTransform.ScaleXProperty, 1, 200);
        Anim(DialogScale, ScaleTransform.ScaleYProperty, 1, 200);
        dialogTcs = new TaskCompletionSource<bool>();
        return dialogTcs.Task;
    }

    async void CloseDialog(bool result)
    {
        Anim(DialogLayer, OpacityProperty, 0, 140);
        await Task.Delay(150);
        DialogLayer.Visibility = Visibility.Collapsed;
        dialogTcs?.TrySetResult(result);
    }

    void DialogYes_Click(object s, RoutedEventArgs e) => CloseDialog(true);
    void DialogNo_Click(object s, RoutedEventArgs e) => CloseDialog(false);

    Task Error(Exception ex) => Ask("Something went wrong", ex.Message);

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
        Anim(Root, OpacityProperty, 0, 160);
        Anim(RootY, TranslateTransform.YProperty, 10, 160);
        await Task.Delay(170);
        Close();
    }

    // =====================================================================
    // building rows
    // =====================================================================
    Button Btn(string text, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)FindResource(primary ? "Primary" : "Ghost"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    FrameworkElement Row(UIElement left, string title, string sub, UIElement right, bool last)
    {
        var g = new Grid { Margin = new Thickness(10, 9, 8, 9) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (left != null) { Grid.SetColumn(left, 0); g.Children.Add(left); }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Foreground = B("Text1"), FontSize = 13 });
        if (!string.IsNullOrEmpty(sub))
            text.Children.Add(new TextBlock
            {
                Text = sub, Foreground = B("Text2"), FontSize = 11, Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        if (right != null) { Grid.SetColumn(right, 2); g.Children.Add(right); }

        return new Border
        {
            Child = g,
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
        };
    }

    UIElement Dot(bool ok)
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8, Fill = B(ok ? "Good" : "Bad"),
            Margin = new Thickness(2, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        if (!ok) Pulse(dot);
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
            var (label, sub, section, key, def) = SettingRows[i];
            var cb = new CheckBox { Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Center };
            cb.Checked += (_, _) => SaveToggle(section, key, true);
            cb.Unchecked += (_, _) => SaveToggle(section, key, false);
            toggles.Add((cb, section, key, def));
            SettingsPanel.Children.Add(Row(null, label, sub, cb, i == SettingRows.Length - 1));
        }
    }

    // =====================================================================
    // state
    // =====================================================================
    async Task StartupAsync()
    {
        game = GameFinder.Find();
        Refresh();
        Stagger(SettingsPanel, 260);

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
        bool shv = hasGame && Installer.HasScriptHookV(game);
        bool shvdn = hasGame && Installer.HasShvdn(game);
        bool mod = hasGame && Installer.HasMod(game);
        bool fresh = mod && Installer.ModUpToDate(game);
        bool loader = hasGame && Installer.HasModsLoader(game);
        bool clothes = hasGame && Installer.HasForcedClothes(game);

        // the next missing step gets the one accent button
        string next = !hasGame ? "game" : !shv ? "shv" : !shvdn ? "shvdn" : !mod ? "mod" : "";

        SetupPanel.Children.Clear();

        SetupPanel.Children.Add(Row(Dot(hasGame),
            hasGame ? (GameFinder.IsEnhanced(game) ? "GTA V Enhanced" : "GTA V Legacy") : "GTA V folder",
            hasGame ? ShortPath(game) : "Not found",
            Buttons(Btn(hasGame ? "Change" : "Find", BrowseGame, next == "game")), false));

        SetupPanel.Children.Add(Row(Dot(shv), "Script Hook V",
            shv ? "Installed" : "Download it, then pick the zip",
            Buttons(shv
                ? new[] { Btn("Update", PickScriptHookVZip) }
                : new[] { Btn("Get", () => Open(Installer.ScriptHookVPage)), Btn("Pick zip", PickScriptHookVZip, next == "shv") }),
            false));

        SetupPanel.Children.Add(Row(Dot(shvdn), "Script Hook V .NET",
            shvdn ? "Installed" : "One click, downloads automatically",
            Buttons(Btn(shvdn ? "Update" : "Install", async () => await InstallShvdn(), next == "shvdn")), false));

        SetupPanel.Children.Add(Row(Dot(mod), "ModestyMod",
            !mod ? "Not installed" : fresh ? "Installed · latest" : "Update ready",
            Buttons(mod
                ? new[] { Btn("Folder", OpenScripts), Btn("Remove", RemoveMod) }
                : new[] { Btn("Install", InstallMod, next == "mod") }),
            false));

        SetupPanel.Children.Add(Row(Dot(loader), "Mods loader (RageOpenV)",
            loader ? "Installed" : "Needed for forced clothes: Get it, then Pick file",
            Buttons(loader
                ? new[] { Btn("Update", PickRageOpenV) }
                : new[] { Btn("Get", () => Open(Installer.RageOpenVPage)), Btn("Pick file", PickRageOpenV) }),
            false));

        SetupPanel.Children.Add(Row(Dot(clothes), "Forced clothes",
            clothes ? "On: beach, strippers and nude-only NPCs wear full clothes" : "Puts full clothes on NPCs that only have nude outfits",
            Buttons(clothes
                ? new[] { Btn("Redo", async () => await ApplyClothes()), Btn("Remove", RemoveClothes) }
                : new[] { Btn("Apply", async () => await ApplyClothes(), loader && mod && next == "") }),
            true));

        for (int i = 1; i < SetupPanel.Children.Count; i++) SetupPanel.Children[i].IsEnabled = hasGame;
        if (firstBuild) { Stagger(SetupPanel, 120); firstBuild = false; }

        // settings + master switch
        var ini = mod ? Installer.ModIni(game) : null;
        bool canEdit = ini != null && File.Exists(ini);
        loading = true;
        MasterToggle.IsEnabled = canEdit;
        MasterToggle.IsChecked = canEdit && IniFile.GetBool(ini, "General", "Enabled", true);
        foreach (var (box, section, key, def) in toggles)
        {
            box.IsEnabled = canEdit;
            box.IsChecked = canEdit ? IniFile.GetBool(ini, section, key, def) : def;
        }
        loading = false;
        UpdateHero(canEdit);
    }

    void UpdateHero(bool canEdit)
    {
        bool on = MasterToggle.IsChecked == true;
        string title = !canEdit ? "Almost ready" : on ? "Protection on" : "Protection off";
        string sub = !canEdit ? "Finish setup below to turn it on" : on ? "Applies live in-game  ·  F10 toggles" : "Pauses all changes until you turn it back on";
        if (HeroTitle.Text == title && HeroSub.Text == sub) return;
        HeroTitle.Text = title;
        HeroSub.Text = sub;
        HeroTitle.Opacity = 0;
        Anim(HeroTitle, OpacityProperty, 1, 220);
    }

    static string ShortPath(string p)
    {
        if (p.Length <= 42) return p;
        return p[..3] + "…" + p[^36..];
    }

    // =====================================================================
    // actions
    // =====================================================================
    void OnMaster(bool on)
    {
        if (loading) return;
        SaveToggle("General", "Enabled", on);
        UpdateHero(true);
    }

    void SaveToggle(string section, string key, bool value)
    {
        if (loading || game == null || !File.Exists(Installer.ModIni(game))) return;
        try
        {
            IniFile.Set(Installer.ModIni(game), section, key, value ? "true" : "false");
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
        catch (Exception ex) { _ = Error(ex); }
        Refresh();
    }

    async Task InstallShvdn()
    {
        try { await Installer.InstallShvdnAsync(game, new Progress<string>(Toast)); }
        catch (Exception ex) { await Error(ex); }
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
            await Ask("Mods loader needed", "Install RageOpenV first (the row above), otherwise GTA won't load the clothes.");
            return;
        }
        if (!await Ask("Apply forced clothes?",
                "Makes clothed copies of the beach, stripper and nude-only NPC models in your mods folder (about 5 GB). " +
                "Your original game files aren't touched. GTA must be closed.", "Apply", "Cancel")) return;
        try
        {
            await Installer.ApplyForcedClothesAsync(game, new Progress<string>(Toast));
            Toast("Forced clothes on. Start GTA to see it");
        }
        catch (Exception ex) { await Error(ex); }
        Refresh();
    }

    async void RemoveClothes()
    {
        if (!await Ask("Remove forced clothes?", "Deletes the clothed copies from your mods folder.", "Remove", "Cancel")) return;
        try { Installer.RemoveForcedClothes(game); Toast("Forced clothes removed"); }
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
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = RepeatBehavior.Forever };
        UpdateSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
        UpdateText.Text = "Checking…";
        try
        {
            var rel = await Updater.CheckAsync();
            if (rel == null) { UpdateText.Text = "Up to date"; if (manual) Toast("You're on the latest version"); return; }

            UpdateText.Text = $"{rel.Tag} available";
            if (!await Ask("Update available", $"{rel.Tag} is out (you have v{Updater.Current}).", "Update", "Later")) return;
            UpdateText.Text = "Downloading…";
            await Updater.ApplyAsync(rel); // restarts the launcher
        }
        catch (Exception ex)
        {
            UpdateText.Text = "Offline";
            if (manual) await Error(ex);
        }
        finally
        {
            UpdateSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            UpdateBtn.IsEnabled = true;
        }
    }

    static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}
