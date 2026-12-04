// ModestyMod in-game menu: arrows + Enter, no numpad needed.
//   F8 open/close   Up/Down move   Enter select   Left/Right change   Backspace back

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;

namespace ModestyMod
{
    class MenuItem
    {
        public string Text;
        public Func<string> Value;        // shown on the right (e.g. "ON")
        public Action Enter;              // Enter key
        public Action<int> Change;        // Left (-1) / Right (+1)
        public Menu Sub;                  // opens a submenu
    }

    class Menu
    {
        public string Title;
        public List<MenuItem> Items = new List<MenuItem>();
        public int Index;
        public Menu(string title) { Title = title; }

        public Menu Toggle(string text, Func<bool> get, Action<bool> set)
        {
            Items.Add(new MenuItem
            {
                Text = text,
                Value = () => get() ? "~g~ON" : "~r~OFF",
                Enter = () => set(!get()),
                Change = _ => set(!get()),
            });
            return this;
        }

        public Menu Do(string text, System.Action act)
        {
            Items.Add(new MenuItem { Text = text, Enter = act });
            return this;
        }

        public Menu Open(Menu sub)
        {
            Items.Add(new MenuItem { Text = sub.Title, Value = () => ">", Sub = sub });
            return this;
        }

        public Menu Picker(string text, string[] options, Func<int> get, Action<int> set)
        {
            Items.Add(new MenuItem
            {
                Text = text,
                Value = () => "< " + options[get()] + " >",
                Enter = () => set((get() + 1) % options.Length),
                Change = d => set((get() + d + options.Length) % options.Length),
            });
            return this;
        }
    }

    public partial class Main
    {
        bool menuOpen;
        readonly Stack<Menu> menuStack = new Stack<Menu>();
        Menu rootMenu;
        Action pendingAction; // things that need Script.Wait run on the next tick

        // cheats
        bool godMode, neverWanted, infiniteAmmo, superJump, fastRun;
        bool godWasOn, fastWasOn;
        bool autoTeleport;
        Vector3 lastWaypoint;
        int timeIndex = 1, weatherIndex;

        static readonly string[] TimeNames = { "Morning", "Noon", "Evening", "Night" };
        static readonly int[] TimeHours = { 8, 12, 18, 23 };
        static readonly string[] WeatherNames = { "Sunny", "Clear", "Cloudy", "Rain", "Thunder", "Foggy", "Snow" };
        static readonly string[] WeatherIds = { "EXTRASUNNY", "CLEAR", "CLOUDS", "RAIN", "THUNDER", "FOGGY", "XMAS" };

        static readonly (string name, Vector3 pos)[] Places =
        {
            ("Michael's house", new Vector3(-852.4f, 160.0f, 65.6f)),
            ("Franklin's house", new Vector3(7.1f, 536.6f, 176.0f)),
            ("Trevor's trailer", new Vector3(1982.1f, 3829.2f, 32.4f)),
            ("Airport (LSIA)", new Vector3(-1034.6f, -2733.6f, 13.8f)),
            ("Del Perro Pier", new Vector3(-1850.1f, -1231.7f, 13.0f)),
            ("Mount Chiliad top", new Vector3(501.8f, 5604.6f, 797.9f)),
            ("Sandy Shores airfield", new Vector3(1747.0f, 3273.7f, 41.1f)),
            ("Paleto Bay", new Vector3(-275.5f, 6635.8f, 7.4f)),
        };

        static readonly (string name, string model)[] Cars =
        {
            ("Adder (super car)", "adder"), ("Zentorno (super car)", "zentorno"), ("T20 (super car)", "t20"),
            ("Kuruma (armored)", "kuruma2"), ("Sanchez (dirt bike)", "sanchez"), ("Bati 801 (sport bike)", "bati"),
            ("Buzzard (helicopter)", "buzzard2"), ("Duster (plane)", "duster"), ("Insurgent (tank-like SUV)", "insurgent2"),
        };

        static readonly WeaponHash[] AllWeapons =
        {
            WeaponHash.Knife, WeaponHash.Bat, WeaponHash.Pistol, WeaponHash.CombatPistol, WeaponHash.SMG,
            WeaponHash.MicroSMG, WeaponHash.AssaultRifle, WeaponHash.CarbineRifle, WeaponHash.PumpShotgun,
            WeaponHash.SniperRifle, WeaponHash.HeavySniper, WeaponHash.RPG, WeaponHash.GrenadeLauncher,
            WeaponHash.Minigun, WeaponHash.Grenade, WeaponHash.StickyBomb, WeaponHash.PetrolCan,
        };

        // =====================================================================
        // building the menu
        // =====================================================================
        Menu BuildMenu()
        {
            var lineupMenu = new Menu("Outfit Lineup")
                .Picker("NPC type", new[] { "" }, () => 0, d => { }) // replaced below with a live picker
                .Do("Spawn lineup", () => pendingAction = SpawnLineup)
                .Do("Clear lineup", ClearLineup);
            lineupMenu.Items[0] = new MenuItem
            {
                Text = "NPC type",
                Value = () => "< " + LineupModelName() + " >",
                Change = d => { lineupModelIndex += d; LineupModelName(); },
                Enter = () => pendingAction = SpawnLineup,
            };
            lineupMenu.Items.Insert(2, new MenuItem
            {
                Text = "Pick number",
                Value = () => lineup.Count == 0 ? "-" : "< #" + (lineupPick + 1) + " >",
                Change = d => { if (lineup.Count > 0) lineupPick = (lineupPick + d + lineup.Count) % lineup.Count; },
                Enter = SaveLineupPick,
            });
            lineupMenu.Items.Insert(3, new MenuItem { Text = "Save picked outfit", Enter = SaveLineupPick });

            var modesty = new Menu("Modesty")
                .Toggle("Mod enabled", () => enabled, SetEnabled)
                .Toggle("Looks-only mode", () => cfg.LooksOnly, v => SetSetting("LooksOnly", v))
                .Toggle("Dress NPCs", () => cfg.DressPeds, v => SetSetting("DressPeds", v))
                .Toggle("Swap if no outfit", () => cfg.SwapNpcs, v => SetSetting("SwapNpcs", v))
                .Toggle("Shirtless men", () => cfg.IncludeMale, v => SetSetting("IncludeMale", v))
                .Toggle("Strip club", () => cfg.StripClub, v => SetSetting("StripClub", v))
                .Toggle("Cutscene clothes", () => cfg.CutsceneClothes, v => SetSetting("CutsceneClothes", v))
                .Toggle("Hide if no outfit", () => cfg.CutsceneHideFallback, v => SetSetting("CutsceneHideFallback", v))
                .Toggle("Replace story NPCs", () => cfg.HideMissionPeds, v => SetSetting("HideMissionPeds", v))
                .Toggle("Test overlay", () => overlay, v => overlay = v)
                .Do("Mark NPC I'm looking at as naked", MarkNearestRevealing)
                .Do("Undo last mark", UndoLastMark)
                .Open(lineupMenu)
                .Do("Open Outfit Studio", () => { CloseMenu(); OpenStudio(); });

            var player = new Menu("Player")
                .Toggle("God mode", () => godMode, v => godMode = v)
                .Toggle("Never wanted", () => neverWanted, v => { neverWanted = v; if (v) Game.Player.WantedLevel = 0; })
                .Toggle("Infinite ammo", () => infiniteAmmo, v => infiniteAmmo = v)
                .Toggle("Super jump", () => superJump, v => superJump = v)
                .Toggle("Fast run", () => fastRun, v => fastRun = v)
                .Do("Heal + full armor", () =>
                {
                    Ped p = Game.Player.Character;
                    p.Health = p.MaxHealth;
                    p.Armor = 100;
                    Notify("Healed");
                })
                .Do("Clear wanted level", () => { Game.Player.WantedLevel = 0; Notify("Wanted level cleared"); });

            var teleport = new Menu("Teleport")
                .Toggle("Auto-teleport to waypoint", () => autoTeleport, v => { autoTeleport = v; lastWaypoint = Vector3.Zero; })
                .Do("To map waypoint", () => pendingAction = TeleportToWaypoint);
            foreach (var (name, pos) in Places)
                teleport.Do(name, () => pendingAction = () => TeleportTo(pos, name));

            var cars = new Menu("Spawn vehicle");
            foreach (var (name, model) in Cars)
                cars.Do(name, () => pendingAction = () => SpawnVehicle(model, name));

            var spawn = new Menu("Spawn")
                .Open(cars)
                .Open(BuildFunCarMenu())
                .Do("Give all weapons", GiveWeapons)
                .Do("Fix my vehicle", () =>
                {
                    var v = Game.Player.Character.CurrentVehicle;
                    if (v == null || !v.Exists()) { Notify("You're not in a vehicle"); return; }
                    v.Repair();
                    Notify("Vehicle fixed");
                });

            var world = new Menu("World")
                .Picker("Time", TimeNames, () => timeIndex, i =>
                {
                    timeIndex = i;
                    Function.Call(Hash.SET_CLOCK_TIME, TimeHours[i], 0, 0);
                })
                .Picker("Weather", WeatherNames, () => weatherIndex, i =>
                {
                    weatherIndex = i;
                    Function.Call(Hash.SET_WEATHER_TYPE_NOW_PERSIST, WeatherIds[i]);
                })
                .Toggle("BattlEye next launch", BattlEyeNextLaunch, SetBattlEyeNextLaunch);

            return new Menu("ModestyMod")
                .Open(modesty).Open(player).Open(BuildPowersMenu()).Open(BuildChaosMenu()).Open(teleport).Open(spawn).Open(world);
        }

        // args.txt in the game folder decides BattlEye when GTA starts; it can't change mid-game
        static readonly string[] NoBeFlags = { "-nobattleye", "-noBE" };
        string ArgsFile => Path.Combine(Path.GetDirectoryName(BaseDirectory.TrimEnd('\\', '/')), "args.txt");

        bool BattlEyeNextLaunch()
        {
            try
            {
                if (!File.Exists(ArgsFile)) return true;
                string t = File.ReadAllText(ArgsFile).ToLowerInvariant();
                return !NoBeFlags.Any(x => t.Contains(x.ToLowerInvariant()));
            }
            catch { return false; }
        }

        void SetBattlEyeNextLaunch(bool on)
        {
            try
            {
                var words = File.Exists(ArgsFile)
                    ? File.ReadAllText(ArgsFile).Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList()
                    : new List<string>();
                words.RemoveAll(w => NoBeFlags.Any(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase)));
                if (!on) words.AddRange(NoBeFlags);
                if (words.Count == 0) { if (File.Exists(ArgsFile)) File.Delete(ArgsFile); }
                else File.WriteAllText(ArgsFile, string.Join(" ", words));
                Notify(on ? "BattlEye ~g~ON~w~ next launch. Mods won't load, use the launcher to turn it off again"
                          : "BattlEye ~r~OFF~w~ next launch. Mods keep working");
            }
            catch (Exception ex) { Notify("~r~Couldn't change BattlEye: " + ex.Message); }
        }

        void SetSetting(string key, bool value)
        {
            switch (key)
            {
                case "DressPeds": cfg.DressPeds = value; break;
                case "SwapNpcs": cfg.SwapNpcs = value; nextSuppress = 0; break;
                case "IncludeMale": cfg.IncludeMale = value; nextSuppress = 0; break;
                case "StripClub": cfg.StripClub = value; if (!value) CleanupDancers(); break;
                case "CutsceneClothes": cfg.CutsceneClothes = value; break;
                case "CutsceneHideFallback": cfg.CutsceneHideFallback = value; break;
                case "HideMissionPeds": cfg.HideMissionPeds = value; if (!value) RestoreProtected(); break;
                case "LooksOnly":
                    cfg.LooksOnly = value;
                    if (value) { RestoreProtected(); CleanupDancers(); UpdateSuppression(false); }
                    nextSuppress = 0; nextScan = 0; skipHandles.Clear();
                    break;
            }
            try
            {
                Ini.Set(iniPath, "Features", key, value ? "true" : "false");
                iniStamp = File.GetLastWriteTimeUtc(iniPath); // already applied, skip the reload
            }
            catch { /* still applied for this session */ }
        }

        // =====================================================================
        // open / close / keys
        // =====================================================================
        void OpenMenu()
        {
            if (studio) { studio = false; StudioRelease(); }
            if (rootMenu == null) rootMenu = BuildMenu();
            menuStack.Clear();
            menuStack.Push(rootMenu);
            menuOpen = true;
        }

        void CloseMenu()
        {
            menuOpen = false;
            menuStack.Clear();
        }

        void MenuKey(Keys key)
        {
            var menu = menuStack.Peek();
            int n = menu.Items.Count;
            switch (key)
            {
                case Keys.Up: menu.Index = (menu.Index + n - 1) % n; break;
                case Keys.Down: menu.Index = (menu.Index + 1) % n; break;
                case Keys.Left: menu.Items[menu.Index].Change?.Invoke(-1); break;
                case Keys.Right:
                    var right = menu.Items[menu.Index];
                    if (right.Sub != null) { right.Sub.Index = 0; menuStack.Push(right.Sub); }
                    else right.Change?.Invoke(1);
                    break;
                case Keys.Enter:
                    var item = menu.Items[menu.Index];
                    if (item.Sub != null) { item.Sub.Index = 0; menuStack.Push(item.Sub); }
                    else item.Enter?.Invoke();
                    break;
                case Keys.Back:
                case Keys.Escape:
                    if (menuStack.Count > 1) menuStack.Pop();
                    else CloseMenu();
                    break;
            }
        }

        // keys the game would otherwise grab (phone, frontend, character wheel)
        static readonly GTA.Control[] BlockedWhileMenu =
        {
            GTA.Control.Phone, GTA.Control.PhoneUp, GTA.Control.PhoneDown, GTA.Control.PhoneLeft,
            GTA.Control.PhoneRight, GTA.Control.PhoneSelect, GTA.Control.PhoneCancel,
            GTA.Control.FrontendAccept, GTA.Control.FrontendCancel, GTA.Control.FrontendUp,
            GTA.Control.FrontendDown, GTA.Control.FrontendLeft, GTA.Control.FrontendRight,
            GTA.Control.CharacterWheel, GTA.Control.VehicleRadioWheel, GTA.Control.FrontendPause,
            GTA.Control.FrontendPauseAlternate,
        };

        void BlockMenuControls()
        {
            foreach (var c in BlockedWhileMenu) Game.DisableControlThisFrame(c);
        }

        // =====================================================================
        // per-frame
        // =====================================================================
        void MenuFrame()
        {
            if (pendingAction != null)
            {
                var a = pendingAction;
                pendingAction = null;
                a();
            }
            if (!menuOpen) return;

            BlockMenuControls();
            var menu = menuStack.Peek();

            const float x = 40f, w = 320f, rowH = 30f;
            float y = 60f;

            // header
            Draw.Box(x, y, w, 44f, Color.FromArgb(235, 22, 22, 28));
            Draw.Box(x, y + 42f, w, 2f, Color.FromArgb(255, 139, 156, 255));
            Text(menu.Title, x + 14f, y + 8f, 0.55f, Color.White, GTA.UI.Font.ChaletComprimeCologne);
            y += 44f;

            for (int i = 0; i < menu.Items.Count; i++)
            {
                bool sel = i == menu.Index;
                var item = menu.Items[i];
                Draw.Box(x, y, w, rowH, sel ? Color.FromArgb(240, 139, 156, 255) : Color.FromArgb(215, 14, 14, 17));

                Color c = sel ? Color.FromArgb(255, 14, 14, 17) : Color.FromArgb(255, 237, 237, 242);
                Text(item.Text, x + 14f, y + 5f, 0.36f, c, GTA.UI.Font.ChaletLondon);
                if (item.Value != null)
                {
                    var v = item.Value();
                    if (sel) v = v.Replace("~g~", "").Replace("~r~", "");
                    Draw.Text(v, x + w - 14f, y + 5f, 0.36f, c, GTA.UI.Font.ChaletLondon, Align.Right);
                }
                y += rowH;
            }

            Draw.Box(x, y, w, 26f, Color.FromArgb(235, 22, 22, 28));
            Text("Arrows move   Enter select   Backspace back", x + 14f, y + 5f, 0.28f,
                Color.FromArgb(255, 139, 139, 150), GTA.UI.Font.ChaletLondon);
        }

        static void Text(string s, float x, float y, float scale, Color c, GTA.UI.Font font) =>
            Draw.Text(s, x, y, scale, c, font);

        void CheatsTick()
        {
            Player p = Game.Player;
            Ped ped = p.Character;

            if (godMode) { p.IsInvincible = true; godWasOn = true; }
            else if (godWasOn) { p.IsInvincible = false; godWasOn = false; }

            if (neverWanted && p.WantedLevel > 0) p.WantedLevel = 0;
            if (infiniteAmmo) Function.Call(Hash.SET_PED_INFINITE_AMMO_CLIP, ped.Handle, true);
            if (superJump) Function.Call(Hash.SET_SUPER_JUMP_THIS_FRAME, p.Handle);

            // auto-teleport: jump as soon as a new waypoint is placed
            if (autoTeleport)
            {
                if (Game.IsWaypointActive)
                {
                    Vector3 wp = World.WaypointPosition;
                    if (wp.DistanceTo2D(lastWaypoint) > 2f && pendingAction == null)
                    {
                        lastWaypoint = wp;
                        pendingAction = TeleportToWaypoint;
                    }
                }
                else lastWaypoint = Vector3.Zero;
            }

            if (fastRun != fastWasOn)
            {
                Function.Call(Hash.SET_RUN_SPRINT_MULTIPLIER_FOR_PLAYER, p.Handle, fastRun ? 1.49f : 1.0f);
                fastWasOn = fastRun;
            }

            FunTick();
        }

        // =====================================================================
        // actions
        // =====================================================================
        void TeleportTo(Vector3 pos, string name)
        {
            Ped ped = Game.Player.Character;
            Entity e = ped.IsInVehicle() ? (Entity)ped.CurrentVehicle : ped;
            Function.Call(Hash.SET_ENTITY_COORDS, e.Handle, pos.X, pos.Y, pos.Z, false, false, false, true);
            Notify("Teleported to " + name);
        }

        void TeleportToWaypoint()
        {
            if (!Game.IsWaypointActive) { Notify("Set a waypoint on the map first"); return; }
            Vector3 wp = World.WaypointPosition;
            Ped ped = Game.Player.Character;
            Entity e = ped.IsInVehicle() ? (Entity)ped.CurrentVehicle : ped;

            // the ground isn't loaded until we're there, so drop in from above and probe
            for (float z = 50f; z <= 900f; z += 50f)
            {
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, e.Handle, wp.X, wp.Y, z, false, false, true);
                Script.Wait(60);
                var outZ = new OutputArgument();
                bool hit = Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, wp.X, wp.Y, z, outZ, false, false);
                float ground = outZ.GetResult<float>();
                if (hit && ground > 0f)
                {
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, e.Handle, wp.X, wp.Y, ground + 1f, false, false, true);
                    Notify("Teleported to waypoint");
                    return;
                }
            }
            Notify("Couldn't find the ground there, try again");
        }

        void SpawnVehicle(string modelName, string label)
        {
            var model = new Model(modelName);
            if (!model.IsValid) { Notify(label + " isn't in this game version"); return; }
            if (!model.Request(3000)) { Notify("Couldn't load " + label); return; }

            Ped ped = Game.Player.Character;
            if (ped.IsInVehicle()) ped.CurrentVehicle.Delete(); // replace the car you're in
            Vector3 pos = ped.Position + ped.ForwardVector * 3f;
            Vehicle v = World.CreateVehicle(model, pos, ped.Heading);
            model.MarkAsNoLongerNeeded();
            if (v == null || !v.Exists()) { Notify("Spawn failed"); return; }

            v.PlaceOnGround();
            ped.SetIntoVehicle(v, VehicleSeat.Driver);
            v.MarkAsNoLongerNeeded();
            Notify("Spawned " + label);
        }

        int lastMarked;
        bool lastMarkedFemale;

        // the NPC closest to the middle of the screen (within ~25m)
        Ped LookedAtPed()
        {
            Ped me = Game.Player.Character;
            Vector3 camPos = GameplayCamera.Position;
            Vector3 camDir = GameplayCamera.Direction;
            Ped best = null;
            float bestAngle = 15f; // degrees
            foreach (Ped p in World.GetNearbyPeds(me, 25f))
            {
                if (p == null || !p.Exists() || p.IsPlayer) continue;
                Vector3 to = (p.Position + new Vector3(0f, 0f, 0.4f)) - camPos;
                float angle = Vector3.Angle(camDir, to);
                if (angle < bestAngle) { bestAngle = angle; best = p; }
            }
            return best;
        }

        // adds the looked-at NPC's model to the revealing list (saved), so the mod covers it from now on
        void MarkNearestRevealing()
        {
            Ped target = LookedAtPed();
            if (target == null) { Notify("Look straight at the NPC (middle of the screen), then try again"); return; }

            int h = target.Model.Hash;
            if (IsRevealing(h)) { Notify("Already on the list: " + HashKey(h)); return; }

            bool female = target.Gender == Gender.Female;
            var list = female ? cfg.RevealingFemale : cfg.RevealingMale;
            list.Add(HashKey(h));
            (female ? revealingFemale : revealingMale).Add(h);
            SaveRevealingList(female);
            lastMarked = h;
            lastMarkedFemale = female;
            skipHandles.Clear();
            nextScan = 0;
            Notify("~g~Added~w~ " + HashKey(h) + (female ? " (female)" : " (male)") + ". Wrong one? Use Undo last mark.");
        }

        void UndoLastMark()
        {
            if (lastMarked == 0) { Notify("Nothing to undo"); return; }
            var list = lastMarkedFemale ? cfg.RevealingFemale : cfg.RevealingMale;
            list.RemoveAll(n => Config.ParseModelKey(n) == lastMarked);
            (lastMarkedFemale ? revealingFemale : revealingMale).Remove(lastMarked);
            SaveRevealingList(lastMarkedFemale);
            Notify("Removed " + HashKey(lastMarked));
            lastMarked = 0;
            RestoreProtected();
        }

        void SaveRevealingList(bool female)
        {
            var list = female ? cfg.RevealingFemale : cfg.RevealingMale;
            try
            {
                Ini.Set(iniPath, "Models", female ? "RevealingFemale" : "RevealingMale", string.Join(", ", list));
                iniStamp = File.GetLastWriteTimeUtc(iniPath);
            }
            catch { }
        }

        void GiveWeapons()
        {
            Ped ped = Game.Player.Character;
            foreach (var w in AllWeapons) ped.Weapons.Give(w, 9999, false, true);
            Notify("All weapons given");
        }
    }
}
