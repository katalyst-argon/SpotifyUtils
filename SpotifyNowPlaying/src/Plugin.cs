using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.XR;

namespace SpotifyNowPlaying
{
    [BepInPlugin("com.Katalyst.SpotifyNowPlaying", "Spotify Now Playing", "1.8.1")]
    internal partial class Plugin : BaseUnityPlugin
    {
        ConfigEntry<float> cfgScale = null!;
        ConfigEntry<float> cfgLogo = null!;
        ConfigEntry<float> cfgPosX = null!;
        ConfigEntry<float> cfgPosY = null!;
        ConfigEntry<float> cfgVrWidth = null!;
        ConfigEntry<float> cfgVrHeight = null!;
        ConfigEntry<bool> cfgDesktop = null!;
        ConfigEntry<bool> cfgDesktopInVr = null!;
        ConfigEntry<float> cfgVolume = null!;
        ConfigEntry<string> cfgSources = null!;
        ConfigEntry<bool> cfgVolSlider = null!;
        ConfigEntry<bool> cfgShare = null!;
        ConfigEntry<bool> cfgShowOthers = null!;
        ConfigEntry<float> cfgRemoteWidth = null!;
        ConfigEntry<float> cfgRemoteDist = null!;

        class GuiProxy : MonoBehaviour
        {
            public Plugin Owner = null!;
            void OnGUI() { Owner.DoGui(); }
        }

        GuiProxy? guiProxy;
        string title = "", artist = "", album = "";
        bool playing, hasSession;
        float posSec, durSec;
        string posStr = "0:00", durStr = "0:00";
        int lastPosShown = -1;
        Color accent = SpotifyGreen, accentTarget = SpotifyGreen;
        float appear;
        float coverFade;
        float playT;
        float ga = 1f;

        void Awake()
        {
            cfgScale = Config.Bind("Display", "Scale", 1f, "overlay size multiplier (0.5 - 3), bump it on 1440p / 4k");
            cfgLogo = Config.Bind("Display", "LogoSize", 30f, "size of the logo / badge top right (12 - 64)");
            cfgPosX = Config.Bind("Position", "X", -1f, "panel x in pixels, -1 = default corner. drag to move, right click to reset");
            cfgPosY = Config.Bind("Position", "Y", -1f, "panel y in pixels, -1 = default corner");
            panelPx = new Vector2(cfgPosX.Value, cfgPosY.Value);
            cfgDesktop = Config.Bind("Display", "DesktopOverlay", true, "show the flat overlay on the monitor");
            cfgVrWidth = Config.Bind("VR", "PanelWidth", 0.42f, "vr panel width in metres (0.2 - 1)");
            cfgVrHeight = Config.Bind("VR", "HeightAboveHand", 0.22f, "how far above your left hand the vr panel floats, in metres");
            cfgDesktopInVr = Config.Bind("Performance", "DesktopOverlayInVr", false, "also draw the desktop overlay while a headset is active");
            cfgSources = Config.Bind("General", "Sources", "", "apps to show, comma separated keywords matched against the windows app id (spotify,soundcloud,chrome). empty = anything. needs a restart");
            cfgVolSlider = Config.Bind("Display", "VolumeSlider", true, "show the volume slider (spotify only, controls spotify's own volume)");
            cfgShare = Config.Bind("Network", "ShareNowPlaying", true, "let other players with the mod see what you're playing. anyone in the room can read photon properties, mod or not");
            cfgShowOthers = Config.Bind("Network", "ShowOthers", true, "show other players' panels above their left hand");
            cfgRemoteWidth = Config.Bind("Network", "RemotePanelWidth", 0.3f, "width of other players' panels in metres");
            cfgRemoteDist = Config.Bind("Network", "RemoteMaxDistance", 15f, "hide other players' panels further away than this, in metres");
            cfgVolume = Config.Bind("Sound", "ClickVolume", 0.8f, "button click volume, 0 = off");

            dataDir = Path.Combine(Path.GetTempPath(), "SpotifyNowPlaying");
            Directory.CreateDirectory(dataDir);
            jsonPath = Path.Combine(dataDir, "nowplaying.json");
            try { if (File.Exists(jsonPath)) File.Delete(jsonPath); } catch { }
            try { foreach (string f in Directory.GetFiles(dataDir, "cmd_*.txt")) File.Delete(f); } catch { }

            BuildTextures();

            byte[]? logoBytes = ReadResource("spotify_logo.png");
            if (logoBytes != null)
            {
                logo = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                logo.LoadImage(logoBytes);
                logo.wrapMode = TextureWrapMode.Clamp;
                logo.filterMode = FilterMode.Trilinear;
            }

            SetupSound();
            guiProxy = gameObject.AddComponent<GuiProxy>();
            guiProxy.Owner = this;

            StartHelper();
        }

        void OnDestroy()
        {
            KillHelper();
            if (vrRoot != null) Destroy(vrRoot.gameObject);
            if (clickClip != null) Destroy(clickClip);
        }

        void OnApplicationQuit() { KillHelper(); }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;

            if (Time.unscaledTime >= nextPoll)
            {
                nextPoll = Time.unscaledTime + 0.25f;
                Poll();
            }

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

            if (bakeJob != null && bakeJob.Done) FinishCover();

            try { NetTick(); }
            catch (Exception e)
            {
                if (!netErrLogged) { netErrLogged = true; Logger.LogError("network error: " + e); }
            }

            if (guiProxy != null)
            {
                bool wantGui = cfgDesktop.Value && (!XRSettings.isDeviceActive || cfgDesktopInVr.Value);
                if (guiProxy.enabled != wantGui) guiProxy.enabled = wantGui;
            }

            appear = Mathf.MoveTowards(appear, 1f, dt / 0.6f);
            coverFade = Mathf.MoveTowards(coverFade, 1f, dt * 3f);
            playT = Mathf.MoveTowards(playT, (playing && hasSession) ? 1f : 0f, dt * 4f);
            accent = Color.Lerp(accent, accentTarget, 1f - Mathf.Exp(-5f * dt));
            btnCx = Mathf.Lerp(btnCx, VolShown ? BtnCenterXVol : BtnCenterX0, 1f - Mathf.Exp(-12f * dt));

            // tick the position locally between helper updates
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
    }
}
