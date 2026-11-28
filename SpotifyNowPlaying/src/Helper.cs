using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        string dataDir = "";
        string jsonPath = "";
        Process? helper;
        long lastJsonStamp = -1;
        float nextPoll;
        int cmdSeq;

        [Serializable]
        class NowPlaying
        {
            public bool hasSession;
            public bool playing;
            public string? app;
            public int vol;
            public string? title;
            public string? artist;
            public string? album;
            public string? cover;
            public int posMs;
            public int durMs;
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

        void StartHelper()
        {
            try
            {
                byte[]? script = ReadResource("SpotifyHelper.ps1");
                if (script == null) return;

                string scriptPath = Path.Combine(dataDir, "SpotifyHelper.ps1");
                File.WriteAllBytes(scriptPath, script);

                string filter = (cfgSources.Value ?? "").Replace("\"", "").Trim();
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath +
                                "\" -OutDir \"" + dataDir + "\" -ParentPid " + Process.GetCurrentProcess().Id +
                                (filter.Length > 0 ? " -Filter \"" + filter + "\"" : ""),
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

        void KillHelper()
        {
            try { if (helper != null && !helper.HasExited) helper.Kill(); } catch { }
        }

        void SendCommand(string cmd)
        {
            try
            {
                string name = "cmd_" + DateTime.UtcNow.Ticks + "_" + (cmdSeq++).ToString("D6") + ".txt";
                string tmp = Path.Combine(dataDir, "tmp_" + name);
                File.WriteAllText(tmp, cmd);
                File.Move(tmp, Path.Combine(dataDir, name));
            }
            catch (Exception e)
            {
                Logger.LogWarning("Could not send command '" + cmd + "': " + e.Message);
            }
        }

        void Poll()
        {
            try
            {
                if (!File.Exists(jsonPath)) return;

                // helper only rewrites the json when something changed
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
                string nApp = np.app ?? "";
                bool appChanged = nApp.Length > 0 && nApp != app;
                if (appChanged)
                {
                    app = nApp;
                    ApplySource(nApp);
                    Logger.LogInfo("Media source: " + srcName + " (" + nApp + ")");
                }
                bool trackChanged = appChanged || nt != title || na != artist || nal != album;
                float newPos = np.posMs / 1000f;

                bool holdPos = Time.unscaledTime < holdPosUntil && !trackChanged;
                if (trackChanged || (!holdPos && (!np.playing || Mathf.Abs(newPos - posSec) > 1.2f))) posSec = newPos;
                if (trackChanged) seeking = false;

                float newDur = np.durMs / 1000f;
                if (!Mathf.Approximately(newDur, durSec)) { durSec = newDur; durStr = Fmt(durSec); }

                hasSession = np.hasSession;
                volAvail = np.vol >= 0;
                if (volAvail && !volDragging && Time.unscaledTime >= holdVolUntil) vol = np.vol / 100f;
                if (Time.unscaledTime >= holdPlayUntil) playing = np.playing;
                title = nt;
                artist = na;
                album = nal;

                if (appChanged && coverTex == null) accentTarget = srcColor;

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
    }
}
