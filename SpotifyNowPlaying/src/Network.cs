using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        const string MarkerKey = "SpotifyUtils";
        const string MarkerValue = "katalyst";

        static readonly string[] DataKeys = { "SU_t", "SU_a", "SU_s", "SU_p", "SU_d", "SU_m", "SU_ts", "SU_v" };

        class RemoteInfo
        {
            public int Actor;
            public bool Has, Playing, Visible, Spotify;
            public string Title = "", Artist = "", Source = "", Letter = "?";
            public float Dur, PosAtSync;
            public double SyncTime;
            public Color Color = Color.white;
            public Transform? Hand;
            public RemotePanel? Panel;

            public float Pos()
            {
                float p = PosAtSync;
                if (Playing) p += (float)(PhotonNetwork.Time - SyncTime);
                return Mathf.Clamp(p, 0f, Dur);
            }
        }

        readonly Dictionary<int, RemoteInfo> remotes = new Dictionary<int, RemoteInfo>();
        string netSig = "";
        float nextNetSend, netSentPos, netSentAt, nextRemotePoll;
        bool netWasInRoom, netErrLogged;

        [MethodImpl(MethodImplOptions.NoInlining)]
        void NetTick()
        {
            bool inRoom = PhotonNetwork.InRoom;
            if (inRoom != netWasInRoom)
            {
                netWasInRoom = inRoom;
                netSig = "";
                if (inRoom) Logger.LogInfo("in a room, publishing " + MarkerKey + " property");
                else ClearRemotes();
            }
            if (!inRoom) return;

            Publish();
            if (Time.unscaledTime >= nextRemotePoll)
            {
                nextRemotePoll = Time.unscaledTime + 0.5f;
                PollRemotes();
            }
        }

        void Publish()
        {
            var me = PhotonNetwork.LocalPlayer;
            if (me == null) return;

            float now = Time.unscaledTime;
            bool share = cfgShare.Value && hasSession && !string.IsNullOrEmpty(title);
            string sig = share
                ? title + "|" + artist + "|" + srcName + "|" + playing + "|" + (int)durSec + "|" + vrVisible
                : "off";

            bool changed = sig != netSig;
            if (share && !changed)
            {
                float expected = netSentPos + (playing ? now - netSentAt : 0f);
                if (Mathf.Abs(posSec - expected) > 2.5f) changed = true;
            }
            if (!changed || now < nextNetSend) return;

            var h = new Hashtable { { MarkerKey, MarkerValue } };
            if (share)
            {
                h["SU_t"] = Clean(title, 60);
                h["SU_a"] = Clean(artist, 60);
                h["SU_s"] = Clean(srcName, 24);
                h["SU_p"] = playing;
                h["SU_d"] = (int)(durSec * 1000f);
                h["SU_m"] = (int)(posSec * 1000f);
                h["SU_ts"] = PhotonNetwork.Time;
                h["SU_v"] = vrVisible;
            }
            else
            {
                foreach (var k in DataKeys) h[k] = null;
            }

            me.SetCustomProperties(h);
            netSig = sig;
            netSentPos = posSec;
            netSentAt = now;
            nextNetSend = now + 1.5f;
        }

        void PollRemotes()
        {
            var seen = new HashSet<int>();
            var players = PhotonNetwork.PlayerList;
            for (int i = 0; i < players.Length; i++)
            {
                Player p = players[i];
                if (p == null || p.IsLocal) continue;
                Hashtable props = p.CustomProperties;
                if (props == null) continue;
                object mv;
                if (!props.TryGetValue(MarkerKey, out mv) || !(mv is string ms) || ms != MarkerValue) continue;

                seen.Add(p.ActorNumber);
                RemoteInfo r;
                if (!remotes.TryGetValue(p.ActorNumber, out r))
                {
                    r = new RemoteInfo { Actor = p.ActorNumber };
                    remotes[p.ActorNumber] = r;
                    Logger.LogInfo("found another " + MarkerKey + " user (actor " + p.ActorNumber + ")");
                }

                string t = Clean(Str(props, "SU_t"), 60);
                r.Has = t.Length > 0;
                if (!r.Has) { r.Visible = false; continue; }

                r.Title = t;
                r.Artist = Clean(Str(props, "SU_a"), 60);
                r.Source = Clean(Str(props, "SU_s"), 24);
                r.Playing = Bool(props, "SU_p");
                r.Visible = Bool(props, "SU_v");
                r.Dur = Mathf.Clamp((float)Num(props, "SU_d") / 1000f, 0f, 86400f);
                r.PosAtSync = Mathf.Clamp((float)Num(props, "SU_m") / 1000f, 0f, r.Dur);
                r.SyncTime = Num(props, "SU_ts");
                LookupSource(r.Source, out r.Color, out r.Letter, out r.Spotify);
            }

            List<int>? gone = null;
            foreach (var kv in remotes)
                if (!seen.Contains(kv.Key)) (gone ??= new List<int>()).Add(kv.Key);
            if (gone != null)
                foreach (int a in gone) DropRemote(a);
        }

        void DropRemote(int actor)
        {
            RemoteInfo r;
            if (!remotes.TryGetValue(actor, out r)) return;
            if (r.Panel != null && r.Panel.Root != null) Destroy(r.Panel.Root);
            remotes.Remove(actor);
        }

        void ClearRemotes()
        {
            foreach (var kv in remotes)
                if (kv.Value.Panel != null && kv.Value.Panel.Root != null) Destroy(kv.Value.Panel.Root);
            remotes.Clear();
        }

        // everything read from other players is untrusted
        static string Clean(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(Mathf.Min(s.Length, max));
            for (int i = 0; i < s.Length && sb.Length < max; i++)
                if (!char.IsControl(s[i])) sb.Append(s[i]);
            return sb.ToString();
        }

        static string Str(Hashtable h, string key)
        {
            object v;
            return h.TryGetValue(key, out v) && v is string s ? s : "";
        }

        static bool Bool(Hashtable h, string key)
        {
            object v;
            return h.TryGetValue(key, out v) && v is bool b && b;
        }

        static double Num(Hashtable h, string key)
        {
            object v;
            if (!h.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToDouble(v); }
            catch { return 0; }
        }

        static void LookupSource(string name, out Color col, out string letter, out bool spotify)
        {
            string hex = "9A8CFF";
            foreach (var k in KnownApps)
                if (k[1] == name) { hex = k[2]; break; }
            col = HexColor(hex);
            letter = name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?";
            spotify = name == "Spotify";
        }
    }
}
