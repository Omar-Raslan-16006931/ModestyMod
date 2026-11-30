// Outfit Lineup: spawns one NPC type in a row, each wearing a different clothing combo,
// with a number above each one. Pick the covered number and save it as that type's outfit.
// Saved outfits are put on the SAME NPC in place (looks only, AI/mission untouched).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;

namespace ModestyMod
{
    public partial class Main
    {
        readonly List<(Ped ped, List<Piece> outfit)> lineup = new List<(Ped, List<Piece>)>();
        int lineupModelIndex, lineupPick;
        const int LineupMax = 12;

        List<string> LineupModels() =>
            cfg.RevealingFemale.Concat(cfg.RevealingMale).Concat(cfg.Strippers).Concat(cfg.CutsceneModels)
               .Distinct().ToList();

        string LineupModelName()
        {
            var list = LineupModels();
            if (list.Count == 0) return "-";
            lineupModelIndex = (lineupModelIndex % list.Count + list.Count) % list.Count;
            return list[lineupModelIndex];
        }

        void SpawnLineup()
        {
            ClearLineup();
            string name = LineupModelName();
            var model = new Model(Config.ParseModelKey(name));
            if (!model.IsValid) { Notify(name + " isn't in this game version"); return; }
            if (!model.Request(3000)) { Notify("Couldn't load " + name); return; }

            Ped me = Game.Player.Character;
            Vector3 fwd = me.ForwardVector, right = me.RightVector;
            Vector3 center = me.Position + fwd * 6f;

            // probe ped: read how many clothing options this type has
            Ped probe = World.CreatePed(model, center);
            if (probe == null || !probe.Exists()) { Notify("Spawn failed"); return; }
            int Count(int comp) => Function.Call<int>(Hash.GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS, probe.Handle, comp);
            int n3 = Math.Max(1, Count(3)), n4 = Math.Max(1, Count(4)), n8 = Math.Max(1, Count(8)), n11 = Math.Max(1, Count(11));
            probe.Delete();

            // every torso x legs combo first, then vary undershirt / top if there's room
            var combos = new List<List<Piece>>();
            for (int a = 0; a < n3 && combos.Count < LineupMax; a++)
                for (int b = 0; b < n4 && combos.Count < LineupMax; b++)
                    combos.Add(new List<Piece> { new Piece(3, a, 0), new Piece(4, b, 0) });
            for (int c = 1; c < n8 && combos.Count < LineupMax; c++)
                combos.Add(new List<Piece> { new Piece(3, 0, 0), new Piece(4, 0, 0), new Piece(8, c, 0) });
            for (int c = 1; c < n11 && combos.Count < LineupMax; c++)
                combos.Add(new List<Piece> { new Piece(3, 0, 0), new Piece(4, 0, 0), new Piece(11, c, 0) });

            float spacing = 1.1f, start = -(combos.Count - 1) * spacing / 2f;
            for (int i = 0; i < combos.Count; i++)
            {
                Vector3 pos = center + right * (start + i * spacing);
                Ped p = World.CreatePed(model, pos, me.Heading + 180f);
                if (p == null || !p.Exists()) continue;
                foreach (var piece in combos[i])
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, p.Handle, piece.Comp, piece.Drawable, piece.Texture, 0);
                p.BlockPermanentEvents = true;
                Function.Call(Hash.FREEZE_ENTITY_POSITION, p.Handle, true);
                Function.Call(Hash.TASK_STAND_STILL, p.Handle, -1);
                lineup.Add((p, combos[i]));
            }
            model.MarkAsNoLongerNeeded();
            lineupPick = 0;
            Notify($"Lineup: {lineup.Count} outfits for {name}. Pick the covered one in the menu.");
        }

        void ClearLineup()
        {
            foreach (var (p, _) in lineup) if (p != null && p.Exists()) p.Delete();
            lineup.Clear();
        }

        void SaveLineupPick()
        {
            if (lineup.Count == 0) { Notify("Spawn a lineup first"); return; }
            var (ped, outfit) = lineup[Math.Min(lineupPick, lineup.Count - 1)];
            if (ped == null || !ped.Exists()) { Notify("That NPC is gone, respawn the lineup"); return; }
            int h = ped.Model.Hash;
            cfg.Outfits[h] = outfit.OrderBy(p => p.Comp).ToList();
            try
            {
                Ini.Set(iniPath, "Outfits", HashKey(h), string.Join(", ", cfg.Outfits[h]));
                iniStamp = File.GetLastWriteTimeUtc(iniPath);
            }
            catch { }
            dressedHandles.Clear();
            Notify($"~g~Saved~w~ outfit #{lineupPick + 1} for {LineupModelName()}. Every one of them wears it now.");
        }

        // numbers above each lineup NPC (the picked one is highlighted)
        void LineupFrame()
        {
            if (lineup.Count == 0) return;
            for (int i = 0; i < lineup.Count; i++)
            {
                var p = lineup[i].ped;
                if (p == null || !p.Exists()) continue;
                PointF s = GTA.UI.Screen.WorldToScreen(p.Position + new Vector3(0f, 0f, 1.15f));
                if (s.X <= 0 && s.Y <= 0) continue; // off screen
                bool sel = i == lineupPick;
                new GTA.UI.TextElement("#" + (i + 1), s, sel ? 0.7f : 0.5f,
                    sel ? Color.FromArgb(255, 139, 156, 255) : Color.White,
                    GTA.UI.Font.ChaletComprimeCologne, GTA.UI.Alignment.Center, true, true).Draw();
            }
        }
    }
}
