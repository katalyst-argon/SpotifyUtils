using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        string? lastCoverName;
        string? pendingCover;
        int coverFails;
        float nextCoverTry;
        Texture2D? coverTex;
        Texture2D? logo;

        class BakeJob
        {
            public int Gen;
            public Color32[]? Pixels;
            public float Ar, Ag, Ab, Aw;
            public volatile bool Done;
        }

        BakeJob? bakeJob;
        int bakeGen;
        string bakeName = "";
        byte[] artCov = null!;

        void ClearCover()
        {
            bakeGen++;
            bakeJob = null;
            if (coverTex != null) Destroy(coverTex);
            coverTex = null;
            accentTarget = srcColor;
        }

        bool TryLoadCover(string name)
        {
            if (string.IsNullOrEmpty(name)) { ClearCover(); return true; }
            try
            {
                string path = Path.Combine(dataDir, name);
                if (!File.Exists(path)) { Logger.LogWarning("Cover file missing: " + path); return false; }

                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bytes = new byte[fs.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = fs.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                if (bytes.Length == 0) return false;

                var raw = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!raw.LoadImage(bytes))
                {
                    string head = BitConverter.ToString(bytes, 0, Mathf.Min(8, bytes.Length));
                    Logger.LogWarning("Unity could not decode cover image (" + bytes.Length + " bytes, starts with " + head + ")");
                    Destroy(raw);
                    return false;
                }
                Color32[] src = raw.GetPixels32();
                int sw = raw.width, sh = raw.height;
                Destroy(raw);

                var job = new BakeJob { Gen = ++bakeGen };
                bakeJob = job;
                bakeName = name;
                byte[] cov = artCov;
                // crop + downscale off the main thread, it hitched on every song change
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { job.Pixels = BakeCoverPixels(src, sw, sh, cov, job); }
                    catch { job.Pixels = null; }
                    job.Done = true;
                });
                return true;
            }
            catch (Exception e)
            {
                Logger.LogWarning("Cover load failed: " + e.Message);
                return false;
            }
        }

        void FinishCover()
        {
            BakeJob job = bakeJob!;
            bakeJob = null;
            if (job.Gen != bakeGen || job.Pixels == null) return;

            int size = (int)(ArtSize * Ss);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(job.Pixels);
            tex.Apply(false, true);

            Color accentOut = srcColor;
            if (job.Aw > 0f)
            {
                float h, s, v;
                Color.RGBToHSV(new Color(job.Ar / job.Aw, job.Ag / job.Aw, job.Ab / job.Aw), out h, out s, out v);
                if (s > 0.15f) { s = Mathf.Clamp(s * 1.15f, 0.55f, 0.90f); v = Mathf.Clamp(v, 0.65f, 1f); }
                else v = 0.85f;
                accentOut = Color.HSVToRGB(h, s, v);
            }

            if (coverTex != null) Destroy(coverTex);
            coverTex = tex;
            accentTarget = accentOut;
            coverFade = 0f;
            Logger.LogInfo("Cover loaded: " + bakeName);
        }

        static Color32[] BakeCoverPixels(Color32[] sp, int sw, int sh, byte[] cov, BakeJob job)
        {
            int size = (int)(ArtSize * Ss);
            int side = Mathf.Min(sw, sh);
            int ox = (sw - side) / 2, oy = (sh - side) / 2;
            float step = side / (float)size;

            var px = new Color32[size * size];
            float ar = 0f, ag = 0f, ab = 0f, aw = 0f;

            for (int y = 0; y < size; y++)
            {
                int sy0 = oy + (int)(y * step);
                int sy1 = Mathf.Max(sy0 + 1, oy + (int)((y + 1) * step));
                for (int x = 0; x < size; x++)
                {
                    int sx0 = ox + (int)(x * step);
                    int sx1 = Mathf.Max(sx0 + 1, ox + (int)((x + 1) * step));

                    int r = 0, g = 0, b = 0, n = 0;
                    for (int yy = sy0; yy < sy1 && yy < sh; yy++)
                    {
                        int row = yy * sw;
                        for (int xx = sx0; xx < sx1 && xx < sw; xx++)
                        {
                            Color32 c = sp[row + xx];
                            r += c.r; g += c.g; b += c.b; n++;
                        }
                    }
                    if (n == 0) n = 1;
                    byte rr = (byte)(r / n), gg = (byte)(g / n), bb = (byte)(b / n);
                    byte a = cov[y * size + x];
                    px[y * size + x] = new Color32(rr, gg, bb, a);

                    if (((x | y) & 3) == 0 && a > 252)
                    {
                        float fr = rr / 255f, fg = gg / 255f, fb = bb / 255f;
                        float mx = Mathf.Max(fr, Mathf.Max(fg, fb)), mn = Mathf.Min(fr, Mathf.Min(fg, fb));
                        float sat = mx > 0f ? (mx - mn) / mx : 0f;
                        float w = sat * mx + 0.02f;
                        ar += fr * w; ag += fg * w; ab += fb * w; aw += w;
                    }
                }
            }
            job.Ar = ar; job.Ag = ag; job.Ab = ab; job.Aw = aw;
            return px;
        }
    }
}
