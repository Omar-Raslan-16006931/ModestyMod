// Native-only screen drawing (text + boxes), on a 1280x720 canvas like GTA.UI.
// GTA.UI.TextElement can throw "Collection was modified" inside SHVDN Enhanced,
// which aborts the whole script (F8/F11 stop working), so we never use it.

using System;
using System.Drawing;
using GTA.Native;

namespace ModestyMod
{
    enum Align { Left, Center, Right }

    static class Draw
    {
        const float W = 1280f, H = 720f;

        public static void Box(float x, float y, float w, float h, Color c)
        {
            Function.Call(Hash.DRAW_RECT, (x + w / 2f) / W, (y + h / 2f) / H, w / W, h / H,
                (int)c.R, (int)c.G, (int)c.B, (int)c.A, false);
        }

        public static void Text(string s, float x, float y, float scale, Color c,
                                GTA.UI.Font font = GTA.UI.Font.ChaletLondon, Align align = Align.Left, bool shadow = false)
        {
            if (string.IsNullOrEmpty(s)) return;
            Function.Call(Hash.SET_TEXT_FONT, (int)font);
            Function.Call(Hash.SET_TEXT_SCALE, scale, scale);
            Function.Call(Hash.SET_TEXT_COLOUR, (int)c.R, (int)c.G, (int)c.B, (int)c.A);
            if (shadow)
            {
                Function.Call(Hash.SET_TEXT_DROP_SHADOW);
                Function.Call(Hash.SET_TEXT_OUTLINE);
            }
            switch (align)
            {
                case Align.Center: Function.Call(Hash.SET_TEXT_CENTRE, true); break;
                case Align.Right:
                    Function.Call(Hash.SET_TEXT_JUSTIFICATION, 2);
                    Function.Call(Hash.SET_TEXT_WRAP, 0f, x / W);
                    break;
            }
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            for (int i = 0; i < s.Length; i += 90) // natives cap each piece at ~99 chars
                Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, s.Substring(i, Math.Min(90, s.Length - i)));
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, align == Align.Right ? 0f : x / W, y / H, 0);
        }
    }
}
