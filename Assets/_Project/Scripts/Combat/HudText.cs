using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// Revision21b crisp HUD text (shared by the battle HUD and the weak-point markers).
    ///  - Font: Unity's built-in LegacyRuntime (Arial) is rasterised unhinted ("Smooth"), so 9-13 px labels turned to
    ///    grey mush. The HUD now asks the OS for Segoe UI (a screen font with real bold / semibold faces; falls back to
    ///    Arial, then to the built-in font). UseOsFont = false restores the built-in font.
    ///  - Placement: IMGUI centres / right-aligns a label inside its rect with fractional offsets, so glyphs landed on
    ///    half pixels (bilinear-smeared). <see cref="Draw"/> measures the string and places it top-left at a whole pixel.
    ///  - Size: a floor of 11 px on screen (12 px for 12 px+ labels) - at 1600x900 the 1080p canvas shrinks the HUD to
    ///    0.83x and 11 px captions used to come out at 9 px.
    ///  - Shadow: one 1 px drop shadow, lighter on small text (a dark copy on every word read as a double image).
    /// All calls expect GUI.matrix = identity and a rect in screen pixels.
    /// </summary>
    public static class HudText
    {
        public static bool UseOsFont = true;
        private static Font osFont;
        private static bool tried;
        private static readonly GUIContent Tmp = new GUIContent();

        /// <summary>The HUD font (null = Unity's default GUI font).</summary>
        public static Font Font
        {
            get
            {
                if (!UseOsFont) return null;
                if (!tried)
                {
                    tried = true;
                    try
                    {
                        var installed = Font.GetOSInstalledFontNames();
                        foreach (var want in new[] { "Segoe UI", "Arial" })
                            if (System.Array.IndexOf(installed, want) >= 0)
                            {
                                osFont = Font.CreateDynamicFontFromOSFont(want, 16);
                                if (osFont) { osFont.hideFlags = HideFlags.DontSave; break; }
                            }
                    }
                    catch (System.Exception e) { Debug.LogWarning("HUD font: " + e.Message); osFont = null; }
                }
                return osFont;
            }
        }

        /// <summary>Screen pixel size for a canvas font size at GUI scale <paramref name="s"/> (with the readability floor).</summary>
        public static int PixelSize(int canvasSize, float s)
        {
            int fs = canvasSize > 0 ? canvasSize : 13;
            int px = Mathf.RoundToInt(fs * s);
            int floor = Mathf.Min(fs, fs >= 12 ? 12 : 11);
            return Mathf.Max(7, Mathf.Max(px, floor));
        }

        /// <summary>
        /// Draws <paramref name="s"/> in the screen rect <paramref name="r"/> honouring the style's alignment, with the glyph
        /// origin on a whole pixel. <paramref name="shadowA"/> &lt;= 0 skips the shadow.
        /// </summary>
        public static void Draw(Rect r, string s, GUIStyle st, Color c, float shadowA, int shadowPx = 1)
        {
            if (string.IsNullOrEmpty(s)) return;
            var align = st.alignment;
            Tmp.text = s;
            var size = st.CalcSize(Tmp);
            int col = (int)align % 3, row = (int)align / 3;
            float x = r.x + (col == 1 ? (r.width - size.x) * 0.5f : col == 2 ? r.width - size.x : 0f);
            float y = r.y + (row == 1 ? (r.height - size.y) * 0.5f : row == 2 ? r.height - size.y : 0f);
            var dr = new Rect(Mathf.Round(x), Mathf.Round(y), Mathf.Ceil(size.x) + 2f, Mathf.Ceil(size.y));
            st.alignment = TextAnchor.UpperLeft;
            var o = st.normal.textColor;
            if (shadowA > 0f)
            {
                st.normal.textColor = new Color(0f, 0f, 0f, shadowA * c.a);
                GUI.Label(new Rect(dr.x + shadowPx, dr.y + shadowPx, dr.width, dr.height), Tmp, st);
            }
            st.normal.textColor = c;
            GUI.Label(dr, Tmp, st);
            st.normal.textColor = o;
            st.alignment = align;
        }

        /// <summary>Like <see cref="Draw"/> with a dark outline all round (big numbers over the silhouettes).</summary>
        public static void DrawOutlined(Rect r, string s, GUIStyle st, Color fg, Color outline, int px)
        {
            if (string.IsNullOrEmpty(s)) return;
            var align = st.alignment;
            Tmp.text = s;
            var size = st.CalcSize(Tmp);
            int col = (int)align % 3, row = (int)align / 3;
            float x = r.x + (col == 1 ? (r.width - size.x) * 0.5f : col == 2 ? r.width - size.x : 0f);
            float y = r.y + (row == 1 ? (r.height - size.y) * 0.5f : row == 2 ? r.height - size.y : 0f);
            var dr = new Rect(Mathf.Round(x), Mathf.Round(y), Mathf.Ceil(size.x) + 2f, Mathf.Ceil(size.y));
            st.alignment = TextAnchor.UpperLeft;
            var o = st.normal.textColor;
            st.normal.textColor = outline;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (dx != 0 || dy != 0) GUI.Label(new Rect(dr.x + dx * px, dr.y + dy * px, dr.width, dr.height), Tmp, st);
            st.normal.textColor = fg;
            GUI.Label(dr, Tmp, st);
            st.normal.textColor = o;
            st.alignment = align;
        }

        /// <summary>Shadow strength for a pixel size: light on small text, a little firmer on big numbers.</summary>
        public static float ShadowAlpha(int px) => px >= 30 ? 0.55f : px >= 18 ? 0.5f : 0.42f;
    }
}
