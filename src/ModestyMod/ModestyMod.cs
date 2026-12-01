// ModestyMod - single-player GTA V (Legacy + Enhanced) script for Script Hook V .NET (v3 API)
//
// What it does:
//   1. DRESS: NPCs whose model has a saved covered outfit get those clothes put on
//      (same person, works on story-mission NPCs and inside cutscenes too).
//   2. SWAP (fallback): revealing NPCs with no saved outfit are replaced by a clothed NPC.
//   3. Strip club: dancers get dressed (or swapped), private dances are blocked.
//   4. Cutscenes are NOT skipped: characters are dressed live. If a revealing character
//      has no saved outfit, it is hidden for that cutscene (configurable).
//   5. Outfit Studio (F9): flip through the nearest NPC's clothes in-game and save a
//      covered combo for that model. Saved to ModestyMod.ini, applied everywhere instantly.
//   6. F10 = mod on/off live, F11 = test overlay. The ini is re-read when it changes,
//      so launcher toggles apply while the game is running.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;

namespace ModestyMod
{
    public struct Piece
    {
        public int Comp, Drawable, Texture;
        public Piece(int c, int d, int t) { Comp = c; Drawable = d; Texture = t; }
        public override string ToString() => $"{Comp}:{Drawable}:{Texture}";
    }

    public partial class Main : Script
    {
        // ---------- settings ----------
        Config cfg;
        string iniPath;
        DateTime iniStamp;
        int nextIniCheck;

        // ---------- runtime ----------
        bool enabled = true;
        bool overlay;
        int nextScan;
        int nextCutsceneRescan;
        int dressedCount, swappedCount, hiddenCount;
        readonly Random rng = new Random();

        readonly HashSet<int> revealingFemale = new HashSet<int>();
        readonly HashSet<int> revealingMale = new HashSet<int>();
        readonly HashSet<int> strippers = new HashSet<int>();
        readonly HashSet<int> cutsceneModels = new HashSet<int>();
        readonly List<Model> clothedFemale = new List<Model>();
        readonly List<Model> clothedMale = new List<Model>();

        // real stripper (hidden) -> clothed dancer standing in her spot
        readonly Dictionary<int, (Ped original, Ped dancer)> clubDancers = new Dictionary<int, (Ped, Ped)>();
        readonly HashSet<int> dressedHandles = new HashSet<int>(); // already wearing their outfit
        int nextDressedReset;
        int nextSuppress;
        // story NPC (invisible, still runs its mission logic) -> clothed stand-in that follows it
        readonly Dictionary<int, (Ped orig, Ped standIn, bool moving)> standIns = new Dictionary<int, (Ped, Ped, bool)>();
        int nextStandInSync;
        bool suppressing;
        static readonly (string dict, string clip)[] DanceAnims =
        {
            ("anim@amb@nightclub@mini@dance@dance_solo@female@var_a@", "high_center"),
            ("anim@amb@nightclub@mini@dance@dance_solo@female@var_b@", "high_center"),
            ("anim@amb@nightclub@dancers@crowddance_facedj@", "hi_dance_facedj_09_v2_female^1"),
            ("special_ped@mountain_dancer@monologue_3@monologue_3a", "mnt_dnc_buttwag"),
        };
        readonly HashSet<int> skipHandles = new HashSet<int>(); // peds we decided not to touch
        readonly List<Ped> cutsceneTargets = new List<Ped>();
        readonly List<Ped> hiddenPeds = new List<Ped>();

        // ---------- Outfit Studio ----------
        bool studio;
        Ped studioPed;
        int studioComp = 3;
        readonly HashSet<int> studioChanged = new HashSet<int>();
        static readonly string[] CompNames =
        {
            "Face", "Mask/Beard", "Hair", "Torso/Upper body", "Legs", "Bag/Hands",
            "Shoes", "Accessories", "Undershirt", "Armor", "Decals", "Tops",
        };

        public Main()
        {
            iniPath = Path.Combine(BaseDirectory, "ModestyMod.ini");
            LoadConfig(announce: false);
            enabled = cfg.Enabled;

            Tick += OnTick;
            KeyDown += (s, e) => { try { OnKeyDown(s, e); } catch (Exception ex) { try { File.AppendAllText(Path.Combine(BaseDirectory, "ModestyMod.log"), $"[{DateTime.Now:HH:mm:ss}] key: {ex}\r\n"); } catch { } } };
            Aborted += (s, e) => { FunCleanup(); CleanupDancers(); RestoreHidden(); RestoreProtected(); UpdateSuppression(false); ClearLineup(); };
            Interval = 0; // every frame (needed for controls + cutscene dressing)
        }

        // =====================================================================
        // config
        // =====================================================================
        void LoadConfig(bool announce)
        {
            cfg = Config.Load(iniPath);
            try { iniStamp = File.Exists(iniPath) ? File.GetLastWriteTimeUtc(iniPath) : DateTime.MinValue; }
            catch { iniStamp = DateTime.MinValue; }

            ReleaseModels(); // let go of the previous config's models first
            Fill(revealingFemale, cfg.RevealingFemale);
            Fill(revealingMale, cfg.RevealingMale);
            Fill(strippers, cfg.Strippers);
            Fill(cutsceneModels, cfg.CutsceneModels);
            FillModels(clothedFemale, cfg.ClothedFemale);
            FillModels(clothedMale, cfg.ClothedMale);
            skipHandles.Clear();
            dressedHandles.Clear();

            // Keep only a couple of replacement models loaded. Every loaded model eats
            // streaming memory, and on 4 GB GPUs that costs more FPS than it saves.
            clothedFemale.RemoveRange(Math.Min(2, clothedFemale.Count), Math.Max(0, clothedFemale.Count - 2));
            clothedMale.RemoveRange(Math.Min(2, clothedMale.Count), Math.Max(0, clothedMale.Count - 2));
            if (cfg.Enabled) RequestModels();

            if (announce) Notify("Settings reloaded");
        }

        void RequestModels()
        {
            foreach (var m in clothedFemale) m.Request();
            foreach (var m in clothedMale) m.Request();
        }

        void ReleaseModels()
        {
            foreach (var m in clothedFemale) m.MarkAsNoLongerNeeded();
            foreach (var m in clothedMale) m.MarkAsNoLongerNeeded();
            foreach (var a in DanceAnims) Function.Call(Hash.REMOVE_ANIM_DICT, a.dict);
            danceLoaded = false;
        }

        // dance anims only get loaded once you're actually in the club
        bool danceLoaded;
        void LoadDanceAnims()
        {
            if (danceLoaded) return;
            foreach (var a in DanceAnims)
                if (Function.Call<bool>(Hash.DOES_ANIM_DICT_EXIST, a.dict))
                    Function.Call(Hash.REQUEST_ANIM_DICT, a.dict);
            danceLoaded = true;
        }

        static void Fill(HashSet<int> set, IEnumerable<string> names)
        {
            set.Clear();
            foreach (var n in names) set.Add(Config.ParseModelKey(n));
        }

        static void FillModels(List<Model> list, IEnumerable<string> names)
        {
            list.Clear();
            foreach (var n in names)
            {
                var m = new Model(n);
                if (m.IsValid) list.Add(m);
            }
        }

        void CheckIniChanged()
        {
            if (Game.GameTime < nextIniCheck) return;
            nextIniCheck = Game.GameTime + 2000;
            try
            {
                if (!File.Exists(iniPath)) return;
                if (File.GetLastWriteTimeUtc(iniPath) == iniStamp) return;
                bool wasEnabled = cfg.Enabled;
                LoadConfig(announce: true);
                if (cfg.Enabled != wasEnabled) SetEnabled(cfg.Enabled); // launcher master switch
            }
            catch { /* file busy, retry later */ }
        }

        // =====================================================================
        // main loop
        // =====================================================================
        int tickErrors;

        // never let one bad frame abort the whole script (that kills F8/F11 until a reload)
        void OnTick(object sender, EventArgs e)
        {
            try { Tick1(); tickErrors = 0; }
            catch (Exception ex)
            {
                if (++tickErrors == 1 || tickErrors % 300 == 0)
                {
                    try { File.AppendAllText(Path.Combine(BaseDirectory, "ModestyMod.log"), $"[{DateTime.Now:HH:mm:ss}] {ex}\r\n"); } catch { }
                }
            }
        }

        void Tick1()
        {
            CheckIniChanged();

            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;

            MenuFrame();
            CheatsTick();
            LineupFrame();
            if (studio) StudioFrame(player);
            else if (overlay && !menuOpen) DrawOverlay(player);

            if (!enabled) return;

            bool cutscene = Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
            bool inClub = player.Position.DistanceTo(cfg.ClubCenter) < cfg.ClubRadius;

            // block the "private dance" prompt every frame while inside the club
            if (cfg.StripClub && inClub && !cutscene)
            {
                Game.DisableControlThisFrame(GTA.Control.Context);
                Game.DisableControlThisFrame(GTA.Control.ContextSecondary);
            }

            if (cutscene)
            {
                if (cfg.CutsceneClothes) CutsceneFrame();
                return; // no swapping during cutscenes, only dressing
            }
            if (hiddenPeds.Count > 0) RestoreHidden();

            SyncStandIns();

            if (Game.GameTime < nextScan) return;
            nextScan = Game.GameTime + cfg.ScanIntervalMs;
            if (Game.GameTime >= nextDressedReset) { dressedHandles.Clear(); nextDressedReset = Game.GameTime + 5000; }
            if (Game.GameTime >= nextSuppress) { UpdateSuppression(cfg.SwapNpcs && !cfg.LooksOnly); nextSuppress = Game.GameTime + 5000; }

            if (cfg.StripClub) HandleClub(player, inClub);
            if (cfg.DressPeds || cfg.SwapNpcs) HandleNearbyPeds(player);
        }

        bool IsRevealing(int hash) =>
            revealingFemale.Contains(hash) || strippers.Contains(hash) || cutsceneModels.Contains(hash) ||
            (cfg.IncludeMale && revealingMale.Contains(hash));

        // =====================================================================
        // dressing
        // =====================================================================
        // Puts the saved outfit on a ped. Returns true if the model has an outfit.
        bool Dress(Ped ped, bool force = false)
        {
            if (!cfg.Outfits.TryGetValue(ped.Model.Hash, out var outfit)) return false;
            if (!force && dressedHandles.Contains(ped.Handle)) return true;
            bool changed = false;
            foreach (var p in outfit)
            {
                if (!Function.Call<bool>(Hash.IS_PED_COMPONENT_VARIATION_VALID, ped.Handle, p.Comp, p.Drawable, p.Texture))
                    continue;
                int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, ped.Handle, p.Comp);
                int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, ped.Handle, p.Comp);
                if (d == p.Drawable && t == p.Texture) continue;
                Function.Call(Hash.SET_PED_COMPONENT_VARIATION, ped.Handle, p.Comp, p.Drawable, p.Texture, 0);
                changed = true;
            }
            if (changed) dressedCount++;
            dressedHandles.Add(ped.Handle);
            return true;
        }

        // =====================================================================
        // 1 + 2. ambient NPCs: dress, otherwise swap
        // =====================================================================
        // Tells GTA's population system to stop spawning revealing ambient NPCs at all,
        // so we only ever swap the few that already exist (big FPS win near beaches).
        // Models with a saved covered outfit keep spawning, they just get dressed.
        void UpdateSuppression(bool on)
        {
            if (!on && !suppressing) return;
            var models = revealingFemale.Concat(revealingMale);
            foreach (int h in models)
            {
                bool suppress = on && !cfg.Outfits.ContainsKey(h) &&
                                (revealingFemale.Contains(h) || cfg.IncludeMale);
                Function.Call(Hash.SET_PED_MODEL_IS_SUPPRESSED, h, suppress);
            }
            suppressing = on;
        }

        static bool PoolReady(List<Model> pool) => pool.Any(m => m.IsLoaded);

        void HandleNearbyPeds(Ped player)
        {
            int budget = cfg.MaxSwapsPerScan;

            foreach (Ped ped in World.GetNearbyPeds(player, cfg.ScanRadius))
            {
                if (ped == null || !ped.Exists() || ped.IsPlayer || ped.IsDead) continue;
                if (lineup.Count > 0 && lineup.Any(l => l.ped != null && l.ped.Handle == ped.Handle)) continue;
                int hash = ped.Model.Hash;

                // dressing is safe for every ped, mission peds included
                if (cfg.DressPeds && Dress(ped)) continue;

                if (cfg.LooksOnly) continue; // looks-only: dressing above is all we do

                bool female = revealingFemale.Contains(hash);
                bool male = cfg.IncludeMale && revealingMale.Contains(hash);
                if (!female && !male) continue;

                // story / location NPCs (e.g. the cult camp): can't delete them without
                // breaking missions, so they go invisible and a clothed stand-in takes their place
                if (!cfg.SwapMissionPeds && IsMissionEntity(ped))
                {
                    if (cfg.HideMissionPeds && !standIns.ContainsKey(ped.Handle))
                    {
                        var p = female ? clothedFemale : clothedMale;
                        if (!PoolReady(p)) { RequestModels(); continue; }
                        AddStandIn(ped, p);
                    }
                    continue;
                }

                if (!cfg.SwapNpcs || budget <= 0 || skipHandles.Contains(ped.Handle)) continue;

                var pool = female ? clothedFemale : clothedMale;
                if (!PoolReady(pool)) { RequestModels(); continue; } // models still loading: retry next scan

                if (Swap(ped, pool, wander: true) != null)
                {
                    budget--;
                    swappedCount++;
                }
                else skipHandles.Add(ped.Handle);
            }
        }

        void AddStandIn(Ped orig, List<Model> pool)
        {
            var ready = pool.Where(m => m.IsLoaded).ToList();
            Ped sub = World.CreatePed(ready[rng.Next(ready.Count)], orig.Position, orig.Heading);
            if (sub == null || !sub.Exists()) return;

            orig.IsVisible = false;                     // keeps collision + mission logic
            Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, sub.Handle, orig.Handle, false);
            sub.BlockPermanentEvents = true;            // don't run off when shots fire
            standIns[orig.Handle] = (orig, sub, false);
            swappedCount++;
        }

        // keeps every stand-in on top of its invisible original
        void SyncStandIns()
        {
            if (standIns.Count == 0 || Game.GameTime < nextStandInSync) return;
            nextStandInSync = Game.GameTime + 300;

            foreach (var key in standIns.Keys.ToList())
            {
                var (orig, sub, moving) = standIns[key];
                if (orig == null || !orig.Exists() || sub == null || !sub.Exists())
                {
                    if (sub != null && sub.Exists()) sub.Delete();
                    standIns.Remove(key);
                    continue;
                }
                if (orig.IsDead) { if (!sub.IsDead) sub.Kill(); continue; }
                if (orig.IsVisible) orig.IsVisible = false; // scripts may un-hide it

                float dist = sub.Position.DistanceTo(orig.Position);
                float speed = Function.Call<float>(Hash.GET_ENTITY_SPEED, orig.Handle);
                bool nowMoving = speed > 0.4f;

                if (dist > 4f || orig.IsInVehicle())
                {
                    // too far behind (or got in a car): snap back to the original
                    Vector3 o = orig.Position;
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, sub.Handle, o.X, o.Y, o.Z, false, false, false);
                    sub.Heading = orig.Heading;
                    nowMoving = !nowMoving; // force a fresh task below
                }

                if (nowMoving != moving)
                {
                    if (nowMoving)
                        Function.Call(Hash.TASK_GO_TO_ENTITY, sub.Handle, orig.Handle, -1, 0.3f,
                            speed > 3f ? 3f : speed > 1.8f ? 2f : 1f, 1073741824, 0);
                    else
                    {
                        sub.Task.ClearAll();
                        sub.Heading = orig.Heading;
                    }
                    standIns[key] = (orig, sub, nowMoving);
                }
                else if (!nowMoving && Math.Abs(sub.Heading - orig.Heading) > 20f)
                {
                    sub.Heading = orig.Heading;
                }
            }
        }

        void RestoreProtected()
        {
            foreach (var (orig, sub, _) in standIns.Values)
            {
                if (sub != null && sub.Exists()) sub.Delete();
                if (orig != null && orig.Exists()) orig.IsVisible = true;
            }
            standIns.Clear();
        }

        Ped Swap(Ped old, List<Model> pool, bool wander)
        {
            if (pool.Count == 0) return null;
            // only use models that are already loaded (no waiting = no stutter)
            var ready = pool.Where(m => m.IsLoaded).ToList();
            if (ready.Count == 0) { foreach (var m in pool) m.Request(); return null; }
            Model model = ready[rng.Next(ready.Count)];

            Vector3 pos = old.Position;
            float heading = old.Heading;
            Vehicle veh = old.IsInVehicle() ? old.CurrentVehicle : null;
            VehicleSeat seat = veh != null ? old.SeatIndex : VehicleSeat.None;

            old.Delete();

            Ped fresh = World.CreatePed(model, pos, heading);
            if (fresh == null || !fresh.Exists()) return null;

            if (veh != null && veh.Exists())
            {
                fresh.SetIntoVehicle(veh, seat);
                if (seat == VehicleSeat.Driver) fresh.Task.CruiseWithVehicle(veh, 15f);
            }
            else if (wander) fresh.Task.WanderAround();

            if (wander) fresh.MarkAsNoLongerNeeded();
            return fresh;
        }

        static bool IsMissionEntity(Entity e) =>
            Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, e.Handle);

        // =====================================================================
        // 3. strip club
        // =====================================================================
        void HandleClub(Ped player, bool inClub)
        {
            if (!inClub)
            {
                if (clubDancers.Count > 0) CleanupDancers();
                if (danceLoaded)
                {
                    foreach (var a in DanceAnims) Function.Call(Hash.REMOVE_ANIM_DICT, a.dict);
                    danceLoaded = false;
                }
                return;
            }
            LoadDanceAnims();

            // keep existing dancers in sync with the (hidden) stripper they replace
            foreach (var key in clubDancers.Keys.ToList())
            {
                var (orig, dancer) = clubDancers[key];
                if (orig == null || !orig.Exists() || orig.IsDead)
                {
                    if (dancer != null && dancer.Exists()) dancer.Delete();
                    clubDancers.Remove(key);
                    continue;
                }
                if (orig.IsVisible) orig.IsVisible = false; // the club script may un-hide her
                if (dancer == null || !dancer.Exists()) { clubDancers.Remove(key); continue; }
                if (dancer.Position.DistanceTo(orig.Position) > 1.0f)
                {
                    Vector3 o = orig.Position;
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, dancer.Handle, o.X, o.Y, o.Z, false, false, false);
                    dancer.Heading = orig.Heading;
                }
            }

            int budget = 2;
            foreach (Ped ped in World.GetNearbyPeds(player, cfg.ClubRadius + 10f))
            {
                if (budget <= 0) break;
                if (ped == null || !ped.Exists() || ped.IsPlayer || ped.IsDead) continue;
                if (!strippers.Contains(ped.Model.Hash) || clubDancers.ContainsKey(ped.Handle)) continue;

                if (Dress(ped)) continue; // covered outfit saved -> just dress her
                if (cfg.LooksOnly) continue; // looks-only: no replacement dancers

                var ready = clothedFemale.Where(m => m.IsLoaded).ToList();
                if (ready.Count == 0) { foreach (var m in clothedFemale) m.Request(); return; }

                Ped dancer = World.CreatePed(ready[rng.Next(ready.Count)], ped.Position, ped.Heading);
                if (dancer == null || !dancer.Exists()) continue;

                ped.IsVisible = false;                      // hide the real one, keep her alive
                Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, dancer.Handle, ped.Handle, false);
                dancer.BlockPermanentEvents = true;
                Dance(dancer);
                clubDancers[ped.Handle] = (ped, dancer);
                swappedCount++;
                budget--;
            }
        }

        void Dance(Ped ped)
        {
            foreach (var (dict, clip) in DanceAnims)
            {
                if (!Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, dict)) continue;
                Function.Call(Hash.TASK_PLAY_ANIM, ped.Handle, dict, clip, 8.0f, -8.0f, -1, 1, 0.0f, false, false, false);
                return;
            }
            // no dance anim loaded yet -> at least don't stand frozen
            Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, ped.Handle, "WORLD_HUMAN_PARTYING", 0, true);
        }

        // removes our dancers and brings the real strippers back
        void CleanupDancers()
        {
            foreach (var (orig, dancer) in clubDancers.Values)
            {
                if (dancer != null && dancer.Exists()) dancer.Delete();
                if (orig != null && orig.Exists()) orig.IsVisible = true;
            }
            clubDancers.Clear();
        }

        // =====================================================================
        // 4. cutscenes: dress live, hide only if there's no outfit
        // =====================================================================
        void CutsceneFrame()
        {
            if (Game.GameTime >= nextCutsceneRescan)
            {
                nextCutsceneRescan = Game.GameTime + 250;
                cutsceneTargets.Clear();
                foreach (Ped ped in World.GetAllPeds())
                {
                    if (ped == null || !ped.Exists() || ped.IsPlayer) continue;
                    int h = ped.Model.Hash;
                    if (cfg.Outfits.ContainsKey(h) || IsRevealing(h)) cutsceneTargets.Add(ped);
                }
            }

            // every frame, because cutscenes can re-apply their own clothes
            foreach (var ped in cutsceneTargets)
            {
                if (ped == null || !ped.Exists()) continue;
                if (Dress(ped, force: true)) continue;
                if (cfg.CutsceneHideFallback && IsRevealing(ped.Model.Hash))
                {
                    if (ped.IsVisible)
                    {
                        ped.IsVisible = false;
                        if (!hiddenPeds.Contains(ped)) { hiddenPeds.Add(ped); hiddenCount++; }
                    }
                }
            }
        }

        void RestoreHidden()
        {
            foreach (var p in hiddenPeds)
                if (p != null && p.Exists()) p.IsVisible = true;
            hiddenPeds.Clear();
            cutsceneTargets.Clear();
        }

        // =====================================================================
        // 5. Outfit Studio
        // =====================================================================
        void StudioPickTarget(Ped player, bool next)
        {
            var peds = World.GetNearbyPeds(player, 12f)
                .Where(p => p != null && p.Exists() && !p.IsPlayer && !p.IsDead)
                .OrderBy(p => p.Position.DistanceTo(player.Position)).ToList();
            if (peds.Count == 0) { studioPed = null; return; }

            int idx = 0;
            if (next && studioPed != null)
            {
                int cur = peds.FindIndex(p => p.Handle == studioPed.Handle);
                idx = (cur + 1) % peds.Count;
            }
            studioPed = peds[idx];
            studioChanged.Clear();

            // freeze them so you can look at the clothes
            studioPed.BlockPermanentEvents = true;
            studioPed.Task.ClearAllImmediately();
            Function.Call(Hash.TASK_STAND_STILL, studioPed.Handle, -1);
        }

        void StudioRelease()
        {
            if (studioPed != null && studioPed.Exists())
            {
                studioPed.BlockPermanentEvents = false;
                studioPed.Task.ClearAll();
                studioPed.Task.WanderAround();
            }
            studioPed = null;
        }

        void StudioFrame(Ped player)
        {
            BlockMenuControls(); // arrows/Enter shouldn't open the phone
            // stop numpad keys from also moving the car / camera
            Game.DisableControlThisFrame(GTA.Control.VehicleFlyPitchUpOnly);
            Game.DisableControlThisFrame(GTA.Control.VehicleFlyPitchDownOnly);

            var lines = new List<string> { "~y~OUTFIT STUDIO~w~   [F9] close" };
            if (studioPed == null || !studioPed.Exists())
            {
                lines.Add("No NPC nearby. Walk up to one and press Tab.");
                DrawLines(lines);
                return;
            }

            Vector3 head = studioPed.Position + new Vector3(0f, 0f, 1.2f);
            World.DrawMarker(MarkerType.UpsideDownCone, head, Vector3.Zero, Vector3.Zero,
                new Vector3(0.3f, 0.3f, 0.3f), Color.FromArgb(180, 90, 140, 255));

            int h = studioPed.Model.Hash;
            int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, studioPed.Handle, studioComp);
            int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, studioPed.Handle, studioComp);
            int dMax = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, studioPed.Handle, studioComp);
            int tMax = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, studioPed.Handle, studioComp, d);

            lines.Add($"Model: {HashKey(h)}   " + (cfg.Outfits.ContainsKey(h) ? "~g~outfit saved~w~" : "~r~no outfit~w~"));
            lines.Add($"Part [{studioComp}] {CompNames[studioComp]}   ({(studioChanged.Contains(studioComp) ? "~y~changed~w~" : "original")})");
            lines.Add($"Clothing {d + 1}/{Math.Max(dMax, 1)}   Color {t + 1}/{Math.Max(tMax, 1)}");
            lines.Add("Up/Down part   Left/Right clothing   PgUp/PgDn color");
            lines.Add("Enter SAVE for this model   Delete remove saved   Tab next NPC");
            DrawLines(lines);
        }

        void OpenStudio()
        {
            studio = true;
            StudioPickTarget(Game.Player.Character, next: false);
        }

        // arrow-key layout (works without a numpad) mapped onto the numpad layout
        static Keys StudioArrows(Keys k)
        {
            switch (k)
            {
                case Keys.Up: return Keys.NumPad7;       // previous part
                case Keys.Down: return Keys.NumPad9;     // next part
                case Keys.Left: return Keys.NumPad4;     // previous clothing
                case Keys.Right: return Keys.NumPad6;    // next clothing
                case Keys.PageUp: return Keys.NumPad8;   // next color
                case Keys.PageDown: return Keys.NumPad2; // previous color
                case Keys.Enter: return Keys.NumPad5;    // save
                case Keys.Delete: return Keys.NumPad3;   // delete saved
                case Keys.Tab: return Keys.NumPad1;      // next NPC
                default: return k;
            }
        }

        void StudioKey(Keys key, Ped player)
        {
            key = StudioArrows(key);
            if (key == Keys.NumPad1) { StudioPickTarget(player, next: true); return; }
            if (studioPed == null || !studioPed.Exists()) return;

            int ped = studioPed.Handle;
            switch (key)
            {
                case Keys.NumPad7: studioComp = (studioComp + 11) % 12; return;
                case Keys.NumPad9: studioComp = (studioComp + 1) % 12; return;

                case Keys.NumPad4:
                case Keys.NumPad6:
                {
                    int max = Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, ped, studioComp);
                    if (max <= 1) return;
                    int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, ped, studioComp);
                    d = (d + (key == Keys.NumPad6 ? 1 : max - 1)) % max;
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, ped, studioComp, d, 0, 0);
                    studioChanged.Add(studioComp);
                    return;
                }

                case Keys.NumPad8:
                case Keys.NumPad2:
                {
                    int d = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, ped, studioComp);
                    int max = Function.Call<int>(Hash.GET_NUMBER_OF_PED_TEXTURE_VARIATIONS, ped, studioComp, d);
                    if (max <= 1) return;
                    int t = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, ped, studioComp);
                    t = (t + (key == Keys.NumPad8 ? 1 : max - 1)) % max;
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, ped, studioComp, d, t, 0);
                    studioChanged.Add(studioComp);
                    return;
                }

                case Keys.NumPad5: StudioSave(); return;
                case Keys.NumPad3: StudioDelete(); return;
            }
        }

        void StudioSave()
        {
            if (studioChanged.Count == 0) { Notify("Change some clothes first (Left/Right)"); return; }
            int h = studioPed.Model.Hash;

            // merge with what's already saved for this model
            var merged = new Dictionary<int, Piece>();
            if (cfg.Outfits.TryGetValue(h, out var existing))
                foreach (var p in existing) merged[p.Comp] = p;
            foreach (int c in studioChanged)
                merged[c] = new Piece(c,
                    Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, studioPed.Handle, c),
                    Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, studioPed.Handle, c));

            var list = merged.Values.OrderBy(p => p.Comp).ToList();
            cfg.Outfits[h] = list;
            try
            {
                Ini.Set(iniPath, "Outfits", HashKey(h), string.Join(", ", list));
                iniStamp = File.GetLastWriteTimeUtc(iniPath); // don't trigger a reload
                Notify("~g~Outfit saved~w~ for " + HashKey(h) + ". Applies to all of them now.");
            }
            catch (Exception ex) { Notify("~r~Save failed: " + ex.Message); }
            studioChanged.Clear();
        }

        void StudioDelete()
        {
            int h = studioPed.Model.Hash;
            if (!cfg.Outfits.Remove(h)) { Notify("Nothing saved for this model"); return; }
            try
            {
                Ini.Remove(iniPath, "Outfits", HashKey(h));
                iniStamp = File.GetLastWriteTimeUtc(iniPath);
                Notify("Saved outfit deleted");
            }
            catch (Exception ex) { Notify("~r~Delete failed: " + ex.Message); }
        }

        static string HashKey(int h) => "0x" + ((uint)h).ToString("X8");

        // =====================================================================
        // keys + overlay
        // =====================================================================
        void OnKeyDown(object sender, KeyEventArgs e)
        {
            Ped player = Game.Player.Character;

            if (e.KeyCode == cfg.MenuKey) { if (menuOpen) CloseMenu(); else OpenMenu(); return; }
            if (menuOpen) { MenuKey(e.KeyCode); return; }

            if (e.KeyCode == cfg.ToggleKey) SetEnabled(!enabled);
            else if (e.KeyCode == cfg.OverlayKey) overlay = !overlay;
            else if (e.KeyCode == cfg.StudioKey)
            {
                if (studio) { studio = false; StudioRelease(); }
                else OpenStudio();
            }
            else if (studio) StudioKey(e.KeyCode, player);
            else FunKey(e.KeyCode);
        }

        void SetEnabled(bool on)
        {
            enabled = on;
            if (!on) { CleanupDancers(); RestoreHidden(); RestoreProtected(); UpdateSuppression(false); ReleaseModels(); }
            else { nextSuppress = 0; nextScan = 0; dressedHandles.Clear(); RequestModels(); }
            skipHandles.Clear();
            Notify(on ? "~g~ON" : "~r~OFF");
        }

        void DrawOverlay(Ped player)
        {
            bool inClub = player.Position.DistanceTo(cfg.ClubCenter) < cfg.ClubRadius;
            string nearest = "-";
            float best = 9999f;
            foreach (Ped p in World.GetNearbyPeds(player, 15f))
            {
                if (p == null || !p.Exists() || p.IsPlayer) continue;
                float d = p.Position.DistanceTo(player.Position);
                if (d < best)
                {
                    best = d;
                    int h = p.Model.Hash;
                    nearest = HashKey(h) + (cfg.Outfits.ContainsKey(h) ? "  ~g~(outfit saved)" : IsRevealing(h) ? "  ~r~(revealing)" : "");
                }
            }

            Vector3 pos = player.Position;
            DrawLines(new List<string>
            {
                "ModestyMod " + (enabled ? "~g~ON" : "~r~OFF") + "~w~   F8 menu   F10 toggle   F9 outfit studio",
                "Dress: " + OnOff(cfg.DressPeds) + "  Swap: " + OnOff(cfg.SwapNpcs) + "  Shirtless men: " + OnOff(cfg.IncludeMale) +
                    "  Club: " + OnOff(cfg.StripClub) + "  Cutscenes: " + OnOff(cfg.CutsceneClothes),
                $"Dressed: {dressedCount}   Swapped: {swappedCount}   Hidden in cutscenes: {hiddenCount}   Outfits saved: {cfg.Outfits.Count}",
                "In club: " + (inClub ? "yes" : "no") + $"   Pos: {pos.X:0.0}, {pos.Y:0.0}, {pos.Z:0.0}",
                "Nearest NPC: " + nearest,
            });
        }

        static void DrawLines(List<string> lines)
        {
            for (int i = 0; i < lines.Count; i++)
                Draw.Text(lines[i], 20f, 20f + i * 22f, 0.35f, Color.White, GTA.UI.Font.ChaletLondon, Align.Left, true);
        }

        static string OnOff(bool b) => b ? "~g~on~w~" : "~r~off~w~";

        static void Notify(string msg) => GTA.UI.Notification.Show("~b~ModestyMod~w~: " + msg);
    }

    // =========================================================================
    // Config (tiny INI reader, so the file can be re-read live)
    // =========================================================================
    public class Config
    {
        public bool Enabled = true;
        public bool DressPeds = true;
        public bool SwapNpcs = true;
        public bool IncludeMale = true;
        public bool SwapMissionPeds = false;
        public bool StripClub = true;
        public bool CutsceneClothes = true;
        public bool CutsceneHideFallback = true;
        public bool HideMissionPeds = true;
        public bool LooksOnly = true; // only change clothes on the same NPC: never delete, swap or stand in

        public float ScanRadius = 80f;
        public int ScanIntervalMs = 1000;
        public int MaxSwapsPerScan = 2;

        public Keys ToggleKey = Keys.F10;
        public Keys OverlayKey = Keys.F11;
        public Keys StudioKey = Keys.F9;
        public Keys MenuKey = Keys.F8;

        public Vector3 ClubCenter = new Vector3(116.0f, -1293.0f, 28.3f);
        public float ClubRadius = 28f;

        public List<string> RevealingFemale = new List<string>
            { "a_f_y_topless_01", "a_f_y_beach_01", "a_f_y_beach_02", "a_f_m_beach_01", "a_f_m_fatcult_01", "u_f_y_poppymich" };
        public List<string> RevealingMale = new List<string>
        {
            "a_m_y_beach_01", "a_m_y_beach_02", "a_m_y_beach_03", "a_m_m_beach_01", "a_m_m_beach_02",
            "a_m_y_musclbeac_01", "a_m_y_musclbeac_02",
            "a_m_m_acult_01", "a_m_o_acult_01", "a_m_o_acult_02", "a_m_y_acult_01", "a_m_y_acult_02",
            "u_m_y_justin",
        };
        public List<string> Strippers = new List<string> { "s_f_y_stripper_01", "s_f_y_stripper_02", "s_f_y_stripperlite" };
        public List<string> CutsceneModels = new List<string> { "csb_stripper_01", "csb_stripper_02" };
        public List<string> ClothedFemale = new List<string>
            { "a_f_y_tourist_01", "a_f_y_tourist_02", "a_f_y_hipster_01", "a_f_y_business_02", "a_f_m_tourist_01" };
        public List<string> ClothedMale = new List<string>
            { "a_m_y_hipster_01", "a_m_m_tourist_01", "a_m_y_business_01", "a_m_y_genstreet_01", "a_m_m_bevhills_01" };

        // model hash -> covered outfit
        public Dictionary<int, List<Piece>> Outfits = new Dictionary<int, List<Piece>>();

        public static Config Load(string path)
        {
            var c = new Config();
            if (!File.Exists(path)) return c;

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var outfits = new List<KeyValuePair<string, string>>();
            string section = "";
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (section.Equals("Outfits", StringComparison.OrdinalIgnoreCase)) outfits.Add(new KeyValuePair<string, string>(k, v));
                else map[section + "." + k] = v;
            }

            c.Enabled = Bool(map, "General.Enabled", c.Enabled);
            c.DressPeds = Bool(map, "Features.DressPeds", c.DressPeds);
            c.SwapNpcs = Bool(map, "Features.SwapNpcs", c.SwapNpcs);
            c.IncludeMale = Bool(map, "Features.IncludeMale", c.IncludeMale);
            c.SwapMissionPeds = false; // removed: deleting story NPCs breaks missions
            c.StripClub = Bool(map, "Features.StripClub", c.StripClub);
            c.CutsceneClothes = Bool(map, "Features.CutsceneClothes", c.CutsceneClothes);
            c.CutsceneHideFallback = Bool(map, "Features.CutsceneHideFallback", c.CutsceneHideFallback);
            c.HideMissionPeds = Bool(map, "Features.HideMissionPeds", c.HideMissionPeds);
            c.LooksOnly = Bool(map, "Features.LooksOnly", c.LooksOnly);

            c.ScanRadius = Float(map, "Tuning.ScanRadius", c.ScanRadius);
            c.ScanIntervalMs = (int)Float(map, "Tuning.ScanIntervalMs", c.ScanIntervalMs);
            c.MaxSwapsPerScan = (int)Float(map, "Tuning.MaxSwapsPerScan", c.MaxSwapsPerScan);
            c.ClubRadius = Float(map, "Tuning.ClubRadius", c.ClubRadius);
            if (map.TryGetValue("Tuning.ClubCenter", out var cc))
            {
                var p = cc.Split(',');
                if (p.Length == 3 && F(p[0], out var x) && F(p[1], out var y) && F(p[2], out var z))
                    c.ClubCenter = new Vector3(x, y, z);
            }

            c.ToggleKey = Key(map, "Keys.Toggle", c.ToggleKey);
            c.OverlayKey = Key(map, "Keys.Overlay", c.OverlayKey);
            c.StudioKey = Key(map, "Keys.OutfitStudio", c.StudioKey);
            c.MenuKey = Key(map, "Keys.Menu", c.MenuKey);

            c.RevealingFemale = List(map, "Models.RevealingFemale", c.RevealingFemale);
            c.RevealingMale = List(map, "Models.RevealingMale", c.RevealingMale);
            c.Strippers = List(map, "Models.Strippers", c.Strippers);
            c.CutsceneModels = List(map, "Models.CutsceneModels", c.CutsceneModels);
            c.ClothedFemale = List(map, "Models.ClothedFemale", c.ClothedFemale);
            c.ClothedMale = List(map, "Models.ClothedMale", c.ClothedMale);

            foreach (var kv in outfits)
            {
                int hash = ParseModelKey(kv.Key);
                var pieces = new List<Piece>();
                foreach (var part in kv.Value.Split(','))
                {
                    var n = part.Trim().Split(':');
                    if (n.Length == 3 && int.TryParse(n[0], out var cp) && int.TryParse(n[1], out var dr) && int.TryParse(n[2], out var tx)
                        && cp >= 0 && cp < 12)
                        pieces.Add(new Piece(cp, dr, tx));
                }
                if (pieces.Count > 0) c.Outfits[hash] = pieces;
            }
            return c;
        }

        // "0x1A2B3C4D" or a model name like "a_f_y_beach_01"
        internal static int ParseModelKey(string key)
        {
            if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(key.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u))
                return unchecked((int)u);
            return new Model(key).Hash;
        }

        static bool F(string s, out float f) =>
            float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f);

        static bool Bool(Dictionary<string, string> m, string k, bool d) =>
            m.TryGetValue(k, out var v) ? (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1") : d;

        static float Float(Dictionary<string, string> m, string k, float d) =>
            m.TryGetValue(k, out var v) && F(v, out var f) ? f : d;

        static Keys Key(Dictionary<string, string> m, string k, Keys d) =>
            m.TryGetValue(k, out var v) && Enum.TryParse(v, true, out Keys key) ? key : d;

        static List<string> List(Dictionary<string, string> m, string k, List<string> d)
        {
            if (!m.TryGetValue(k, out var v)) return d;
            return v.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }
    }

    // =========================================================================
    // INI writer (keeps comments + layout)
    // =========================================================================
    static class Ini
    {
        public static void Set(string path, string section, string key, string value)
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            int idx = Find(lines, section, key, out int sectionEnd);
            if (idx >= 0) lines[idx] = $"{key} = {value}";
            else if (sectionEnd >= 0) lines.Insert(sectionEnd, $"{key} = {value}");
            else { lines.Add(""); lines.Add($"[{section}]"); lines.Add($"{key} = {value}"); }
            File.WriteAllLines(path, lines);
        }

        public static void Remove(string path, string section, string key)
        {
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path).ToList();
            int idx = Find(lines, section, key, out _);
            if (idx < 0) return;
            lines.RemoveAt(idx);
            File.WriteAllLines(path, lines);
        }

        static int Find(List<string> lines, string section, string key, out int sectionEnd)
        {
            sectionEnd = -1;
            string cur = "";
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    cur = line.Substring(1, line.Length - 2).Trim();
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) sectionEnd = i + 1;
                    continue;
                }
                if (!cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
                if (line.Length > 0) sectionEnd = i + 1;
                int eq = line.IndexOf('=');
                if (eq > 0 && !line.StartsWith(";") && line.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }
    }
}
