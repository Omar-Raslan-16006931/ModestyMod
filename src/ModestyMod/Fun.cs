// Superpowers, chaos and fun vehicle stuff for the F8 menu.
// Hotkeys (only while the menu is closed):
//   B  on foot: Force push (if on)      in a car: Rocket boost (if on)
//   N  on foot: Blink forward (if on)   in a car: Car jump (if on)
//   Flight: Space up, Ctrl down, W fly where you look, Shift = faster

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;

namespace ModestyMod
{
    public partial class Main
    {
        // superpowers
        bool flight, flash, superPunch, fireBullets, explosiveBullets, forcePush, blink, bulletTime,
             invisible, thermal, nightVision, lowGravity;
        // chaos
        bool drunk, riot, meteors, blackHole, carRain, clumsyCity;
        // vehicle
        bool rainbowCar, rocketBoost, carJump, unbreakableCar;

        // state to undo things when switched off
        bool flightWas, flashWas, bulletTimeWas, invisibleWas, thermalWas, nightWas, gravityWas, drunkWas, riotWas, unbreakableWas;
        Vehicle unbreakableVeh;
        int nextMeteor, nextCarRain, nextClumsy;
        float rainbowHue;
        readonly Queue<Vehicle> rainedCars = new Queue<Vehicle>();
        readonly List<Ped> buddies = new List<Ped>();
        readonly Random rng = new Random();

        static readonly string[] RainModels = { "blista", "panto", "issi2", "dilettante", "bus", "taco", "mule", "rhapsody", "stretch", "airtug" };
        const string DrunkWalk = "move_m@drunk@verydrunk";

        Menu BuildPowersMenu() => new Menu("Superpowers")
            .Toggle("Iron Man flight", () => flight, v => flight = v)
            .Toggle("Flash speed (hold sprint)", () => flash, v => flash = v)
            .Toggle("Super punch", () => superPunch, v => superPunch = v)
            .Toggle("Force push  [B]", () => forcePush, v => forcePush = v)
            .Toggle("Blink teleport  [N]", () => blink, v => blink = v)
            .Toggle("Fire bullets", () => fireBullets, v => fireBullets = v)
            .Toggle("Explosive bullets", () => explosiveBullets, v => explosiveBullets = v)
            .Toggle("Bullet time (slow-mo)", () => bulletTime, v => bulletTime = v)
            .Toggle("Invisible", () => invisible, v => invisible = v)
            .Toggle("Thermal vision", () => thermal, v => { thermal = v; if (v) nightVision = false; })
            .Toggle("Night vision", () => nightVision, v => { nightVision = v; if (v) thermal = false; })
            .Toggle("Moon gravity (cars)", () => lowGravity, v => lowGravity = v);

        Menu BuildChaosMenu() => new Menu("Chaos & fun")
            .Toggle("Drunk mode", () => drunk, v => drunk = v)
            .Toggle("Meteor shower", () => meteors, v => meteors = v)
            .Toggle("Black hole", () => blackHole, v => blackHole = v)
            .Toggle("Raining cars", () => carRain, v => { carRain = v; if (!v) ClearRainedCars(); })
            .Toggle("Clumsy city (NPCs trip)", () => clumsyCity, v => clumsyCity = v)
            .Toggle("Riot mode", () => riot, v => riot = v)
            .Do("Launch nearby cars to space", LaunchCars)
            .Do("Blow up nearby cars", BlowUpCars)
            .Do("Lightning strike", () => Function.Call(Hash.FORCE_LIGHTNING_FLASH))
            .Do("Spawn 3 bodyguards", () => pendingAction = SpawnBodyguards)
            .Do("Clone myself", CloneMe)
            .Do("Dismiss bodyguards + clones", DismissBuddies);

        Menu BuildFunCarMenu() => new Menu("Fun vehicle")
            .Toggle("Rocket boost  [B]", () => rocketBoost, v => rocketBoost = v)
            .Toggle("Car jump  [N]", () => carJump, v => carJump = v)
            .Toggle("Rainbow paint", () => rainbowCar, v => rainbowCar = v)
            .Toggle("Unbreakable car", () => unbreakableCar, v => unbreakableCar = v)
            .Do("Flip car upright", () =>
            {
                var v = Game.Player.Character.CurrentVehicle;
                if (v == null || !v.Exists()) { Notify("You're not in a vehicle"); return; }
                v.Rotation = new Vector3(0f, 0f, v.Rotation.Z);
                v.Position += new Vector3(0f, 0f, 1f);
            });

        // =====================================================================
        // hotkeys
        // =====================================================================
        bool FunKey(Keys key)
        {
            Ped me = Game.Player.Character;
            bool inCar = me.IsInVehicle();
            if (key == Keys.B)
            {
                if (inCar && rocketBoost)
                {
                    var v = me.CurrentVehicle;
                    v.Velocity += v.ForwardVector * 25f;
                    Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "SMALL_EXPLOSION_SHAKE", 0.3f);
                    return true;
                }
                if (!inCar && forcePush) { ForcePush(me); return true; }
            }
            else if (key == Keys.N)
            {
                if (inCar && carJump)
                {
                    var v = me.CurrentVehicle;
                    v.Velocity += new Vector3(0f, 0f, 9f);
                    return true;
                }
                if (!inCar && blink) { Blink(me); return true; }
            }
            return false;
        }

        void ForcePush(Ped me)
        {
            Vector3 dir = GameplayCamera.Direction;
            foreach (Ped p in World.GetNearbyPeds(me, 25f))
            {
                if (p == null || !p.Exists() || p == me || buddies.Contains(p)) continue;
                Vector3 to = p.Position - me.Position;
                if (Vector3.Dot(Vector3.Normalize(to), dir) < 0.3f) continue; // only in front
                p.Ragdoll(3000);
                p.Velocity = Vector3.Normalize(to) * 25f + new Vector3(0f, 0f, 8f);
            }
            foreach (Vehicle v in World.GetNearbyVehicles(me, 30f))
            {
                if (v == null || !v.Exists()) continue;
                Vector3 to = v.Position - me.Position;
                if (Vector3.Dot(Vector3.Normalize(to), dir) < 0.3f) continue;
                v.Velocity = Vector3.Normalize(to) * 30f + new Vector3(0f, 0f, 10f);
            }
            Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "SMALL_EXPLOSION_SHAKE", 0.4f);
        }

        void Blink(Ped me)
        {
            Vector3 dir = GameplayCamera.Direction;
            dir.Z = 0f;
            if (dir.Length() < 0.01f) return;
            Vector3 target = me.Position + Vector3.Normalize(dir) * 15f;
            var outZ = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, target.X, target.Y, target.Z + 5f, outZ, false, false))
                target.Z = outZ.GetResult<float>();
            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, me.Handle, target.X, target.Y, target.Z + 0.1f, false, false, false);
        }

        // =====================================================================
        // per-frame
        // =====================================================================
        void FunTick()
        {
            Player pl = Game.Player;
            Ped me = pl.Character;
            bool onFoot = !me.IsInVehicle();
            bool keysFree = !menuOpen && !studio;

            // ---- weapons ----
            if (superPunch) Function.Call(Hash.SET_EXPLOSIVE_MELEE_THIS_FRAME, pl.Handle);
            if (fireBullets) Function.Call(Hash.SET_FIRE_AMMO_THIS_FRAME, pl.Handle);
            if (explosiveBullets) Function.Call(Hash.SET_EXPLOSIVE_AMMO_THIS_FRAME, pl.Handle);

            // ---- flight ----
            if (flight && onFoot)
            {
                me.CanRagdoll = false;
                me.IsInvincible = true;
                float speed = keysFree && Game.IsKeyPressed(Keys.ShiftKey) ? 60f : 25f;
                Vector3 vel = Vector3.Zero;
                if (keysFree && Game.IsKeyPressed(Keys.W)) vel += GameplayCamera.Direction * speed;
                if (keysFree && Game.IsKeyPressed(Keys.Space)) vel.Z += speed * 0.6f;
                if (keysFree && Game.IsKeyPressed(Keys.ControlKey)) vel.Z -= speed * 0.6f;
                bool hovering = vel == Vector3.Zero;
                // hover in the air instead of falling; let you land normally on the ground
                if (!hovering || me.HeightAboveGround > 1.5f)
                {
                    me.Velocity = hovering ? new Vector3(0f, 0f, 0.25f) : vel;
                    if (!hovering) me.Heading = GameplayCamera.Rotation.Z;
                }
                flightWas = true;
            }
            else if (flightWas)
            {
                me.CanRagdoll = true;
                if (!godMode) me.IsInvincible = false;
                flightWas = false;
            }

            // ---- flash ----
            if (flash && onFoot && keysFree && Game.IsControlPressed(GTA.Control.Sprint) && (me.IsRunning || me.IsSprinting))
            {
                me.CanRagdoll = false;
                Vector3 f = me.ForwardVector;
                me.Velocity = new Vector3(f.X * 22f, f.Y * 22f, me.Velocity.Z);
                flashWas = true;
            }
            else if (flashWas && !flight)
            {
                me.CanRagdoll = true;
                flashWas = false;
            }

            // ---- toggles with an off state ----
            if (bulletTime != bulletTimeWas) { Game.TimeScale = bulletTime ? 0.35f : 1f; bulletTimeWas = bulletTime; }
            if (invisible != invisibleWas) { me.IsVisible = !invisible; invisibleWas = invisible; }
            if (thermal != thermalWas) { Function.Call(Hash.SET_SEETHROUGH, thermal); thermalWas = thermal; }
            if (nightVision != nightWas) { Function.Call(Hash.SET_NIGHTVISION, nightVision); nightWas = nightVision; }
            if (lowGravity != gravityWas) { Function.Call(Hash.SET_GRAVITY_LEVEL, lowGravity ? 2 : 0); gravityWas = lowGravity; }
            if (riot != riotWas) { Function.Call(Hash.SET_RIOT_MODE_ENABLED, riot); riotWas = riot; }
            DrunkFrame(me);

            // ---- chaos ----
            int now = Game.GameTime;
            if (meteors && now >= nextMeteor)
            {
                nextMeteor = now + 350 + rng.Next(500);
                float a = (float)(rng.NextDouble() * Math.PI * 2), d = 12f + (float)rng.NextDouble() * 45f;
                Vector3 hit = me.Position + new Vector3((float)Math.Cos(a) * d, (float)Math.Sin(a) * d, 0f);
                Function.Call(Hash.ADD_EXPLOSION, hit.X, hit.Y, hit.Z, 7, 1f, true, false, 0.4f, false); // 7 = car explosion
            }
            if (blackHole) BlackHoleFrame(me);
            if (carRain && now >= nextCarRain) CarRainFrame(me, now);
            if (clumsyCity && now >= nextClumsy)
            {
                nextClumsy = now + 900;
                var peds = World.GetNearbyPeds(me, 40f).Where(p => p != null && p.Exists() && !p.IsPlayer && p.IsOnFoot && !buddies.Contains(p)).ToArray();
                if (peds.Length > 0) peds[rng.Next(peds.Length)].Ragdoll(2500);
            }

            // ---- vehicle ----
            Vehicle car = me.CurrentVehicle;
            if (rainbowCar && car != null && car.Exists())
            {
                rainbowHue = (rainbowHue + 1.5f) % 360f;
                Color c = FromHue(rainbowHue);
                Function.Call(Hash.SET_VEHICLE_CUSTOM_PRIMARY_COLOUR, car.Handle, (int)c.R, (int)c.G, (int)c.B);
                Function.Call(Hash.SET_VEHICLE_CUSTOM_SECONDARY_COLOUR, car.Handle, (int)c.R, (int)c.G, (int)c.B);
            }
            if (unbreakableCar && car != null && car.Exists())
            {
                if (unbreakableVeh != car) { SetUnbreakable(unbreakableVeh, false); unbreakableVeh = car; }
                SetUnbreakable(car, true);
                unbreakableWas = true;
            }
            else if (unbreakableWas) { SetUnbreakable(unbreakableVeh, false); unbreakableVeh = null; unbreakableWas = false; }

            buddies.RemoveAll(b => b == null || !b.Exists() || b.IsDead);
        }

        void DrunkFrame(Ped me)
        {
            if (drunk && !drunkWas)
            {
                Function.Call(Hash.REQUEST_CLIP_SET, DrunkWalk);
                if (!Function.Call<bool>(Hash.HAS_CLIP_SET_LOADED, DrunkWalk)) return; // try again next frame
                Function.Call(Hash.SET_PED_MOVEMENT_CLIPSET, me.Handle, DrunkWalk, 1f);
                Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "DRUNK_SHAKE", 1.5f);
                Function.Call(Hash.SET_TIMECYCLE_MODIFIER, "Drunk");
                drunkWas = true;
            }
            else if (!drunk && drunkWas)
            {
                Function.Call(Hash.RESET_PED_MOVEMENT_CLIPSET, me.Handle, 1f);
                Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, true);
                Function.Call(Hash.CLEAR_TIMECYCLE_MODIFIER);
                drunkWas = false;
            }
        }

        void BlackHoleFrame(Ped me)
        {
            Vector3 hole = me.Position + me.ForwardVector * 25f + new Vector3(0f, 0f, 12f);
            World.DrawMarker(MarkerType.DebugSphere, hole, Vector3.Zero, Vector3.Zero, new Vector3(2.5f, 2.5f, 2.5f), Color.FromArgb(220, 10, 0, 20));
            int n = 0;
            foreach (Vehicle v in World.GetNearbyVehicles(hole, 70f))
            {
                if (v == null || !v.Exists() || v == me.CurrentVehicle || ++n > 25) continue;
                Vector3 to = hole - v.Position;
                float d = Math.Max(to.Length(), 1f);
                v.Velocity = Vector3.Normalize(to) * Math.Min(30f, 6f + 300f / d);
            }
            n = 0;
            foreach (Ped p in World.GetNearbyPeds(hole, 50f))
            {
                if (p == null || !p.Exists() || p.IsPlayer || buddies.Contains(p) || p.IsInVehicle() || ++n > 25) continue;
                p.Ragdoll(1500);
                p.Velocity = Vector3.Normalize(hole - p.Position) * 15f;
            }
        }

        void CarRainFrame(Ped me, int now)
        {
            var model = new Model(RainModels[rng.Next(RainModels.Length)]);
            if (!model.IsValid) { nextCarRain = now + 200; return; }
            model.Request();
            if (!model.IsLoaded) return; // spawn as soon as it's loaded
            nextCarRain = now + 1200;
            float a = (float)(rng.NextDouble() * Math.PI * 2), d = 8f + (float)rng.NextDouble() * 30f;
            Vector3 pos = me.Position + new Vector3((float)Math.Cos(a) * d, (float)Math.Sin(a) * d, 45f);
            Vehicle v = World.CreateVehicle(model, pos, (float)rng.NextDouble() * 360f);
            model.MarkAsNoLongerNeeded();
            if (v == null) return;
            v.Rotation = new Vector3((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, 0f);
            rainedCars.Enqueue(v);
            while (rainedCars.Count > 15)
            {
                var old = rainedCars.Dequeue();
                if (old != null && old.Exists() && old != me.CurrentVehicle) old.Delete();
            }
        }

        void ClearRainedCars()
        {
            Ped me = Game.Player.Character;
            while (rainedCars.Count > 0)
            {
                var v = rainedCars.Dequeue();
                if (v != null && v.Exists() && v != me.CurrentVehicle) v.MarkAsNoLongerNeeded();
            }
        }

        void LaunchCars()
        {
            Ped me = Game.Player.Character;
            int n = 0;
            foreach (Vehicle v in World.GetNearbyVehicles(me, 60f))
            {
                if (v == null || !v.Exists() || v == me.CurrentVehicle) continue;
                v.Velocity = new Vector3((float)rng.NextDouble() * 6f - 3f, (float)rng.NextDouble() * 6f - 3f, 45f + (float)rng.NextDouble() * 20f);
                n++;
            }
            Notify(n == 0 ? "No cars nearby" : $"Launched {n} cars");
        }

        void BlowUpCars()
        {
            Ped me = Game.Player.Character;
            int n = 0;
            foreach (Vehicle v in World.GetNearbyVehicles(me, 60f))
            {
                if (v == null || !v.Exists() || v == me.CurrentVehicle || v.Position.DistanceTo(me.Position) < 8f) continue;
                v.Explode();
                n++;
            }
            Notify(n == 0 ? "No cars far enough away" : $"Boom x{n}");
        }

        void SpawnBodyguards()
        {
            var model = new Model("s_m_y_blackops_01");
            if (!model.Request(3000)) { Notify("Couldn't load bodyguards"); return; }
            Ped me = Game.Player.Character;
            int group = Function.Call<int>(Hash.GET_PED_GROUP_INDEX, me.Handle);
            for (int i = 0; i < 3; i++)
            {
                Vector3 pos = me.Position + me.RightVector * (i - 1) * 1.5f - me.ForwardVector * 2f;
                Ped g = World.CreatePed(model, pos, me.Heading);
                if (g == null) continue;
                MakeBuddy(g, group);
                g.Weapons.Give(WeaponHash.CarbineRifle, 9999, true, true);
                g.Armor = 100;
            }
            model.MarkAsNoLongerNeeded();
            Notify("Bodyguards ready");
        }

        void CloneMe()
        {
            Ped me = Game.Player.Character;
            int h = Function.Call<int>(Hash.CLONE_PED, me.Handle, false, false, true);
            if (h == 0) { Notify("Couldn't clone"); return; }
            if (!(Entity.FromHandle(h) is Ped c)) { Notify("Couldn't clone"); return; }
            c.Position = me.Position + me.RightVector * 1.5f;
            MakeBuddy(c, Function.Call<int>(Hash.GET_PED_GROUP_INDEX, me.Handle));
            c.Weapons.Give(WeaponHash.Pistol, 9999, true, true);
            Notify("Clone made");
        }

        void MakeBuddy(Ped p, int group)
        {
            Function.Call(Hash.SET_PED_AS_GROUP_MEMBER, p.Handle, group);
            Function.Call(Hash.SET_PED_NEVER_LEAVES_GROUP, p.Handle, true);
            p.RelationshipGroup = Game.Player.Character.RelationshipGroup;
            p.MaxHealth = 400;
            p.Health = 400;
            buddies.Add(p);
        }

        void DismissBuddies()
        {
            foreach (var b in buddies) if (b != null && b.Exists()) b.Delete();
            int n = buddies.Count;
            buddies.Clear();
            Notify(n == 0 ? "No bodyguards" : "Dismissed");
        }

        static void SetUnbreakable(Vehicle v, bool on)
        {
            if (v == null || !v.Exists()) return;
            v.IsInvincible = on;
            Function.Call(Hash.SET_VEHICLE_CAN_BE_VISIBLY_DAMAGED, v.Handle, !on);
            if (on && v.EngineHealth < 1000f) v.Repair();
        }

        static Color FromHue(float h)
        {
            float x = 1f - Math.Abs(h / 60f % 2f - 1f);
            (float r, float g, float b) = h < 60 ? (1f, x, 0f) : h < 120 ? (x, 1f, 0f) : h < 180 ? (0f, 1f, x)
                                        : h < 240 ? (0f, x, 1f) : h < 300 ? (x, 0f, 1f) : (1f, 0f, x);
            return Color.FromArgb(255, (int)(r * 255), (int)(g * 255), (int)(b * 255));
        }

        // undo everything when the script stops (Insert reload / game exit)
        void FunCleanup()
        {
            try
            {
                Ped me = Game.Player.Character;
                Game.TimeScale = 1f;
                me.IsVisible = true;
                me.CanRagdoll = true;
                Function.Call(Hash.SET_SEETHROUGH, false);
                Function.Call(Hash.SET_NIGHTVISION, false);
                Function.Call(Hash.SET_GRAVITY_LEVEL, 0);
                Function.Call(Hash.SET_RIOT_MODE_ENABLED, false);
                if (drunkWas)
                {
                    Function.Call(Hash.RESET_PED_MOVEMENT_CLIPSET, me.Handle, 1f);
                    Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, true);
                    Function.Call(Hash.CLEAR_TIMECYCLE_MODIFIER);
                }
                SetUnbreakable(unbreakableVeh, false);
                ClearRainedCars();
            }
            catch { }
        }
    }
}
