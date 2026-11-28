using System;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        Texture2D shadowTex = null!, panelTex = null!, ringTex = null!, gradTex = null!,
                  artShadowTex = null!, artMaskTex = null!, trackTex = null!, knobTex = null!, whiteTex = null!,
                  circleTex = null!, iconPlay = null!, iconPause = null!, iconNext = null!, iconPrev = null!,
                  iconVolLow = null!, iconVolHigh = null!, iconMute = null!, volTrackTex = null!;

        // signed distance to a rounded rect, negative inside
        static float SD(float x, float y, float w, float h, float inset, float r)
        {
            float hx = w * 0.5f - inset, hy = h * 0.5f - inset;
            float qx = Mathf.Abs(x + 0.5f - w * 0.5f) - (hx - r);
            float qy = Mathf.Abs(y + 0.5f - h * 0.5f) - (hy - r);
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        static Texture2D MakeShape(int w, int h, float inset, float radius, float feather, float ring)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float d = SD(x, y, w, h, inset, radius);
                    float a;
                    if (feather > 0f)
                    {
                        float t = Mathf.Clamp01((d + feather) / (2f * feather));
                        a = 1f - t * t * (3f - 2f * t);
                    }
                    else if (ring > 0f)
                    {
                        float rd = Mathf.Abs(d + ring * 0.5f) - ring * 0.5f;
                        a = Mathf.Clamp01(0.5f - rd);
                    }
                    else a = Mathf.Clamp01(0.5f - d);
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(a * 255f + 0.5f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        static Texture2D MakeGradient(int w, int h, float radius)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = y / (float)(h - 1);
                for (int x = 0; x < w; x++)
                {
                    float nx = x / (float)(w - 1);
                    float cov = Mathf.Clamp01(0.5f - SD(x, y, w, h, 0f, radius));
                    float g = Mathf.Clamp01(1f - (nx * 0.85f + (1f - ny) * 0.60f));
                    g = Mathf.Pow(g, 1.7f);
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(cov * g * 255f + 0.5f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        static bool InTri(float px, float py, float ax, float ay, float bx, float by, float cx, float cy)
        {
            float d1 = (px - bx) * (ay - by) - (ax - bx) * (py - by);
            float d2 = (px - cx) * (by - cy) - (bx - cx) * (py - cy);
            float d3 = (px - ax) * (cy - ay) - (cx - ax) * (py - ay);
            bool neg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool pos = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(neg && pos);
        }

        static bool InBox(float u, float v, float x0, float x1, float y0, float y1)
        {
            return u >= x0 && u <= x1 && v >= y0 && v <= y1;
        }

        static bool ShapePlay(float u, float v) { return InTri(u, v, 0.30f, 0.16f, 0.30f, 0.84f, 0.82f, 0.50f); }
        static bool ShapePause(float u, float v) { return InBox(u, v, 0.26f, 0.43f, 0.18f, 0.82f) || InBox(u, v, 0.57f, 0.74f, 0.18f, 0.82f); }
        static bool ShapeNext(float u, float v) { return InTri(u, v, 0.14f, 0.20f, 0.14f, 0.80f, 0.66f, 0.50f) || InBox(u, v, 0.72f, 0.86f, 0.20f, 0.80f); }
        static bool ShapePrev(float u, float v) { return ShapeNext(1f - u, v); }

        static bool ShapeSpkBase(float u, float v)
        {
            return InBox(u, v, 0.10f, 0.30f, 0.38f, 0.62f)
                || InTri(u, v, 0.30f, 0.38f, 0.52f, 0.18f, 0.52f, 0.82f)
                || InTri(u, v, 0.30f, 0.38f, 0.52f, 0.82f, 0.30f, 0.62f);
        }

        static bool ShapeWave(float u, float v, float r0, float r1)
        {
            float dx = u - 0.50f, dy = v - 0.50f;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            return dx > 0.04f && Mathf.Abs(dy) <= dx && d >= r0 && d <= r1;
        }

        static bool ShapeVolLow(float u, float v) { return ShapeSpkBase(u, v) || ShapeWave(u, v, 0.24f, 0.31f); }
        static bool ShapeVolHigh(float u, float v) { return ShapeVolLow(u, v) || ShapeWave(u, v, 0.38f, 0.45f); }

        static bool ShapeMute(float u, float v)
        {
            if (ShapeSpkBase(u, v)) return true;
            float x = u - 0.74f, y = v - 0.50f;
            return Mathf.Abs(x) <= 0.17f && Mathf.Abs(y) <= 0.17f && (Mathf.Abs(x - y) <= 0.05f || Mathf.Abs(x + y) <= 0.05f);
        }

        static Texture2D MakeIcon(int size, Func<float, float, bool> inside)
        {
            const int n = 4;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int hit = 0;
                    for (int sy = 0; sy < n; sy++)
                    {
                        for (int sx = 0; sx < n; sx++)
                        {
                            float u = (x + (sx + 0.5f) / n) / size;
                            float v = (y + (sy + 0.5f) / n) / size;
                            if (inside(u, v)) hit++;
                        }
                    }
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(255 * hit / (n * n)));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        void BuildTextures()
        {
            int pw = (int)(Width * Ss), ph = (int)(Height * Ss);
            float cp = CornerPanel * Ss;

            panelTex = MakeShape(pw, ph, 0f, cp, 0f, 0f);
            ringTex = MakeShape(pw, ph, 0f, cp, 0f, 1.5f * Ss);
            gradTex = MakeGradient(pw, ph, cp);
            shadowTex = MakeShape((int)(Width + ShadowPad * 2f), (int)(Height + ShadowPad * 2f), ShadowPad, CornerPanel, 15f, 0f);

            int aw = (int)(ArtSize * Ss);
            float ca = CornerArt * Ss;
            artMaskTex = MakeShape(aw, aw, 0f, ca, 0f, 0f);
            artShadowTex = MakeShape((int)(ArtSize + ShadowPad * 2f), (int)(ArtSize + ShadowPad * 2f), ShadowPad, CornerArt, 12f, 0f);

            artCov = new byte[aw * aw];
            for (int y = 0; y < aw; y++)
                for (int x = 0; x < aw; x++)
                    artCov[y * aw + x] = (byte)(Mathf.Clamp01(0.5f - SD(x, y, aw, aw, 0f, ca)) * 255f + 0.5f);

            trackTex = MakeShape((int)(TrackW * Ss), 4 * Ss, 0f, 2f * Ss, 0f, 0f);
            knobTex = MakeShape(32, 32, 0f, 16f, 0f, 0f);
            circleTex = MakeShape(80, 80, 0f, 40f, 0f, 0f);

            iconPlay = MakeIcon(64, ShapePlay);
            iconPause = MakeIcon(64, ShapePause);
            iconNext = MakeIcon(64, ShapeNext);
            iconPrev = MakeIcon(64, ShapePrev);
            iconVolLow = MakeIcon(64, ShapeVolLow);
            iconVolHigh = MakeIcon(64, ShapeVolHigh);
            iconMute = MakeIcon(64, ShapeMute);
            volTrackTex = MakeShape((int)(VolW * Ss), 4 * Ss, 0f, 2f * Ss, 0f, 0f);

            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }
    }
}
