using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        class RemotePanel
        {
            public GameObject Root = null!;
            public Transform Content = null!;
            public VrQuad Body = null!, Grad = null!, Ring = null!, ArtMask = null!, ArtLogo = null!, Badge = null!,
                           State = null!, Track = null!, Fill = null!;
            public VrText Title = null!, Artist = null!, Source = null!, Letter = null!, Pos = null!, Dur = null!;
            public float T;
            public bool Snap = true;
        }

        Type? rigType;
        readonly Dictionary<int, object> rigs = new Dictionary<int, object>();
        float nextRigScan;
        bool rigDiagDone;

        void UpdateRemotes()
        {
            if (remotes.Count == 0) return;
            if (!cfgShowOthers.Value) { HideRemotes(); return; }

            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;

            if (!vrBuilt && !vrFailed) BuildVr();
            if (!vrBuilt) return;

            if ((camCache == null || !camCache.isActiveAndEnabled) && now >= nextCamSearch)
            {
                camCache = FindCamera();
                nextCamSearch = now + 0.5f;
            }
            Camera? cam = camCache;
            if (cam == null) return;

            if (now >= nextRigScan) ScanRigs();

            float k = Mathf.Clamp(cfgRemoteWidth.Value, 0.1f, 1.5f) / Width;
            float maxDist = Mathf.Max(1f, cfgRemoteDist.Value);

            foreach (var kv in remotes)
            {
                RemoteInfo r = kv.Value;
                bool want = r.Has && r.Visible;

                if (want && r.Hand == null)
                {
                    object? rig;
                    if (rigs.TryGetValue(r.Actor, out rig) && rig != null) r.Hand = HandOf(rig);
                }

                if (want && r.Hand == null)
                {
                    if (!rigDiagDone && now > 10f) DiagnoseRigs(r.Actor);
                    want = false;
                }

                Vector3 target = Vector3.zero;
                if (want)
                {
                    target = r.Hand!.position + Vector3.up * Mathf.Max(0.05f, cfgVrHeight.Value);
                    if ((target - cam.transform.position).sqrMagnitude > maxDist * maxDist) want = false;
                }

                RemotePanel? p = r.Panel;
                if (p == null)
                {
                    if (!want) continue;
                    p = r.Panel = MakeRemotePanel(r.Actor);
                }

                p.T = Mathf.MoveTowards(p.T, want ? 1f : 0f, dt * 5f);
                if (p.T <= 0.001f)
                {
                    if (p.Root.activeSelf) p.Root.SetActive(false);
                    p.Snap = true;
                    continue;
                }
                if (!p.Root.activeSelf) p.Root.SetActive(true);

                if (want)
                {
                    Transform rt = p.Root.transform;
                    rt.position = p.Snap ? target : Vector3.Lerp(rt.position, target, 1f - Mathf.Exp(-20f * dt));
                    p.Snap = false;
                    Vector3 dir = rt.position - cam.transform.position;
                    if (dir.sqrMagnitude > 0.0001f) rt.rotation = Quaternion.LookRotation(dir, Vector3.up);
                }
                float e = p.T * p.T * (3f - 2f * p.T);
                p.Content.localScale = Vector3.one * (k * Mathf.Lerp(0.35f, 1f, e));

                DrawRemote(r, p, p.T);
            }
        }

        void HideRemotes()
        {
            foreach (var kv in remotes)
            {
                var p = kv.Value.Panel;
                if (p != null && p.Root != null && p.Root.activeSelf) { p.Root.SetActive(false); p.T = 0f; p.Snap = true; }
            }
        }

        RemotePanel MakeRemotePanel(int actor)
        {
            var root = new GameObject("SNP_remote_" + actor);
            var content = new GameObject("content");
            content.transform.SetParent(root.transform, false);

            var p = new RemotePanel { Root = root, Content = content.transform };
            int o = 0;
            p.Body = MakeQuad(p.Content, o++);
            p.Grad = MakeQuad(p.Content, o++);
            p.Ring = MakeQuad(p.Content, o++);
            p.ArtMask = MakeQuad(p.Content, o++);
            p.ArtLogo = MakeQuad(p.Content, o++);
            p.Badge = MakeQuad(p.Content, o++);
            p.State = MakeQuad(p.Content, o++);
            p.Track = MakeQuad(p.Content, o++);
            p.Fill = MakeQuad(p.Content, o++);

            p.Title = MakeText(p.Content, FontStyles.Bold, false);
            p.Artist = MakeText(p.Content, FontStyles.Normal, false);
            p.Source = MakeText(p.Content, FontStyles.Normal, false);
            p.Letter = MakeText(p.Content, FontStyles.Bold, false);
            p.Pos = MakeText(p.Content, FontStyles.Normal, false);
            p.Dur = MakeText(p.Content, FontStyles.Normal, false);

            root.SetActive(false);
            return p;
        }

        void DrawRemote(RemoteInfo r, RemotePanel p, float a)
        {
            Color c = r.Color;
            var full = new Rect(0f, 0f, Width, Height);
            VPut(p.Body, full, panelTex, BodyColor, true, a);
            VPut(p.Grad, full, gradTex, new Color(c.r, c.g, c.b, 0.55f), true, a);
            Color rc = Color.Lerp(c, Color.white, 0.15f);
            VPut(p.Ring, full, ringTex, new Color(rc.r, rc.g, rc.b, 0.60f), true, a);

            var art = new Rect(Pad, ArtY, ArtSize, ArtSize);
            VPut(p.ArtMask, art, artMaskTex, new Color(1f, 1f, 1f, 0.07f), true, a);

            const float big = 56f;
            var mid = new Rect(art.center.x - big * 0.5f, art.center.y - big * 0.5f, big, big);
            bool useLogo = logo != null && r.Spotify;
            VPut(p.ArtLogo, mid, logo, new Color(1f, 1f, 1f, 0.9f), useLogo, a);
            VPut(p.Badge, mid, circleTex, c, !useLogo, a);
            TPut(p.Letter, r.Letter, mid, 28f, Color.white, TextAlignmentOptions.Center, !useLogo, a);

            Color artistCol = new Color(0.86f, 0.87f, 0.90f, 1f);
            Color dimCol = new Color(0.58f, 0.60f, 0.66f, 1f);
            TPut(p.Title, r.Title, new Rect(TextX, 14f, TextW, 24f), 16f, Color.white, TextAlignmentOptions.Left, true, a);
            TPut(p.Artist, r.Artist, new Rect(TextX, 39f, TextW, 20f), 13f, artistCol, TextAlignmentOptions.Left, true, a);
            string line = r.Source.Length == 0 ? "" : (r.Playing ? r.Source : r.Source + " - paused");
            TPut(p.Source, line, new Rect(TextX, 60f, TextW, 18f), 11f, dimCol, TextAlignmentOptions.Left, line.Length > 0, a);

            const float psz = 26f;
            var sr = new Rect(BtnCenterX0 - psz * 0.5f, BtnCenterY - psz * 0.5f, psz, psz);
            VPut(p.State, sr, r.Playing ? iconPlay : iconPause, new Color(1f, 1f, 1f, 0.8f), true, a);

            bool bar = r.Dur > 0.5f;
            float pos = r.Pos();
            float fw = Mathf.Max(4f, TrackW * Mathf.Clamp01(pos / Mathf.Max(r.Dur, 0.001f)));
            Color fill = Color.Lerp(new Color(0.72f, 0.72f, 0.74f, 1f), Color.Lerp(c, Color.white, 0.2f), r.Playing ? 1f : 0f);
            VPut(p.Track, new Rect(TextX, BarY, TrackW, 4f), trackTex, new Color(1f, 1f, 1f, 0.14f), bar, a);
            VPut(p.Fill, new Rect(TextX, BarY, fw, 4f), trackTex, fill, bar, a);
            var dimWhite = new Color(1f, 1f, 1f, 0.55f);
            TPut(p.Pos, Fmt(pos), new Rect(TextX, BarY + 6f, 60f, 14f), 10f, dimWhite, TextAlignmentOptions.Left, bar, a);
            TPut(p.Dur, Fmt(r.Dur), new Rect(Width - Pad - 60f, BarY + 6f, 60f, 14f), 10f, dimWhite, TextAlignmentOptions.Right, bar, a);
        }

        // finding other players' rigs goes through reflection since member names change between game updates
        void ScanRigs()
        {
            nextRigScan = Time.unscaledTime + 2f;
            if (rigType == null) rigType = FindType("VRRig");
            if (rigType == null) { nextRigScan = Time.unscaledTime + 10f; return; }

            rigs.Clear();
            foreach (var o in UnityEngine.Object.FindObjectsOfType(rigType))
            {
                int actor = ActorOf(o);
                if (actor >= 0) rigs[actor] = o;
            }
        }

        static Type? FindType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type? t = asm.GetType(name, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        static object? Member(object o, string name)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type? t = o.GetType(); t != null; t = t.BaseType)
            {
                try
                {
                    var fi = t.GetField(name, f);
                    if (fi != null) return fi.GetValue(o);
                    var pi = t.GetProperty(name, f);
                    if (pi != null && pi.CanRead && pi.GetIndexParameters().Length == 0) return pi.GetValue(o, null);
                }
                catch { return null; }
            }
            return null;
        }

        static int ActorOf(object rig)
        {
            foreach (var n in new[] { "OwningNetPlayer", "creator", "Creator", "netPlayer" })
            {
                object? owner = Member(rig, n);
                if (owner == null) continue;
                object? a = Member(owner, "ActorNumber") ?? Member(owner, "actorNumber");
                if (a is int i) return i;
            }
            object? pv = Member(rig, "photonView");
            if (pv != null)
            {
                if (Member(pv, "OwnerActorNr") is int j) return j;
                object? owner = Member(pv, "Owner");
                if (owner != null && Member(owner, "ActorNumber") is int k) return k;
            }
            return -1;
        }

        static Transform? HandOf(object rig)
        {
            var direct = Member(rig, "leftHandTransform") as Transform;
            if (direct != null) return direct;

            object? map = Member(rig, "leftHand");
            if (map is Transform mt) return mt;
            if (map != null)
            {
                var target = Member(map, "rigTarget") as Transform;
                if (target != null) return target;
            }
            return null;
        }

        void DiagnoseRigs(int actor)
        {
            rigDiagDone = true;
            var sb = new StringBuilder();
            sb.Append("no left hand for actor ").Append(actor).Append(", rigs found: ").Append(rigs.Count);
            if (rigType == null) sb.Append(" (VRRig type not found)");
            else
            {
                sb.Append(". VRRig members that might matter: ");
                const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var fi in rigType.GetFields(f))
                    if (Looks(fi.Name)) sb.Append(fi.FieldType.Name).Append(' ').Append(fi.Name).Append(", ");
                foreach (var pi in rigType.GetProperties(f))
                    if (Looks(pi.Name)) sb.Append(pi.PropertyType.Name).Append(' ').Append(pi.Name).Append(", ");
            }
            Logger.LogWarning(sb.ToString());
        }

        static bool Looks(string n)
        {
            n = n.ToLowerInvariant();
            return n.Contains("hand") || n.Contains("owner") || n.Contains("creator") || n.Contains("netplayer") || n.Contains("photonview");
        }
    }
}
