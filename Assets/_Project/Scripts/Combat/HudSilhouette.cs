using System.Collections.Generic;
using UnityEngine;

namespace CowMeat.Combat
{
    /// <summary>
    /// 2D HUD silhouette made from the real model, once (Revision06 HUD). The model is rendered by a temporary
    /// orthographic camera against a black and then a white background: pixels that are the same in both renders are the
    /// model (no special shader needed, works with any material). Each model pixel is assigned to the nearest projected
    /// bone segment (head / body / arms / legs), giving per-region masks plus an outline texture (silhouette edge +
    /// lighter lines between regions). All textures are built once and cached; drawing them is a few DrawTexture calls.
    /// </summary>
    public sealed class HudSilhouette
    {
        public Texture2D[] regions;    // white masks, one per region
        public Texture2D outline;      // white: silhouette edge (alpha 1) and region borders (alpha 0.55)
        public Texture2D full;         // white mask of the whole model
        public Rect uv;                // tight bounds of the model in the textures (0..1, y up)
        public Vector2[] anchors;      // region centroids (0..1, y up)
        public Vector2 Anchor(Vector2 p) => new Vector2((p.x - uv.x) / uv.width, (p.y - uv.y) / uv.height); // into the uv rect
        public float Aspect => uv.height > 0f ? uv.width * res / (uv.height * res) : 1f;
        public readonly int res;
        private Vector2 torsoUV;
        public Vector2 TorsoUV => torsoUV;

        private HudSilhouette(int res) { this.res = res; }

        public struct Segment
        {
            public int region;
            public Transform a, b;
            public Segment(int region, Transform a, Transform b) { this.region = region; this.a = a; this.b = b; }
        }

        /// <summary>
        /// Capture <paramref name="root"/> seen from <paramref name="viewDir"/> (direction from the model toward the
        /// camera). Pixels are split by the nearest of <paramref name="segments"/> (empty = one region).
        /// </summary>
        public static HudSilhouette Capture(GameObject root, Vector3 viewDir, int res, int regionCount, List<Segment> segments, Transform torso)
        {
            var rends = new List<Renderer>();
            foreach (var r in root.GetComponentsInChildren<Renderer>())
                if (r.enabled && r.gameObject.activeInHierarchy && (r is SkinnedMeshRenderer || r is MeshRenderer)) rends.Add(r);
            if (rends.Count == 0) return null;
            var b = rends[0].bounds;
            foreach (var r in rends) b.Encapsulate(r.bounds);

            const int Layer = 31; // temporary, nothing else is rendered by the capture camera
            var layers = new int[rends.Count];
            for (int i = 0; i < rends.Count; i++) { layers[i] = rends[i].gameObject.layer; rends[i].gameObject.layer = Layer; }

            var rt = RenderTexture.GetTemporary(res, res, 24, RenderTextureFormat.ARGB32);
            var go = new GameObject("HudSilhouetteCam") { hideFlags = HideFlags.HideAndDontSave };
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.aspect = 1f;
            var dir = viewDir.sqrMagnitude > 1e-4f ? viewDir.normalized : Vector3.forward;
            float extent = b.extents.magnitude;
            cam.transform.position = b.center + dir * (extent + 50f);
            cam.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);
            // fit the model's projected box
            float half = 0f;
            foreach (var c in Corners(b))
            {
                var lp = cam.transform.InverseTransformPoint(c);
                half = Mathf.Max(half, Mathf.Abs(lp.x), Mathf.Abs(lp.y));
            }
            cam.orthographicSize = half * 1.04f;
            cam.nearClipPlane = 1f;
            cam.farClipPlane = (extent + 50f) * 2f + 10f;
            cam.cullingMask = 1 << Layer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.targetTexture = rt;

            var black = Grab(cam, rt, Color.black, res);
            var whiteBg = Grab(cam, rt, Color.white, res);

            var set = new HudSilhouette(res);
            // projected segments (pixel space)
            var segA = new Vector2[segments.Count];
            var segB = new Vector2[segments.Count];
            for (int i = 0; i < segments.Count; i++)
            {
                segA[i] = Px(cam, segments[i].a ? segments[i].a.position : b.center, res);
                segB[i] = Px(cam, segments[i].b ? segments[i].b.position : b.center, res);
            }
            if (torso) { var tp = Px(cam, torso.position, res); set.torsoUV = new Vector2(tp.x / res, tp.y / res); }
            else set.torsoUV = new Vector2(0.5f, 0.55f);

            for (int i = 0; i < rends.Count; i++) if (rends[i]) rends[i].gameObject.layer = layers[i];
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(go);

            // mask + regions
            int n = res * res;
            var region = new int[n];
            int minX = res, minY = res, maxX = -1, maxY = -1;
            var sumX = new float[Mathf.Max(1, regionCount)];
            var sumY = new float[Mathf.Max(1, regionCount)];
            var cnt = new int[Mathf.Max(1, regionCount)];
            for (int y = 0; y < res; y++)
                for (int x = 0; x < res; x++)
                {
                    int i = y * res + x;
                    var c0 = black[i]; var c1 = whiteBg[i];
                    int diff = Mathf.Abs(c0.r - c1.r) + Mathf.Abs(c0.g - c1.g) + Mathf.Abs(c0.b - c1.b);
                    if (diff > 24) { region[i] = -1; continue; } // background shows through
                    int best = 0;
                    if (segments.Count > 0)
                    {
                        float bd = float.MaxValue;
                        var p = new Vector2(x, y);
                        for (int s = 0; s < segments.Count; s++)
                        {
                            float d = DistSeg(p, segA[s], segB[s]);
                            if (d < bd) { bd = d; best = segments[s].region; }
                        }
                    }
                    region[i] = best;
                    sumX[best] += x; sumY[best] += y; cnt[best]++;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            if (maxX < 0) return null;
            set.uv = new Rect(minX / (float)res, minY / (float)res, (maxX - minX + 1) / (float)res, (maxY - minY + 1) / (float)res);
            set.anchors = new Vector2[Mathf.Max(1, regionCount)];
            for (int r = 0; r < set.anchors.Length; r++)
                set.anchors[r] = cnt[r] > 0 ? new Vector2(sumX[r] / cnt[r] / res, sumY[r] / cnt[r] / res) : new Vector2(0.5f, 0.5f);

            set.regions = new Texture2D[Mathf.Max(1, regionCount)];
            var buf = new Color32[n];
            for (int r = 0; r < set.regions.Length; r++)
            {
                for (int i = 0; i < n; i++) buf[i] = region[i] == r ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                set.regions[r] = Tex(buf, res);
            }
            for (int i = 0; i < n; i++) buf[i] = region[i] >= 0 ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
            set.full = Tex(buf, res);
            // outline: silhouette edge (2 px per 256 of capture) and region borders (1 px per 256).
            // Revision21b: the edge width follows the capture size, so a 512 capture drawn smaller keeps the same look.
            int er = Mathf.Max(2, res / 128), brd = Mathf.Max(1, res / 256);
            for (int y = 0; y < res; y++)
                for (int x = 0; x < res; x++)
                {
                    int i = y * res + x;
                    byte a = 0;
                    if (region[i] >= 0)
                    {
                        bool edge = false, border = false;
                        for (int dy = -er; dy <= er && !edge; dy++)
                            for (int dx = -er; dx <= er; dx++)
                            {
                                int xx = x + dx, yy = y + dy, md = Mathf.Abs(dx) + Mathf.Abs(dy);
                                if (md > er) continue;
                                if (xx < 0 || yy < 0 || xx >= res || yy >= res || region[yy * res + xx] < 0) { edge = true; break; }
                                if (md <= brd && region[yy * res + xx] != region[i]) border = true;
                            }
                        a = edge ? (byte)255 : border ? (byte)140 : (byte)0;
                    }
                    buf[i] = new Color32(255, 255, 255, a);
                }
            set.outline = Tex(buf, res);
            return set;
        }

        private static Color32[] Grab(Camera cam, RenderTexture rt, Color bg, int res)
        {
            cam.backgroundColor = bg;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(res, res, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, res, res), 0, 0);
            t.Apply(false);
            RenderTexture.active = prev;
            var px = t.GetPixels32();
            Object.Destroy(t);
            return px;
        }

        private static Texture2D Tex(Color32[] px, int res)
        {
            // Revision21b: captured larger than it is drawn and mip-mapped (trilinear) - the hard 0/1 mask used to be
            // magnified with bilinear filtering, which smeared every edge of the kaiju / titan panels
            var t = new Texture2D(res, res, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 0, hideFlags = HideFlags.DontSave };
            t.SetPixels32(px);
            t.Apply(true, true); // no CPU copy kept
            return t;
        }

        private static Vector2 Px(Camera cam, Vector3 w, int res)
        {
            var v = cam.WorldToViewportPoint(w);
            return new Vector2(v.x * res, v.y * res);
        }

        private static float DistSeg(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float t = ab.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return Vector2.Distance(p, a + ab * t);
        }

        private static IEnumerable<Vector3> Corners(Bounds b)
        {
            for (int i = 0; i < 8; i++)
                yield return b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
        }

        /// <summary>Draw a texture of this set in <paramref name="r"/> (GUI space), cropped to the model bounds; v0..v1
        /// (0 = bottom, 1 = top of the model) limits the vertical span (HP fill).</summary>
        public void Draw(Rect r, Texture2D tex, Color c, float v0 = 0f, float v1 = 1f)
        {
            if (!tex || v1 <= v0) return;
            var o = GUI.color;
            GUI.color = c;
            var src = new Rect(uv.x, uv.y + uv.height * v0, uv.width, uv.height * (v1 - v0));
            var dst = new Rect(r.x, r.y + r.height * (1f - v1), r.width, r.height * (v1 - v0));
            GUI.DrawTextureWithTexCoords(dst, tex, src);
            GUI.color = o;
        }

        /// <summary>GUI position of a point given in texture uv (y up).</summary>
        public Vector2 ToGui(Rect r, Vector2 texUV)
        {
            var a = Anchor(texUV);
            return new Vector2(r.x + a.x * r.width, r.y + (1f - a.y) * r.height);
        }
    }
}
