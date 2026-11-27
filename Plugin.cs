using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.XR;

namespace SpotifyNowPlaying
{
    [BepInPlugin("com.Katalyst.SpotifyNowPlaying", "Spotify Now Playing", "1.4.9")]
    internal class Plugin : BaseUnityPlugin
    {
        // ---- layout (in "points"; multiplied by the Scale config) ----
        const float Width = 392f;
        const float Height = 142f;
        const float Margin = 18f;
        const float Pad = 12f;
        const float ArtSize = 108f;
        const float ArtY = (Height - ArtSize) * 0.5f;
        const float CornerPanel = 22f;
        const float CornerArt = 14f;
        const float ShadowPad = 18f;
        const float ScrollSpeed = 35f;   // px / second
        const float ScrollGap = 40f;     // gap between looped copies
        const float ScrollPause = 1.5f;  // pause at the start of each loop

        // text column / controls (all relative to the panel's top-left)
        const float TextX = Pad + ArtSize + 14f;
        const float TextW = Width - Pad - TextX;
        const float TrackW = TextW;                    // width of the progress bar
        const float BarY = 118f;
        const float BtnCenterY = 91f;
        const float BtnCenterX = TextX + TextW * 0.5f;
        const float BtnGap = 56f;                      // distance from play to prev/next

        // Procedural textures are generated at 2x so the rounded edges stay crisp.
        const int Ss = 2;

        static readonly Rect PlayRect = new Rect(BtnCenterX - 19f, BtnCenterY - 19f, 38f, 38f);
        static readonly Rect PrevRect = new Rect(BtnCenterX - BtnGap - 16f, BtnCenterY - 16f, 32f, 32f);
        static readonly Rect NextRect = new Rect(BtnCenterX + BtnGap - 16f, BtnCenterY - 16f, 32f, 32f);
        static readonly Rect BarHit = new Rect(TextX - 6f, BarY - 8f, TrackW + 12f, 16f);

        static readonly Color SpotifyGreen = new Color32(0x1D, 0xB9, 0x54, 255);
        static readonly Color BodyColor = new Color(0.070f, 0.075f, 0.088f, 0.96f);

        enum Btn { None, Prev, Play, Next }

        ConfigEntry<float> cfgScale = null!;
        ConfigEntry<float> cfgLogo = null!;
        ConfigEntry<float> cfgPosX = null!;
        ConfigEntry<float> cfgPosY = null!;
        ConfigEntry<float> cfgVrWidth = null!;
        ConfigEntry<float> cfgVrHeight = null!;
        ConfigEntry<bool> cfgDesktop = null!;
        ConfigEntry<bool> cfgDesktopInVr = null!;
        ConfigEntry<float> cfgVolume = null!;

        string dataDir = "";
        string jsonPath = "";
        Process? helper;

        // click sound
        AudioSource? audioSrc;
        AudioClip? clickClip;

        // desktop IMGUI lives on a separate component so it can be switched off completely (no OnGUI calls at all)
        class GuiProxy : MonoBehaviour
        {
            public Plugin Owner = null!;
            void OnGUI() { Owner.DoGui(); }
        }
        GuiProxy? guiProxy;

        // ---- state ----
        string title = "", artist = "", album = "";
        bool playing, hasSession;
        float posSec, durSec;
        string posStr = "0:00", durStr = "0:00";
        int lastPosShown = -1;
        long lastJsonStamp = -1;
        float nextPoll;

        // interaction
        Vector2 panelPx = new Vector2(-1f, -1f);   // panel position in screen pixels; negative = default corner
        bool dragging;
        Vector2 dragOffset;
        bool seeking;
        float seekFrac;
        Btn pressedBtn = Btn.None;
        Vector2 mouseLocal = new Vector2(-9999f, -9999f);   // mouse, relative to the panel (points)
        float holdPosUntil, holdPlayUntil;
        int cmdSeq;

        // cover loading
        string? lastCoverName;
        string? pendingCover;
        int coverFails;
        float nextCoverTry;
        Texture2D? coverTex;
        Texture2D? logo;

        // procedural textures
        Texture2D shadowTex = null!, panelTex = null!, ringTex = null!, gradTex = null!,
                  artShadowTex = null!, artMaskTex = null!, trackTex = null!, knobTex = null!, whiteTex = null!,
                  circleTex = null!, iconPlay = null!, iconPause = null!, iconNext = null!, iconPrev = null!;

        // animation
        Color accent = SpotifyGreen, accentTarget = SpotifyGreen;
        float appear;      // 0 -> 1 on startup
        float coverFade;   // 0 -> 1 when a new cover arrives
        float playT;       // 0 paused -> 1 playing (smoothed)
        float ga = 1f;     // global alpha for the current draw

        // styles
        GUIStyle titleStyle = null!, artistStyle = null!, albumStyle = null!, fallbackStyle = null!, hintStyle = null!, timeStyle = null!, timeRightStyle = null!;
        bool stylesBuilt;

        class Marquee
        {
            public string Text = "";
            public float Width;
            public float T;
        }
        readonly Marquee titleM = new Marquee(), artistM = new Marquee(), albumM = new Marquee();

        [Serializable]
        class NowPlaying
        {
            public bool hasSession;
            public bool playing;
            public string? title;
            public string? artist;
            public string? album;
            public string? cover;   // file name of the current thumbnail, "" if none yet
            public int posMs;
            public int durMs;
        }

        // =====================================================================
        //  setup
        // =====================================================================

        void Awake()
        {
            cfgScale = Config.Bind("Display", "Scale", 1f, "Size multiplier for the overlay (0.5 - 3). Raise this on 1440p / 4K screens.");
            cfgLogo = Config.Bind("Display", "LogoSize", 30f, "Size of the Spotify logo in the top-right corner, in points before Scale (12 - 64). The old size was 20.");
            cfgPosX = Config.Bind("Position", "X", -1f, "Panel X position in screen pixels. -1 = default corner. Drag the panel with the mouse to change it; right-click the panel to reset it.");
            cfgPosY = Config.Bind("Position", "Y", -1f, "Panel Y position in screen pixels. -1 = default corner.");
            panelPx = new Vector2(cfgPosX.Value, cfgPosY.Value);
            cfgDesktop = Config.Bind("Display", "DesktopOverlay", true, "Show the flat overlay on your monitor. Set to false if you only want the VR panel.");
            cfgVrWidth = Config.Bind("VR", "PanelWidth", 0.42f, "Width of the VR panel in metres (0.2 - 1.0).");
            cfgVrHeight = Config.Bind("VR", "HeightAboveHand", 0.22f, "How far above your left hand the VR panel floats, in metres.");
            cfgDesktopInVr = Config.Bind("Performance", "DesktopOverlayInVr", false, "Also draw the flat desktop overlay while a VR headset is active. Off by default because IMGUI costs frame time and you can't see it in the headset.");
            cfgVolume = Config.Bind("Sound", "ClickVolume", 0.8f, "Volume of the button click sound (0 = off, 1 = full).");

            dataDir = Path.Combine(Path.GetTempPath(), "SpotifyNowPlaying");
            Directory.CreateDirectory(dataDir);
            jsonPath = Path.Combine(dataDir, "nowplaying.json");
            try { if (File.Exists(jsonPath)) File.Delete(jsonPath); } catch { }   // never show a stale track
            try { foreach (string f in Directory.GetFiles(dataDir, "cmd_*.txt")) File.Delete(f); } catch { }

            BuildTextures();

            // the logo and helper script are embedded in the DLL, so only one file needs to be in plugins
            byte[]? logoBytes = ReadResource("spotify_logo.png");
            if (logoBytes != null)
            {
                logo = new Texture2D(2, 2, TextureFormat.RGBA32, true);   // mipmaps -> smooth when drawn small
                logo.LoadImage(logoBytes);
                logo.wrapMode = TextureWrapMode.Clamp;
                logo.filterMode = FilterMode.Trilinear;
            }

            SetupSound();
            guiProxy = gameObject.AddComponent<GuiProxy>();
            guiProxy.Owner = this;

            StartHelper();
        }

        // ---- click sound (embedded 16-bit PCM wav -> AudioClip, no file or decoder needed) ----
        void SetupSound()
        {
            try
            {
                byte[]? wav = ReadResource("Wii_button_sound.wav");
                if (wav == null) return;
                clickClip = LoadWav(wav, "SNP_click");
                if (clickClip == null) { Logger.LogWarning("Click sound could not be decoded"); return; }

                audioSrc = gameObject.AddComponent<AudioSource>();
                audioSrc.playOnAwake = false;
                audioSrc.spatialBlend = 0f;          // plain 2D, same loudness wherever your hand is
                audioSrc.ignoreListenerPause = true;
                audioSrc.priority = 0;
            }
            catch (Exception e) { Logger.LogWarning("Sound setup failed: " + e.Message); }
        }

        static AudioClip? LoadWav(byte[] b, string name)
        {
            if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return null;
            int pos = 12, channels = 0, rate = 0, bits = 0, dataStart = -1, dataLen = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                int body = pos + 8;
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(b, body + 2);
                    rate = BitConverter.ToInt32(b, body + 4);
                    bits = BitConverter.ToInt16(b, body + 14);
                }
                else if (id == "data")
                {
                    dataStart = body;
                    dataLen = Mathf.Min(size < 0 ? int.MaxValue : size, b.Length - body);
                    break;
                }
                if (size < 0) break;
                pos = body + size + (size & 1);
            }
            if (bits != 16 || channels < 1 || rate <= 0 || dataStart < 0) return null;
            int frames = dataLen / 2 / channels;
            if (frames <= 0) return null;
            var f = new float[frames * channels];
            for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(b, dataStart + i * 2) / 32768f;
            AudioClip clip = AudioClip.Create(name, frames, channels, rate, false);
            clip.SetData(f, 0);
            return clip;
        }

        void PlayClick()
        {
            float v = Mathf.Clamp01(cfgVolume.Value);
            if (clickClip == null || audioSrc == null || v <= 0f) return;
            audioSrc.PlayOneShot(clickClip, v);
        }

        byte[]? ReadResource(string name)
        {
            using (Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null)
                {
                    Logger.LogError("Missing embedded resource: " + name);
                    return null;
                }
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        // Extracts the helper script and runs it hidden. It reads Windows' media session
        // (what the volume flyout uses), writes nowplaying.json + cover_N.img, and runs our commands.
        void StartHelper()
        {
            try
            {
                byte[]? script = ReadResource("SpotifyHelper.ps1");
                if (script == null) return;

                string scriptPath = Path.Combine(dataDir, "SpotifyHelper.ps1");
                File.WriteAllBytes(scriptPath, script);

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath +
                                "\" -OutDir \"" + dataDir + "\" -ParentPid " + Process.GetCurrentProcess().Id,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                helper = Process.Start(psi);
            }
            catch (Exception e)
            {
                Logger.LogError("Could not start helper: " + e);
            }
        }

        void OnDestroy()
        {
            KillHelper();
            if (vrRoot != null) Destroy(vrRoot.gameObject);
            if (clickClip != null) Destroy(clickClip);
        }
        void OnApplicationQuit() { KillHelper(); }

        void KillHelper()
        {
            try { if (helper != null && !helper.HasExited) helper.Kill(); } catch { }
        }

        // Drops a command file for the helper: toggle / next / prev / seek:<ms>
        void SendCommand(string cmd)
        {
            try
            {
                string name = "cmd_" + DateTime.UtcNow.Ticks + "_" + (cmdSeq++).ToString("D6") + ".txt";
                string tmp = Path.Combine(dataDir, "tmp_" + name);
                File.WriteAllText(tmp, cmd);
                File.Move(tmp, Path.Combine(dataDir, name));   // atomic, so the helper never reads half a file
            }
            catch (Exception e)
            {
                Logger.LogWarning("Could not send command '" + cmd + "': " + e.Message);
            }
        }

        // =====================================================================
        //  procedural textures (IMGUI has no rounded corners / icons of its own)
        // =====================================================================

        // Signed distance from a pixel to a rounded rect (negative = inside).
        static float SD(float x, float y, float w, float h, float inset, float r)
        {
            float hx = w * 0.5f - inset, hy = h * 0.5f - inset;
            float qx = Mathf.Abs(x + 0.5f - w * 0.5f) - (hx - r);
            float qy = Mathf.Abs(y + 0.5f - h * 0.5f) - (hy - r);
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        // White rounded rect, anti-aliased. feather > 0 -> soft shadow, ring > 0 -> outline only.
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

        // Full-panel soft light (top-left -> bottom-right), clipped to the rounded rect. Tinted by the accent at draw time.
        static Texture2D MakeGradient(int w, int h, float radius)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = y / (float)(h - 1);   // 1 = top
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

        // White icon, 4x4 supersampled so the edges are smooth.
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
            // Every texture is generated at its exact on-screen size (x2 for crispness) and drawn with
            // plain GUI.DrawTexture - no 9-slicing, so nothing can get stretched or misaligned.
            int pw = (int)(Width * Ss), ph = (int)(Height * Ss);
            float cp = CornerPanel * Ss;

            panelTex = MakeShape(pw, ph, 0f, cp, 0f, 0f);
            ringTex = MakeShape(pw, ph, 0f, cp, 0f, 1.5f * Ss);
            gradTex = MakeGradient(pw, ph, cp);
            // soft shadows are blurry by nature, so they're built at 1x (4x fewer pixels to generate)
            shadowTex = MakeShape((int)(Width + ShadowPad * 2f), (int)(Height + ShadowPad * 2f), ShadowPad, CornerPanel, 15f, 0f);

            int aw = (int)(ArtSize * Ss);
            float ca = CornerArt * Ss;
            artMaskTex = MakeShape(aw, aw, 0f, ca, 0f, 0f);
            artShadowTex = MakeShape((int)(ArtSize + ShadowPad * 2f), (int)(ArtSize + ShadowPad * 2f), ShadowPad, CornerArt, 12f, 0f);

            // rounded-corner coverage for the cover art, computed once instead of for every new track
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

            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
        }

        // =====================================================================
        //  data polling
        // =====================================================================

        void Update()
        {
            float dt = Time.unscaledDeltaTime;

            if (Time.unscaledTime >= nextPoll)
            {
                nextPoll = Time.unscaledTime + 0.25f;
                Poll();
            }

            // cover loading is retried on a timer (~6 s), not per frame
            if (pendingCover != null && Time.unscaledTime >= nextCoverTry)
            {
                if (TryLoadCover(pendingCover)) pendingCover = null;
                else
                {
                    nextCoverTry = Time.unscaledTime + 0.3f;
                    if (++coverFails >= 20)
                    {
                        Logger.LogWarning("Giving up loading cover '" + pendingCover + "'");
                        pendingCover = null;
                    }
                }
            }

            // a finished background bake becomes the new cover
            if (bakeJob != null && bakeJob.Done) FinishCover();

            // IMGUI is only alive when the desktop overlay is actually wanted
            if (guiProxy != null)
            {
                bool wantGui = cfgDesktop.Value && (!XRSettings.isDeviceActive || cfgDesktopInVr.Value);
                if (guiProxy.enabled != wantGui) guiProxy.enabled = wantGui;
            }

            // animations
            appear = Mathf.MoveTowards(appear, 1f, dt / 0.6f);
            coverFade = Mathf.MoveTowards(coverFade, 1f, dt * 3f);
            playT = Mathf.MoveTowards(playT, (playing && hasSession) ? 1f : 0f, dt * 4f);
            accent = Color.Lerp(accent, accentTarget, 1f - Mathf.Exp(-5f * dt));

            // progress is advanced locally between helper updates
            if (playing && durSec > 0f) posSec = Mathf.Min(posSec + dt, durSec);
            int ps = (int)posSec;
            if (ps != lastPosShown) { lastPosShown = ps; posStr = Fmt(posSec); }
        }

        int seekStrSec = -1;
        string seekStrVal = "0:00";
        string SeekStr(float sec)
        {
            int s = (int)sec;
            if (s != seekStrSec) { seekStrSec = s; seekStrVal = Fmt(sec); }
            return seekStrVal;
        }

        static string Fmt(float sec)
        {
            int s = Mathf.Max(0, (int)sec);
            return (s / 60) + ":" + (s % 60).ToString("00");
        }

        void Poll()
        {
            try
            {
                if (!File.Exists(jsonPath)) return;

                // the helper only rewrites the file when something changed, so skip unchanged files
                long stamp = File.GetLastWriteTimeUtc(jsonPath).Ticks;
                if (stamp == lastJsonStamp) return;

                string json;
                using (var fs = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    json = sr.ReadToEnd();
                if (string.IsNullOrEmpty(json)) return;

                var np = JsonUtility.FromJson<NowPlaying>(json);
                if (np == null) return;
                lastJsonStamp = stamp;

                string nt = np.title ?? "", na = np.artist ?? "", nal = np.album ?? "";
                bool trackChanged = nt != title || na != artist || nal != album;
                float newPos = np.posMs / 1000f;

                // keep our own smooth clock unless the track changed, we paused, or the user seeked;
                // right after our own seek we ignore the helper's (still old) position for a moment
                bool holdPos = Time.unscaledTime < holdPosUntil && !trackChanged;
                if (trackChanged || (!holdPos && (!np.playing || Mathf.Abs(newPos - posSec) > 1.2f))) posSec = newPos;
                if (trackChanged) seeking = false;

                float newDur = np.durMs / 1000f;
                if (!Mathf.Approximately(newDur, durSec)) { durSec = newDur; durStr = Fmt(durSec); }

                hasSession = np.hasSession;
                if (Time.unscaledTime >= holdPlayUntil) playing = np.playing;   // after a button press, trust our own guess briefly
                title = nt;
                artist = na;
                album = nal;

                string cn = np.cover ?? "";
                if (cn != lastCoverName)
                {
                    Logger.LogInfo("Cover file changed: '" + cn + "' (track: " + nt + ")");
                    lastCoverName = cn;
                    pendingCover = cn;
                    coverFails = 0;
                    nextCoverTry = 0f;
                }
            }
            catch { /* file mid-write, try again next poll */ }
        }

        // =====================================================================
        //  cover art: decode -> crop/downscale -> round the corners -> pick an accent colour
        // =====================================================================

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
        byte[] artCov = null!;   // rounded-corner coverage of the cover art, 0-255

        void ClearCover()
        {
            bakeGen++;
            bakeJob = null;
            if (coverTex != null) Destroy(coverTex);
            coverTex = null;
            accentTarget = SpotifyGreen;
        }

        // Main thread does only the cheap part (read file + Unity decode). The crop / downscale / box filter
        // (the part that used to cause a hitch on every song change) runs on a worker thread.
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
            if (job.Gen != bakeGen || job.Pixels == null) return;   // superseded by a newer track, or failed

            int size = (int)(ArtSize * Ss);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.SetPixels32(job.Pixels);
            tex.Apply(false, true);

            Color accentOut = SpotifyGreen;
            if (job.Aw > 0f)
            {
                float h, s, v;
                Color.RGBToHSV(new Color(job.Ar / job.Aw, job.Ag / job.Aw, job.Ab / job.Aw), out h, out s, out v);
                if (s > 0.15f) { s = Mathf.Clamp(s * 1.15f, 0.55f, 0.90f); v = Mathf.Clamp(v, 0.65f, 1f); }
                else v = 0.85f;   // greyscale artwork -> soft white accent
                accentOut = Color.HSVToRGB(h, s, v);
            }

            if (coverTex != null) Destroy(coverTex);
            coverTex = tex;
            accentTarget = accentOut;
            coverFade = 0f;
            Logger.LogInfo("Cover loaded: " + bakeName);
        }

        // Pure math on plain arrays - safe off the main thread (no Unity object access).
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

                    // every 4th inner pixel feeds the accent colour, weighted towards vivid pixels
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

        // =====================================================================
        //  input: drag the panel, click buttons, click/drag the progress bar
        // =====================================================================

        // Panel position in GUI points (position in pixels / scale), kept on screen.
        Vector2 PanelPoints(float s)
        {
            Vector2 px = panelPx;
            if (px.x < 0f || px.y < 0f) px = new Vector2(Margin * s, Margin * s);   // default: top-left corner
            Vector2 p = px / s;
            p.x = Mathf.Clamp(p.x, 0f, Mathf.Max(0f, Screen.width / s - Width));
            p.y = Mathf.Clamp(p.y, 0f, Mathf.Max(0f, Screen.height / s - Height));
            return p;
        }

        void SetPanelPoints(Vector2 p, float s)
        {
            p.x = Mathf.Clamp(p.x, 0f, Mathf.Max(0f, Screen.width / s - Width));
            p.y = Mathf.Clamp(p.y, 0f, Mathf.Max(0f, Screen.height / s - Height));
            panelPx = p * s;
        }

        void SavePosition()
        {
            cfgPosX.Value = panelPx.x;
            cfgPosY.Value = panelPx.y;
        }

        static float SeekAt(float localX)
        {
            return Mathf.Clamp01((localX - TextX) / TrackW);
        }

        static Rect RectOf(Btn b)
        {
            return b == Btn.Prev ? PrevRect : b == Btn.Next ? NextRect : PlayRect;
        }

        void CommitSeek()
        {
            seeking = false;
            SeekTo(seekFrac);
        }

        void SeekTo(float frac)
        {
            if (durSec <= 0.5f) return;
            float target = Mathf.Clamp01(frac) * durSec;
            SendCommand("seek:" + (int)(target * 1000f));
            posSec = target;
            lastPosShown = -1;
            holdPosUntil = Time.unscaledTime + 1.5f;
        }

        void FireButton(Btn b)
        {
            PlayClick();
            switch (b)
            {
                case Btn.Prev:
                    SendCommand("prev");   // like Spotify: restarts the song if you're more than a few seconds in
                    break;
                case Btn.Next:
                    SendCommand("next");
                    break;
                case Btn.Play:
                    SendCommand("toggle");
                    playing = !playing;    // show the change right away; the helper confirms a moment later
                    holdPlayUntil = Time.unscaledTime + 1.0f;
                    break;
            }
        }

        void HandleInput(Event ev, float s)
        {
            Vector2 pp = PanelPoints(s);
            Vector2 m = ev.mousePosition / s;   // mouse in GUI points
            Vector2 lm = m - pp;                // ... relative to the panel
            bool inBox = new Rect(0f, 0f, Width, Height).Contains(lm);
            bool active = hasSession && !string.IsNullOrEmpty(title);

            if (ev.type == EventType.MouseDown && inBox && appear > 0.95f)
            {
                if (ev.button == 1)   // right-click: back to the default corner
                {
                    panelPx = new Vector2(-1f, -1f);
                    SavePosition();
                    ev.Use();
                    return;
                }
                if (ev.button != 0) return;

                if (active)
                {
                    if (durSec > 0.5f && BarHit.Contains(lm)) { seeking = true; seekFrac = SeekAt(lm.x); ev.Use(); return; }
                    if (PlayRect.Contains(lm)) { pressedBtn = Btn.Play; ev.Use(); return; }
                    if (PrevRect.Contains(lm)) { pressedBtn = Btn.Prev; ev.Use(); return; }
                    if (NextRect.Contains(lm)) { pressedBtn = Btn.Next; ev.Use(); return; }
                }

                // anywhere else on the panel: grab it
                dragging = true;
                dragOffset = lm;
                ev.Use();
                return;
            }

            if (ev.type == EventType.MouseDrag)
            {
                if (seeking) { seekFrac = SeekAt(lm.x); ev.Use(); }
                else if (dragging) { SetPanelPoints(m - dragOffset, s); ev.Use(); }
                return;
            }

            // rawType also reports a release that happened outside the game window
            if (ev.rawType == EventType.MouseUp && ev.button == 0)
            {
                if (seeking) CommitSeek();
                else if (dragging) { dragging = false; SavePosition(); }
                else if (pressedBtn != Btn.None)
                {
                    if (RectOf(pressedBtn).Contains(lm)) FireButton(pressedBtn);
                    pressedBtn = Btn.None;
                }
                if (ev.type == EventType.MouseUp) ev.Use();
            }
        }


        // =====================================================================
        //  VR: click the LEFT STICK -> the panel grows above your left hand.
        //  Poke it with your right hand: buttons, and the bar to seek.
        //  (IMGUI can't draw in VR, so this is built from world-space quads + TextMeshPro text.)
        // =====================================================================

        class VrQuad { public GameObject Go = null!; public Material Mat = null!; public Transform T = null!; public Vector3 Pos, Scale; public Color Col; public Texture? Tex; public bool Init; }
        class VrText { public GameObject Go = null!; public TextMeshPro Tmp = null!; public string Text = ""; public float Pts; public Color Col; public TextAlignmentOptions Align; public Vector2 Size; public Vector3 Pos; public bool Init; }

        bool vrBuilt, vrFailed, vrVisible, vrWasClick, vrWasTouch, vrSeeking, vrSnap = true, vrErrLogged;
        float vrT, vrSeekFrac, vrCooldown, vrUnitsPerFont = 0.1f;
        Btn vrHover = Btn.None;
        Transform? vrRoot, vrContent;
        Shader? vrShader;
        Mesh? quadMesh;

        VrQuad qShadow = null!, qBody = null!, qGrad = null!, qRing = null!, qArtShadow = null!, qArtMask = null!, qArtLogo = null!,
               qCover = null!, qLogo = null!, qPrev = null!, qNext = null!, qPlayBg = null!, qPlayIcon = null!, qPauseIcon = null!,
               qTrack = null!, qFill = null!, qKnob = null!;
        readonly VrQuad[] qEq = new VrQuad[4];
        VrText tTitle = null!, tArtist = null!, tAlbum = null!, tPos = null!, tDur = null!, tNone = null!, tHint = null!;

        static readonly Rect VrBarHit = new Rect(TextX - 10f, BarY - 16f, TrackW + 20f, 32f);

        // VR hit boxes are bigger than the drawn buttons (1 point is only ~1 mm in VR)
        const float VrPad = 10f;
        static readonly Rect VrPlayHit = new Rect(PlayRect.x - VrPad, PlayRect.y - VrPad, PlayRect.width + VrPad * 2f, PlayRect.height + VrPad * 2f);
        static readonly Rect VrPrevHit = new Rect(PrevRect.x - VrPad, PrevRect.y - VrPad, PrevRect.width + VrPad * 2f, PrevRect.height + VrPad * 2f);
        static readonly Rect VrNextHit = new Rect(NextRect.x - VrPad, NextRect.y - VrPad, NextRect.width + VrPad * 2f, NextRect.height + VrPad * 2f);

        // cached controller handles (InputDevices.GetDeviceAtXRNode allocates a list on every call)
        InputDevice devL, devR;
        float nextDevRefresh;
        Camera? camCache;
        bool vrWasTrig, vrSeekByTrig, legacyKeyBroken;
        float vrArmedUntil;

        readonly List<InputDevice> devTmp = new List<InputDevice>();
        readonly List<InputFeatureUsage> usageTmp = new List<InputFeatureUsage>();
        bool altWas;
        float nextCamSearch, lastToggleAt = -10f;
        bool loggedDevL, loggedDevR;

        void RefreshDevices()
        {
            if (devL.isValid && devR.isValid) return;
            if (Time.unscaledTime < nextDevRefresh) return;
            nextDevRefresh = Time.unscaledTime + 1f;
            if (!devL.isValid) devL = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (!devR.isValid) devR = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (devL.isValid && !loggedDevL) { loggedDevL = true; LogDevice("Left", devL); }
            if (devR.isValid && !loggedDevR) { loggedDevR = true; LogDevice("Right", devR); }
        }

        void LogDevice(string side, InputDevice d)
        {
            try
            {
                bool hasClick = false;
                usageTmp.Clear();
                if (d.TryGetFeatureUsages(usageTmp))
                    foreach (var u in usageTmp) if (u.name == CommonUsages.primary2DAxisClick.name) { hasClick = true; break; }
                Logger.LogInfo("VR " + side + " controller: '" + d.name + "', characteristics " + d.characteristics +
                               ", reports stick click: " + hasClick);
            }
            catch { }
        }

        // The stick click is read from the cached left device AND from every other device the XR system lists for the
        // left hand / left controller. Some runtimes expose more than one "left" device, and the first one found is not
        // always the one that carries the button.
        bool ReadLeftStickClick()
        {
            bool v;
            // NOT gated on isValid: a PC "fake controller" mod that patches TryGetFeatureValue answers even with no headset
            try { if (devL.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out v) && v) return true; } catch { }

            // PC mods that press the stick by writing the game's own input poller (e.g. clicking [ or ])
            if (!cipBroken)
            {
                try { if (ReadPollerStickClick()) return true; }
                catch (Exception ex) { cipBroken = true; Logger.LogWarning("Poller read disabled: " + ex.Message); }
            }

            devTmp.Clear();
            InputDevices.GetDevicesAtXRNode(XRNode.LeftHand, devTmp);
            for (int i = 0; i < devTmp.Count; i++)
                if (devTmp[i].TryGetFeatureValue(CommonUsages.primary2DAxisClick, out v) && v) return true;

            devTmp.Clear();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller, devTmp);
            for (int i = 0; i < devTmp.Count; i++)
                if (devTmp[i].TryGetFeatureValue(CommonUsages.primary2DAxisClick, out v) && v) return true;

            // Gorilla Tag now runs on the Input System package. The old UnityEngine.XR.InputDevices list can come back
            // empty (that is what the log showed: no "VR Left controller" line), so also read the Input System devices.
            if (isBroken) return false;
            try { if (ReadInputSystemStickClick()) return true; }
            catch (Exception e) { isBroken = true; Logger.LogWarning("Input System fallback disabled: " + e); }

            return false;
        }

        // ---- game input poller (ControllerInputPoller) read by reflection ----
        Type? cipType;
        object? cipInst;
        readonly List<MemberInfo> cipBools = new List<MemberInfo>();
        readonly List<bool> cipIsStick = new List<bool>();
        readonly List<bool> cipPrev = new List<bool>();
        bool cipInit, cipBroken;
        int cipLogs;
        float nextCipFind;

        static bool IsStickName(string n)
        {
            n = n.ToLowerInvariant();
            if (!n.Contains("left")) return false;
            return n.Contains("axisclick") || n.Contains("joystick") || n.Contains("thumbstick") || n.Contains("stickclick") || n.Contains("stickpress") || n.Contains("stickbutton");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool ReadPollerStickClick()
        {
            if (cipInst is UnityEngine.Object uo && uo == null) cipInst = null;
            if (cipInst == null)
            {
                if (Time.unscaledTime < nextCipFind) return false;
                nextCipFind = Time.unscaledTime + 2f;
                if (cipType == null)
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type? t = null;
                        try { t = asm.GetType("ControllerInputPoller", false); } catch { }
                        if (t != null) { cipType = t; break; }
                    }
                if (cipType == null) { nextCipFind = Time.unscaledTime + 10f; return false; }
                var sbf = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;
                foreach (var nm in new[] { "instance", "Instance" })
                {
                    var f = cipType.GetField(nm, sbf);
                    if (f != null) { cipInst = f.GetValue(null); if (cipInst != null) break; }
                    var pr = cipType.GetProperty(nm, sbf);
                    if (pr != null) { cipInst = pr.GetValue(null, null); if (cipInst != null) break; }
                }
                if (cipInst == null) return false;
                if (!cipInit)
                {
                    cipInit = true;
                    var ibf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    foreach (var f in cipType.GetFields(ibf))
                        if (f.FieldType == typeof(bool)) { cipBools.Add(f); cipIsStick.Add(IsStickName(f.Name)); cipPrev.Add(false); }
                    foreach (var pr in cipType.GetProperties(ibf))
                        if (pr.PropertyType == typeof(bool) && pr.CanRead && pr.GetIndexParameters().Length == 0) { cipBools.Add(pr); cipIsStick.Add(IsStickName(pr.Name)); cipPrev.Add(false); }
                    var sb = new StringBuilder();
                    for (int i = 0; i < cipBools.Count; i++) sb.Append(cipBools[i].Name).Append(cipIsStick[i] ? "(stick) " : " ");
                    Logger.LogInfo("ControllerInputPoller found, bool members: " + sb);
                }
            }

            bool any = false;
            for (int i = 0; i < cipBools.Count; i++)
            {
                bool val;
                var m = cipBools[i];
                val = m is FieldInfo fi ? (bool)fi.GetValue(cipInst)! : (bool)((PropertyInfo)m).GetValue(cipInst, null)!;
                if (val != cipPrev[i])
                {
                    cipPrev[i] = val;
                    if (val && cipLogs < 40) { cipLogs++; Logger.LogInfo("Poller bool went true: " + m.Name); }
                }
                if (val && cipIsStick[i]) any = true;
            }
            return any;
        }

        static readonly string[] IsStickNames = { "thumbstickClicked", "joystickClicked", "primary2DAxisClick", "thumbstickPressed", "thumbstickClick" };
        bool isDumped, isBroken, kbBroken;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool ReadInputSystemStickClick()
        {
            try
            {
                var devs = UnityEngine.InputSystem.InputSystem.devices;
                for (int i = 0; i < devs.Count; i++)
                {
                    var d = devs[i];
                    bool left = false;
                    var us = d.usages;
                    for (int j = 0; j < us.Count; j++) if (us[j].ToString() == "LeftHand") { left = true; break; }
                    if (!left) continue;
                    for (int n = 0; n < IsStickNames.Length; n++)
                    {
                        var c = d.TryGetChildControl<UnityEngine.InputSystem.Controls.ButtonControl>(IsStickNames[n]);
                        if (c != null && c.isPressed) return true;
                    }
                }
                // plain gamepad (Xbox etc.) left stick click
                var gp = UnityEngine.InputSystem.Gamepad.current;
                if (gp != null && gp.leftStickButton.isPressed) return true;
            }
            catch (Exception e)
            {
                if (!isDumped) { Logger.LogWarning("Input System stick read failed: " + e.Message); }
            }
            return false;
        }

        // one-time dump so the log shows exactly what input devices exist when the stick click doesn't work
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void DumpInputDevices()
        {
            isDumped = true;
            try
            {
                devTmp.Clear();
                InputDevices.GetDevices(devTmp);
                Logger.LogInfo("Input dump: legacy XR devices = " + devTmp.Count);
                for (int i = 0; i < devTmp.Count; i++)
                    Logger.LogInfo("  XR device: '" + devTmp[i].name + "' " + devTmp[i].characteristics);
                var devs = UnityEngine.InputSystem.InputSystem.devices;
                Logger.LogInfo("Input dump: Input System devices = " + devs.Count + ", XR enabled = " + UnityEngine.XR.XRSettings.isDeviceActive + " (" + UnityEngine.XR.XRSettings.loadedDeviceName + ")");
                for (int i = 0; i < devs.Count; i++)
                {
                    var us = devs[i].usages;
                    var sb = new StringBuilder();
                    for (int j = 0; j < us.Count; j++) sb.Append(us[j].ToString()).Append(' ');
                    Logger.LogInfo("  IS device: '" + devs[i].displayName + "' layout=" + devs[i].layout + " usages=[" + sb.ToString().Trim() + "]");
                }
            }
            catch (Exception e) { Logger.LogWarning("Input dump failed: " + e.Message); }
        }

        bool PollerBool(string name)
        {
            if (cipInst == null) return false;
            for (int i = 0; i < cipBools.Count; i++)
                if (cipBools[i].Name == name)
                {
                    var m = cipBools[i];
                    return m is FieldInfo fi ? (bool)fi.GetValue(cipInst)! : (bool)((PropertyInfo)m).GetValue(cipInst, null)!;
                }
            return false;
        }

        // X button (left controller primary button) toggles the panel. The right-hand A / B buttons are NOT used.
        bool ReadAltToggle()
        {
            bool v;
            try { if (devL.TryGetFeatureValue(CommonUsages.primaryButton, out v) && v) return true; } catch { }
            try
            {
                devTmp.Clear();
                InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller, devTmp);
                for (int i = 0; i < devTmp.Count; i++)
                    if (devTmp[i].TryGetFeatureValue(CommonUsages.primaryButton, out v) && v) return true;
            }
            catch { }
            try { if (PollerBool("leftControllerPrimaryButton")) return true; } catch { }
            return false;
        }

        Camera? FindCamera()
        {
            Camera? c = Camera.main;
            if (c != null && c.isActiveAndEnabled) return c;
            Camera[] all = Camera.allCameras;
            for (int i = 0; i < all.Length; i++)
                if (all[i].isActiveAndEnabled && all[i].stereoTargetEye != StereoTargetEyeMask.None) return all[i];
            return all.Length > 0 ? all[0] : null;
        }

        static bool Near(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.003f && Mathf.Abs(a.g - b.g) < 0.003f && Mathf.Abs(a.b - b.b) < 0.003f && Mathf.Abs(a.a - b.a) < 0.003f;
        }

        VrQuad VQ(int order)
        {
            var go = new GameObject("SNP_q" + order);
            go.transform.SetParent(vrContent, false);
            go.AddComponent<MeshFilter>().sharedMesh = quadMesh;
            var mr = go.AddComponent<MeshRenderer>();   // no collider on purpose: must never touch the game's physics
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var mat = new Material(vrShader);
            mat.renderQueue = 3000 + order;
            mr.sharedMaterial = mat;
            go.SetActive(false);
            return new VrQuad { Go = go, Mat = mat, T = go.transform };
        }

        VrText VT(FontStyles style)
        {
            var go = new GameObject("SNP_t");
            go.transform.SetParent(vrContent, false);
            var tmp = go.AddComponent<TextMeshPro>();
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.fontStyle = style;
            tmp.text = "";
            tmp.fontMaterial.renderQueue = 3100;   // draw on top of the panel quads
            go.SetActive(false);
            return new VrText { Go = go, Tmp = tmp };
        }

        void BuildVr()
        {
            try
            {
                foreach (string n in new[] { "Sprites/Default", "UI/Default", "Unlit/Transparent" })
                {
                    vrShader = Shader.Find(n);
                    if (vrShader != null) break;
                }
                if (vrShader == null) { Logger.LogError("VR panel: no usable shader found"); vrFailed = true; return; }

                quadMesh = new Mesh();
                quadMesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) };
                quadMesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
                quadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };   // faces -Z, i.e. towards a viewer the panel is turned to
                quadMesh.RecalculateBounds();

                var rootGo = new GameObject("SpotifyNowPlaying_VR");
                DontDestroyOnLoad(rootGo);
                vrRoot = rootGo.transform;
                var cGo = new GameObject("content");
                cGo.transform.SetParent(vrRoot, false);
                vrContent = cGo.transform;   // 1 unit inside here = 1 layout point

                int o = 0;
                qShadow = VQ(o++); qBody = VQ(o++); qGrad = VQ(o++); qRing = VQ(o++);
                qArtShadow = VQ(o++); qArtMask = VQ(o++); qArtLogo = VQ(o++); qCover = VQ(o++); qLogo = VQ(o++);
                for (int i = 0; i < qEq.Length; i++) qEq[i] = VQ(o++);
                qPrev = VQ(o++); qNext = VQ(o++); qPlayBg = VQ(o++); qPlayIcon = VQ(o++); qPauseIcon = VQ(o++);
                qTrack = VQ(o++); qFill = VQ(o++); qKnob = VQ(o++);

                tTitle = VT(FontStyles.Bold); tArtist = VT(FontStyles.Normal); tAlbum = VT(FontStyles.Normal);
                tPos = VT(FontStyles.Normal); tDur = VT(FontStyles.Normal); tNone = VT(FontStyles.Normal); tHint = VT(FontStyles.Normal);

                // calibrate: how tall (in world units) is one unit of TMP font size?
                tTitle.Tmp.fontSize = 10f;
                tTitle.Tmp.text = "Ag";
                tTitle.Tmp.ForceMeshUpdate();
                float h = tTitle.Tmp.preferredHeight;
                if (h > 0.0001f) vrUnitsPerFont = h / 10f;
                Logger.LogInfo("VR panel built (font units per size: " + vrUnitsPerFont + ")");

                rootGo.SetActive(false);
                vrBuilt = true;
            }
            catch (Exception e)
            {
                Logger.LogError("VR panel build failed: " + e);
                vrFailed = true;
            }
        }

        void VPut(VrQuad q, Rect r, Texture2D? tex, Color c, bool on)
        {
            if (!on || tex == null)
            {
                if (q.Go.activeSelf) q.Go.SetActive(false);
                return;
            }
            if (!q.Go.activeSelf) q.Go.SetActive(true);

            var pos = new Vector3(r.center.x - Width * 0.5f, -(r.center.y - Height * 0.5f), 0f);
            var scale = new Vector3(r.width, r.height, 1f);
            if (!q.Init || (pos - q.Pos).sqrMagnitude > 1e-4f) { q.T.localPosition = pos; q.Pos = pos; }
            if (!q.Init || (scale - q.Scale).sqrMagnitude > 1e-4f) { q.T.localScale = scale; q.Scale = scale; }
            if (q.Tex != tex) { q.Mat.mainTexture = tex; q.Tex = tex; }
            var col = new Color(c.r, c.g, c.b, c.a * vrT);
            if (!q.Init || !Near(col, q.Col)) { q.Mat.color = col; q.Col = col; }
            q.Init = true;
        }

        void TPut(VrText t, string text, Rect r, float pts, Color c, TextAlignmentOptions align, bool on)
        {
            if (!on)
            {
                if (t.Go.activeSelf) t.Go.SetActive(false);
                return;
            }
            if (!t.Go.activeSelf) t.Go.SetActive(true);
            TextMeshPro tmp = t.Tmp;

            // TextMeshPro rebuilds its mesh on any set, so only touch what actually changed
            if (!t.Init || t.Text != text) { tmp.text = text; t.Text = text; }
            if (!t.Init || Mathf.Abs(t.Pts - pts) > 0.001f) { tmp.fontSize = pts * 1.2f / vrUnitsPerFont; t.Pts = pts; }
            var col = new Color(c.r, c.g, c.b, c.a * vrT);
            if (!t.Init || !Near(col, t.Col)) { tmp.color = col; t.Col = col; }
            if (!t.Init || t.Align != align) { tmp.alignment = align; t.Align = align; }
            var size = new Vector2(r.width, r.height);
            if (!t.Init || (size - t.Size).sqrMagnitude > 1e-4f) { tmp.rectTransform.sizeDelta = size; t.Size = size; }
            var pos = new Vector3(r.center.x - Width * 0.5f, -(r.center.y - Height * 0.5f), 0f);
            if (!t.Init || (pos - t.Pos).sqrMagnitude > 1e-4f) { tmp.rectTransform.localPosition = pos; t.Pos = pos; }
            t.Init = true;
        }

        void Buzz(XRNode node, float amp, float dur)
        {
            try
            {
                InputDevice d = node == XRNode.LeftHand ? devL : devR;
                if (d.isValid) d.SendHapticImpulse(0u, amp, dur);
            }
            catch { }
        }

        bool vrToggleRequested, vrLoggedNoHands;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool KbLPressed()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && kb.lKey.wasPressedThisFrame;
        }

        // The same L press can be seen by the legacy check, the Input System check and OnGUI in the same frame.
        // Only the first one may toggle, otherwise they cancel each other out (that was the "L does nothing" bug).
        void ToggleVrKey(string source)
        {
            if (Time.unscaledTime - lastKeyToggleAt < 0.35f) return;
            lastKeyToggleAt = Time.unscaledTime;
            ToggleVr(source);
        }
        float lastKeyToggleAt = -10f;

        void ToggleVr(string source)
        {
            if (vrFailed) { Logger.LogWarning("VR panel is disabled because its build failed (see earlier error)"); return; }
            vrVisible = !vrVisible;
            lastToggleAt = Time.unscaledTime;
            Logger.LogInfo("VR panel " + (vrVisible ? "ON" : "OFF") + " (" + source + ")");
            if (vrVisible) { if (!vrBuilt) BuildVr(); vrSnap = true; }
            if (vrBuilt) Buzz(XRNode.LeftHand, 0.3f, 0.05f);
        }

        void LateUpdate()
        {
            try { UpdateVr(); }
            catch (Exception e)
            {
                if (!vrErrLogged) { vrErrLogged = true; Logger.LogError("VR panel error: " + e); }
            }
        }

        void UpdateVr()
        {
            float dt = Time.unscaledDeltaTime;

            // L key first, so it keeps working even if the controller code below has a problem
            if (!legacyKeyBroken)
            {
                try { if (Input.GetKeyDown(KeyCode.L)) ToggleVrKey("L key"); }
                catch { legacyKeyBroken = true; }
            }
            if (!kbBroken)
            {
                try { if (KbLPressed()) ToggleVrKey("L key (Input System)"); }
                catch (Exception ex) { kbBroken = true; Logger.LogWarning("Input System keyboard disabled: " + ex.Message); }
            }
            if (vrToggleRequested) { vrToggleRequested = false; ToggleVrKey("L key (OnGUI)"); }

            // X button toggles the panel (stick click is no longer used)
            bool click = false;
            try
            {
                RefreshDevices();
                if (!cipBroken) ReadPollerStickClick();   // only keeps the poller reference fresh for the X fallback; result ignored
            }
            catch (Exception ex)
            {
                if (!vrErrLogged) { vrErrLogged = true; Logger.LogError("Input read error: " + ex); }
            }
            bool alt = false;
            try { alt = ReadAltToggle(); } catch { }
            if (alt && !altWas && Time.unscaledTime - lastToggleAt > 0.3f) ToggleVr("X button");
            altWas = alt;
            if (!isDumped && Time.unscaledTime > 20f)
            {
                try { DumpInputDevices(); } catch (Exception ex) { isDumped = true; Logger.LogWarning("Input dump failed: " + ex.Message); }
            }
            vrWasClick = click;
            if (!vrBuilt || vrRoot == null || vrContent == null) return;

            vrT = Mathf.MoveTowards(vrT, vrVisible ? 1f : 0f, dt * 5f);
            if (vrT <= 0.001f)
            {
                if (vrRoot.gameObject.activeSelf) vrRoot.gameObject.SetActive(false);
                vrWasTouch = false; vrSeeking = false; vrWasTrig = false;
                return;
            }

            GorillaTagger gt = GorillaTagger.Instance;
            Transform? lh = gt != null ? gt.leftHandTransform : null;
            Transform? rh = gt != null ? gt.rightHandTransform : null;
            if ((camCache == null || !camCache.isActiveAndEnabled) && Time.unscaledTime >= nextCamSearch)
            {
                camCache = FindCamera();
                nextCamSearch = Time.unscaledTime + 0.5f;
            }
            Camera? cam = camCache;
            if (cam == null)
            {
                if (!vrLoggedNoHands) { vrLoggedNoHands = true; Logger.LogWarning("VR panel: no main camera found"); }
                if (vrRoot.gameObject.activeSelf) vrRoot.gameObject.SetActive(false);
                vrSnap = true;
                return;
            }
            bool haveHands = lh != null && rh != null;
            if (!haveHands && !vrLoggedNoHands)
            {
                vrLoggedNoHands = true;
                Logger.LogWarning("VR panel: hand transforms not found (GorillaTagger " + (gt == null ? "missing" : "present") + "), showing it in front of the camera instead");
            }
            if (!vrRoot.gameObject.activeSelf) vrRoot.gameObject.SetActive(true);

            // float above the left hand, turned towards your head, growing in
            float e = vrT * vrT * (3f - 2f * vrT);
            Vector3 target = haveHands
                ? lh!.position + Vector3.up * cfgVrHeight.Value
                : cam.transform.position + cam.transform.forward * 0.7f + Vector3.down * 0.05f;
            vrRoot.position = vrSnap ? target : Vector3.Lerp(vrRoot.position, target, 1f - Mathf.Exp(-20f * dt));
            vrSnap = false;
            Vector3 dir = vrRoot.position - cam.transform.position;
            if (dir.sqrMagnitude > 0.0001f) vrRoot.rotation = Quaternion.LookRotation(dir, Vector3.up);
            float k = Mathf.Clamp(cfgVrWidth.Value, 0.2f, 1f) / Width;
            vrContent.localScale = Vector3.one * (k * Mathf.Lerp(0.35f, 1f, e));

            if (e > 0.95f && haveHands) VrPoke(rh!);
            UpdateVrVisuals();
        }

        // Right hand = finger. Two ways to press, both reliable:
        //   1) poke: push the hand through the panel over a button (a fast poke that skips past the thin
        //      "touch" slab still counts, as long as the hand was in front of the panel a moment ago)
        //   2) hover + squeeze the RIGHT TRIGGER while the hand is just in front of a button
        // The progress bar works the same way: poke and drag, or hold the trigger over it and slide.
        void VrPoke(Transform hand)
        {
            if (vrContent == null) return;
            float now = Time.unscaledTime;
            Vector3 lp = vrContent.InverseTransformPoint(hand.position);
            float zM = lp.z * vrContent.lossyScale.x;                               // metres in front of (-) / behind (+) the panel
            Vector2 pt = new Vector2(lp.x + Width * 0.5f, -lp.y + Height * 0.5f);   // layout points, top-left origin

            bool active = hasSession && !string.IsNullOrEmpty(title);
            bool hoverZone = active && zM > -0.12f && zM < 0.08f;
            bool touch = active && zM > -0.03f && zM < 0.10f;
            if (zM < -0.04f) vrArmedUntil = now + 0.5f;   // hand has been clearly in front -> a poke is allowed

            Btn hov = Btn.None;
            if (hoverZone)
            {
                if (VrPlayHit.Contains(pt)) hov = Btn.Play;
                else if (VrPrevHit.Contains(pt)) hov = Btn.Prev;
                else if (VrNextHit.Contains(pt)) hov = Btn.Next;
            }
            vrHover = hov;
            bool barHover = hoverZone && hov == Btn.None && durSec > 0.5f && VrBarHit.Contains(pt);

            bool trig = false;
            if (devR.isValid) devR.TryGetFeatureValue(CommonUsages.triggerButton, out trig);
            bool trigRising = trig && !vrWasTrig;
            vrWasTrig = trig;

            bool pokeRising = touch && !vrWasTouch && now < vrArmedUntil;

            if (hov != Btn.None && now > vrCooldown && (pokeRising || trigRising))
            {
                FireButton(hov);
                vrCooldown = now + 0.25f;
                vrArmedUntil = 0f;   // pull back out before the next poke
                Buzz(XRNode.RightHand, 0.5f, 0.08f);
            }
            else if (!vrSeeking && barHover && (pokeRising || trigRising))
            {
                vrSeeking = true;
                vrSeekByTrig = trigRising && !pokeRising;
                vrSeekFrac = SeekAt(pt.x);
                Buzz(XRNode.RightHand, 0.25f, 0.04f);
            }

            if (vrSeeking)
            {
                bool held = vrSeekByTrig ? (trig && hoverZone) : touch;
                if (held) vrSeekFrac = SeekAt(pt.x);
                else
                {
                    vrSeeking = false;           // finger left the panel / trigger released = commit
                    SeekTo(vrSeekFrac);
                    Buzz(XRNode.RightHand, 0.4f, 0.06f);
                }
            }
            vrWasTouch = touch;
        }

        void UpdateVrVisuals()
        {
            bool active = hasSession && !string.IsNullOrEmpty(title);
            float logoSz = Mathf.Clamp(cfgLogo.Value, 12f, 64f);
            var full = new Rect(0f, 0f, Width, Height);

            VPut(qShadow, new Rect(-ShadowPad, -ShadowPad + 6f, Width + ShadowPad * 2f, Height + ShadowPad * 2f), shadowTex, new Color(0f, 0f, 0f, 0.55f), true);
            VPut(qBody, full, panelTex, BodyColor, true);
            VPut(qGrad, full, gradTex, new Color(accent.r, accent.g, accent.b, accent.a * 0.55f), true);
            Color rc = Color.Lerp(accent, Color.white, 0.15f);
            VPut(qRing, full, ringTex, new Color(rc.r, rc.g, rc.b, 0.60f), true);

            var art = new Rect(Pad, ArtY, ArtSize, ArtSize);
            VPut(qArtShadow, new Rect(art.x - ShadowPad, art.y - ShadowPad + 4f, ArtSize + ShadowPad * 2f, ArtSize + ShadowPad * 2f), artShadowTex, new Color(0f, 0f, 0f, 0.45f), true);
            VPut(qArtMask, art, artMaskTex, new Color(1f, 1f, 1f, 0.07f), true);
            const float ph = 44f;
            VPut(qArtLogo, new Rect(art.center.x - ph * 0.5f, art.center.y - ph * 0.5f, ph, ph), logo, new Color(1f, 1f, 1f, 0.30f), logo != null);
            float dim = Mathf.Lerp(0.5f, 1f, playT);
            VPut(qCover, art, coverTex, new Color(dim, dim, dim, coverFade), coverTex != null && hasSession);
            VPut(qLogo, new Rect(Width - Pad - logoSz + 2f, 8f, logoSz, logoSz), logo, Color.white, logo != null);

            Color white = Color.white;
            Color artistCol = new Color(0.86f, 0.87f, 0.90f, 1f);
            Color albumCol = new Color(0.58f, 0.60f, 0.66f, 1f);

            // "nothing playing" state
            TPut(tNone, "Nothing playing", new Rect(TextX, 46f, TextW - logoSz - 8f, 24f), 15f, new Color(0.85f, 0.86f, 0.90f, 1f), TextAlignmentOptions.Left, !active);
            TPut(tHint, "Start a song in Spotify", new Rect(TextX, 70f, TextW, 18f), 12f, albumCol, TextAlignmentOptions.Left, !active);

            TPut(tTitle, title, new Rect(TextX, 11f, TextW - logoSz - 8f, 24f), 16f, white, TextAlignmentOptions.Left, active);
            TPut(tArtist, artist, new Rect(TextX, 35f, TextW, 20f), 13f, artistCol, TextAlignmentOptions.Left, active);
            TPut(tAlbum, album, new Rect(TextX, 55f, TextW - 28f, 18f), 11f, albumCol, TextAlignmentOptions.Left, active && !string.IsNullOrEmpty(album));

            // equalizer
            float t = Time.unscaledTime;
            Color eqc = Color.Lerp(new Color(0.65f, 0.65f, 0.68f, 1f), Color.Lerp(accent, Color.white, 0.1f), playT);
            for (int i = 0; i < qEq.Length; i++)
            {
                float f1 = 0.5f + 0.5f * Mathf.Sin(t * (5.2f + i * 1.7f) + i * 1.9f);
                float f2 = 0.5f + 0.5f * Mathf.Sin(t * (3.1f + i * 0.9f) + i * 0.7f);
                float h = Mathf.Lerp(3f, 2f + 11f * Mathf.Lerp(f1, f2, 0.5f), playT);
                VPut(qEq[i], new Rect(Width - Pad - 18f + i * 5.5f, 71f - h, 3f, h), whiteTex, eqc, active);
            }

            // buttons
            bool pPrev = vrHover == Btn.Prev, pNext = vrHover == Btn.Next, pPlay = vrHover == Btn.Play;
            const float isz = 22f;
            VPut(qPrev, new Rect(PrevRect.center.x - isz * 0.5f, PrevRect.center.y - isz * 0.5f, isz, isz), iconPrev, new Color(1f, 1f, 1f, pPrev ? 1f : 0.75f), active);
            VPut(qNext, new Rect(NextRect.center.x - isz * 0.5f, NextRect.center.y - isz * 0.5f, isz, isz), iconNext, new Color(1f, 1f, 1f, pNext ? 1f : 0.75f), active);
            float d = pPlay ? 40f : 36f;
            VPut(qPlayBg, new Rect(PlayRect.center.x - d * 0.5f, PlayRect.center.y - d * 0.5f, d, d), circleTex, pPlay ? Color.white : new Color(0.93f, 0.93f, 0.95f, 1f), active);
            const float psz = 20f;
            var pir = new Rect(PlayRect.center.x - psz * 0.5f, PlayRect.center.y - psz * 0.5f, psz, psz);
            Color ink = new Color(0.07f, 0.075f, 0.088f, 1f);
            VPut(qPlayIcon, pir, iconPlay, new Color(ink.r, ink.g, ink.b, 1f - playT), active);
            VPut(qPauseIcon, pir, iconPause, new Color(ink.r, ink.g, ink.b, playT), active);

            // progress bar + times
            bool bar = active && durSec > 0.5f;
            float p = vrSeeking ? vrSeekFrac : Mathf.Clamp01(posSec / Mathf.Max(durSec, 0.001f));
            float fw = Mathf.Max(4f, TrackW * p);
            Color fill = Color.Lerp(new Color(0.72f, 0.72f, 0.74f, 1f), Color.Lerp(accent, Color.white, 0.2f), playT);
            VPut(qTrack, new Rect(TextX, BarY, TrackW, 4f), trackTex, new Color(1f, 1f, 1f, vrSeeking ? 0.22f : 0.14f), bar);
            VPut(qFill, new Rect(TextX, BarY, fw, 4f), trackTex, fill, bar);
            float kr = vrSeeking ? 6.5f : 4f;
            VPut(qKnob, new Rect(TextX + fw - kr, BarY + 2f - kr, kr * 2f, kr * 2f), knobTex, Color.white, bar);
            var dimWhite = new Color(1f, 1f, 1f, 0.55f);
            TPut(tPos, vrSeeking ? SeekStr(vrSeekFrac * durSec) : posStr, new Rect(TextX, BarY + 6f, 60f, 14f), 10f, dimWhite, TextAlignmentOptions.Left, bar);
            TPut(tDur, durStr, new Rect(Width - Pad - 60f, BarY + 6f, 60f, 14f), 10f, dimWhite, TextAlignmentOptions.Right, bar);
        }

        // =====================================================================
        //  drawing
        // =====================================================================

        void BuildStyles()
        {
            titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                clipping = TextClipping.Overflow,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            titleStyle.normal.textColor = Color.white;

            artistStyle = new GUIStyle(titleStyle) { fontSize = 13, fontStyle = FontStyle.Normal };
            artistStyle.normal.textColor = new Color(0.86f, 0.87f, 0.90f);

            albumStyle = new GUIStyle(artistStyle) { fontSize = 11 };
            albumStyle.normal.textColor = new Color(0.58f, 0.60f, 0.66f);

            fallbackStyle = new GUIStyle(titleStyle) { fontSize = 15 };
            fallbackStyle.normal.textColor = new Color(0.85f, 0.86f, 0.90f);

            hintStyle = new GUIStyle(albumStyle) { fontSize = 12 };

            timeStyle = new GUIStyle(albumStyle) { fontSize = 10, alignment = TextAnchor.MiddleLeft };
            timeStyle.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            timeRightStyle = new GUIStyle(timeStyle) { alignment = TextAnchor.MiddleRight };

            stylesBuilt = true;
        }

        void SetCol(Color c, float mul = 1f)
        {
            GUI.color = new Color(c.r, c.g, c.b, c.a * mul * ga);
        }

        void Tex(Rect r, Texture2D t)
        {
            GUI.DrawTexture(r, t, ScaleMode.StretchToFill, true);
        }

        void DoGui()
        {
            Event kev = Event.current;
            if (kev.type == EventType.KeyDown && kev.keyCode == KeyCode.L) { vrToggleRequested = true; kev.Use(); }   // temporary L key

            if (!cfgDesktop.Value) return;
            Event ev = Event.current;
            float s = Mathf.Clamp(cfgScale.Value, 0.5f, 3f);

            // OnGUI runs several times per frame (layout, mouse, ...): input events are handled here,
            // drawing happens once, on repaint
            if (ev.type != EventType.Repaint)
            {
                HandleInput(ev, s);
                return;
            }
            if (!stylesBuilt) BuildStyles();

            Vector2 pp = PanelPoints(s);
            mouseLocal = ev.mousePosition / s - pp;

            Matrix4x4 prevMatrix = GUI.matrix;
            Color prevColor = GUI.color;

            GUI.matrix = prevMatrix * Matrix4x4.Scale(new Vector3(s, s, 1f));
            try { DrawPanel(pp); }
            finally
            {
                GUI.matrix = prevMatrix;
                GUI.color = prevColor;
            }
        }

        void DrawPanel(Vector2 pp)
        {
            float e = appear * appear * (3f - 2f * appear);   // smoothstep
            ga = e;
            var box = new Rect(pp.x, pp.y + (1f - e) * -14f, Width, Height);
            float logoSz = Mathf.Clamp(cfgLogo.Value, 12f, 64f);

            // drop shadow
            SetCol(new Color(0f, 0f, 0f, 0.55f));
            Tex(new Rect(box.x - ShadowPad, box.y - ShadowPad + 6f, Width + ShadowPad * 2f, Height + ShadowPad * 2f), shadowTex);

            // body, accent wash, accent border
            SetCol(BodyColor);
            Tex(box, panelTex);

            SetCol(accent, 0.55f);
            Tex(box, gradTex);

            SetCol(Color.Lerp(accent, Color.white, 0.15f), dragging ? 0.95f : 0.60f);
            Tex(box, ringTex);

            // album art (shadow, placeholder, then the rounded cover on top)
            var art = new Rect(box.x + Pad, box.y + ArtY, ArtSize, ArtSize);
            SetCol(new Color(0f, 0f, 0f, 0.45f));
            Tex(new Rect(art.x - ShadowPad, art.y - ShadowPad + 4f, ArtSize + ShadowPad * 2f, ArtSize + ShadowPad * 2f), artShadowTex);

            SetCol(new Color(1f, 1f, 1f, 0.07f));
            Tex(art, artMaskTex);
            if (logo != null)
            {
                const float ph = 44f;
                SetCol(Color.white, 0.30f);
                GUI.DrawTexture(new Rect(art.center.x - ph * 0.5f, art.center.y - ph * 0.5f, ph, ph), logo, ScaleMode.ScaleToFit, true);
            }

            if (coverTex != null && hasSession)
            {
                float dim = Mathf.Lerp(0.5f, 1f, playT);   // dim the art while paused
                SetCol(new Color(dim, dim, dim, 1f), coverFade);
                Tex(art, coverTex);
            }

            // spotify logo, top-right
            if (logo != null)
            {
                SetCol(Color.white);
                GUI.DrawTexture(new Rect(box.xMax - Pad - logoSz + 2f, box.y + 8f, logoSz, logoSz), logo, ScaleMode.ScaleToFit, true);
            }

            // text column
            float textX = box.x + TextX;
            float textR = box.xMax - Pad;
            SetCol(Color.white);

            if (!hasSession || string.IsNullOrEmpty(title))
            {
                GUI.Label(new Rect(textX, box.y + 46f, TextW - logoSz - 8f, 24f), "Nothing playing", fallbackStyle);
                GUI.Label(new Rect(textX, box.y + 70f, TextW, 18f), "Start a song in Spotify", hintStyle);
                return;
            }

            DrawMarquee(new Rect(textX, box.y + 11f, TextW - logoSz - 8f, 24f), title, titleStyle, titleM);
            DrawMarquee(new Rect(textX, box.y + 35f, TextW, 20f), artist, artistStyle, artistM);
            if (!string.IsNullOrEmpty(album))
                DrawMarquee(new Rect(textX, box.y + 55f, TextW - 28f, 18f), album, albumStyle, albumM);

            // equalizer bars, right of the album line
            DrawEq(textR - 18f, box.y + 71f);

            // transport buttons
            Vector2 lm = mouseLocal;
            bool free = !dragging && !seeking;
            DrawSideButton(box, PrevRect, iconPrev, free && PrevRect.Contains(lm), pressedBtn == Btn.Prev);
            DrawSideButton(box, NextRect, iconNext, free && NextRect.Contains(lm), pressedBtn == Btn.Next);
            DrawPlayButton(box, free && PlayRect.Contains(lm), pressedBtn == Btn.Play);

            // progress bar + times (click or drag to seek)
            if (durSec > 0.5f)
            {
                float barY = box.y + BarY;
                var track = new Rect(textX, barY, TrackW, 4f);
                bool hoverBar = seeking || (free && pressedBtn == Btn.None && BarHit.Contains(lm));

                SetCol(new Color(1f, 1f, 1f, hoverBar ? 0.22f : 0.14f));
                Tex(track, trackTex);

                float p = seeking ? seekFrac : Mathf.Clamp01(posSec / durSec);
                float fw = Mathf.Max(4f, TrackW * p);
                Color fill = Color.Lerp(new Color(0.72f, 0.72f, 0.74f, 1f), Color.Lerp(accent, Color.white, 0.2f), playT);

                // the filled part is the same rounded track, just clipped to the progress width
                GUI.BeginGroup(new Rect(track.x, track.y, fw, 4f));
                SetCol(fill);
                Tex(new Rect(0f, 0f, TrackW, 4f), trackTex);
                GUI.EndGroup();

                float kr = hoverBar ? 6.5f : 4f;
                SetCol(Color.white);
                Tex(new Rect(track.x + fw - kr, barY + 2f - kr, kr * 2f, kr * 2f), knobTex);

                SetCol(Color.white);
                GUI.Label(new Rect(textX, barY + 6f, 60f, 14f), seeking ? Fmt(seekFrac * durSec) : posStr, timeStyle);
                GUI.Label(new Rect(textR - 60f, barY + 6f, 60f, 14f), durStr, timeRightStyle);
            }
        }

        void DrawSideButton(Rect box, Rect local, Texture2D icon, bool hover, bool pressed)
        {
            const float sz = 22f;
            float a = pressed && hover ? 0.55f : hover ? 1f : 0.75f;
            SetCol(Color.white, a);
            Vector2 c = new Vector2(box.x + local.center.x, box.y + local.center.y);
            Tex(new Rect(c.x - sz * 0.5f, c.y - sz * 0.5f, sz, sz), icon);
        }

        void DrawPlayButton(Rect box, bool hover, bool pressed)
        {
            Vector2 c = new Vector2(box.x + PlayRect.center.x, box.y + PlayRect.center.y);
            float d = pressed && hover ? 32f : hover ? 38f : 36f;

            SetCol(hover ? Color.white : new Color(0.93f, 0.93f, 0.95f, 1f));
            Tex(new Rect(c.x - d * 0.5f, c.y - d * 0.5f, d, d), circleTex);

            // cross-fade between the play and pause symbol
            const float isz = 20f;
            var ir = new Rect(c.x - isz * 0.5f, c.y - isz * 0.5f, isz, isz);
            Color ink = new Color(0.07f, 0.075f, 0.088f, 1f);
            SetCol(ink, 1f - playT);
            Tex(ir, iconPlay);
            SetCol(ink, playT);
            Tex(ir, iconPause);
        }

        // Fake equalizer: purely decorative, flattens out when paused.
        void DrawEq(float x, float baseY)
        {
            const int bars = 4;
            const float bw = 3f, gap = 2.5f, maxH = 13f, minH = 2f;
            float t = Time.unscaledTime;
            Color c = Color.Lerp(new Color(0.65f, 0.65f, 0.68f, 1f), Color.Lerp(accent, Color.white, 0.1f), playT);
            SetCol(c);

            for (int i = 0; i < bars; i++)
            {
                float f1 = 0.5f + 0.5f * Mathf.Sin(t * (5.2f + i * 1.7f) + i * 1.9f);
                float f2 = 0.5f + 0.5f * Mathf.Sin(t * (3.1f + i * 0.9f) + i * 0.7f);
                float f = Mathf.Lerp(f1, f2, 0.5f);
                float h = Mathf.Lerp(minH + 1f, minH + (maxH - minH) * f, playT);
                Tex(new Rect(x + i * (bw + gap), baseY - h, bw, h), whiteTex);
            }
        }

        // Draws text; if it's wider than the rect, scrolls it left in a seamless loop.
        void DrawMarquee(Rect rect, string text, GUIStyle style, Marquee m)
        {
            if (text != m.Text)
            {
                m.Text = text;
                m.T = 0f;
                m.Width = style.CalcSize(new GUIContent(text)).x;   // measured once per change, not per frame
            }

            if (m.Width <= rect.width)
            {
                GUI.Label(rect, text, style);
                return;
            }

            m.T += Time.unscaledDeltaTime;
            float loopLen = m.Width + ScrollGap;
            float cycle = ScrollPause + loopLen / ScrollSpeed;
            float t = m.T % cycle;
            float offset = t < ScrollPause ? 0f : (t - ScrollPause) * ScrollSpeed;

            GUI.BeginGroup(rect);
            GUI.Label(new Rect(-offset, 0f, m.Width + 4f, rect.height), text, style);
            GUI.Label(new Rect(-offset + loopLen, 0f, m.Width + 4f, rect.height), text, style);
            GUI.EndGroup();
        }
    }
}
