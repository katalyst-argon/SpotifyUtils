using System;
using TMPro;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        class VrQuad { public GameObject Go = null!; public Material Mat = null!; public Transform T = null!; public Vector3 Pos, Scale; public Color Col; public Texture? Tex; public bool Init; }
        class VrText { public GameObject Go = null!; public TextMeshPro Tmp = null!; public string Text = ""; public float Pts; public Color Col; public TextAlignmentOptions Align; public Vector2 Size; public Vector3 Pos; public bool Init; }
        bool vrBuilt, vrFailed, vrVisible, vrWasTouch, vrSeeking, vrSnap = true, vrErrLogged;
        float vrT, vrSeekFrac, vrCooldown, vrUnitsPerFont = 0.1f;
        Btn vrHover = Btn.None;
        Transform? vrRoot, vrContent;
        Shader? vrShader;
        Mesh? quadMesh;

        VrQuad qShadow = null!, qBody = null!, qGrad = null!, qRing = null!, qArtShadow = null!, qArtMask = null!, qArtLogo = null!,
               qCover = null!, qLogo = null!, qBadge = null!, qPrev = null!, qNext = null!, qPlayBg = null!, qPlayIcon = null!, qPauseIcon = null!,
               qTrack = null!, qFill = null!, qKnob = null!,
               qVolIcon = null!, qVolTrack = null!, qVolFill = null!, qVolKnob = null!;

        readonly VrQuad[] qEq = new VrQuad[4];
        VrText tTitle = null!, tArtist = null!, tAlbum = null!, tPos = null!, tDur = null!, tNone = null!, tHint = null!, tBadge = null!;
        Camera? camCache;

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

        VrQuad VQ(int order) { return MakeQuad(vrContent!, order); }

        VrText VT(FontStyles style) { return MakeText(vrContent!, style, true); }

        VrQuad MakeQuad(Transform parent, int order)
        {
            var go = new GameObject("SNP_q" + order);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = quadMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var mat = new Material(vrShader);
            mat.renderQueue = 3000 + order;
            mr.sharedMaterial = mat;
            go.SetActive(false);
            return new VrQuad { Go = go, Mat = mat, T = go.transform };
        }

        VrText MakeText(Transform parent, FontStyles style, bool rich)
        {
            var go = new GameObject("SNP_t");
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshPro>();
            tmp.richText = rich;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.fontStyle = style;
            tmp.text = "";
            tmp.fontMaterial.renderQueue = 3100;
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
                quadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                quadMesh.RecalculateBounds();

                var rootGo = new GameObject("SpotifyNowPlaying_VR");
                DontDestroyOnLoad(rootGo);
                vrRoot = rootGo.transform;
                var cGo = new GameObject("content");
                cGo.transform.SetParent(vrRoot, false);
                vrContent = cGo.transform;

                int o = 0;
                qShadow = VQ(o++); qBody = VQ(o++); qGrad = VQ(o++); qRing = VQ(o++);
                qArtShadow = VQ(o++); qArtMask = VQ(o++); qArtLogo = VQ(o++); qCover = VQ(o++); qLogo = VQ(o++); qBadge = VQ(o++);
                for (int i = 0; i < qEq.Length; i++) qEq[i] = VQ(o++);
                qPrev = VQ(o++); qNext = VQ(o++); qPlayBg = VQ(o++); qPlayIcon = VQ(o++); qPauseIcon = VQ(o++);
                qTrack = VQ(o++); qFill = VQ(o++); qKnob = VQ(o++);
                qVolIcon = VQ(o++); qVolTrack = VQ(o++); qVolFill = VQ(o++); qVolKnob = VQ(o++);

                tTitle = VT(FontStyles.Bold); tArtist = VT(FontStyles.Normal); tAlbum = VT(FontStyles.Normal);
                tPos = VT(FontStyles.Normal); tDur = VT(FontStyles.Normal); tNone = VT(FontStyles.Normal); tHint = VT(FontStyles.Normal); tBadge = VT(FontStyles.Bold);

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

        void VPut(VrQuad q, Rect r, Texture2D? tex, Color c, bool on, float alpha = -1f)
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
            var col = new Color(c.r, c.g, c.b, c.a * (alpha < 0f ? vrT : alpha));
            if (!q.Init || !Near(col, q.Col)) { q.Mat.color = col; q.Col = col; }
            q.Init = true;
        }

        void TPut(VrText t, string text, Rect r, float pts, Color c, TextAlignmentOptions align, bool on, float alpha = -1f)
        {
            if (!on)
            {
                if (t.Go.activeSelf) t.Go.SetActive(false);
                return;
            }
            if (!t.Go.activeSelf) t.Go.SetActive(true);
            TextMeshPro tmp = t.Tmp;

            if (!t.Init || t.Text != text) { tmp.text = text; t.Text = text; }
            if (!t.Init || Mathf.Abs(t.Pts - pts) > 0.001f) { tmp.fontSize = pts * 1.2f / vrUnitsPerFont; t.Pts = pts; }
            var col = new Color(c.r, c.g, c.b, c.a * (alpha < 0f ? vrT : alpha));
            if (!t.Init || !Near(col, t.Col)) { tmp.color = col; t.Col = col; }
            if (!t.Init || t.Align != align) { tmp.alignment = align; t.Align = align; }
            var size = new Vector2(r.width, r.height);
            if (!t.Init || (size - t.Size).sqrMagnitude > 1e-4f) { tmp.rectTransform.sizeDelta = size; t.Size = size; }
            var pos = new Vector3(r.center.x - Width * 0.5f, -(r.center.y - Height * 0.5f), 0f);
            if (!t.Init || (pos - t.Pos).sqrMagnitude > 1e-4f) { tmp.rectTransform.localPosition = pos; t.Pos = pos; }
            t.Init = true;
        }

        void LateUpdate()
        {
            try { UpdateVr(); }
            catch (Exception e)
            {
                if (!vrErrLogged) { vrErrLogged = true; Logger.LogError("VR panel error: " + e); }
            }
            try { UpdateRemotes(); }
            catch (Exception e)
            {
                if (!netErrLogged) { netErrLogged = true; Logger.LogError("remote panels error: " + e); }
            }
        }

        void UpdateVr()
        {
            float dt = Time.unscaledDeltaTime;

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

            try { RefreshDevices(); }
            catch (Exception ex)
            {
                if (!vrErrLogged) { vrErrLogged = true; Logger.LogError("input read error: " + ex); }
            }
            bool alt = false;
            try { alt = ReadAltToggle(); } catch { }
            // X on the left controller toggles the panel
            if (alt && !altWas && Time.unscaledTime - lastToggleAt > 0.3f) ToggleVr("X button");
            altWas = alt;
            if (!vrBuilt || vrRoot == null || vrContent == null) return;

            vrT = Mathf.MoveTowards(vrT, vrVisible ? 1f : 0f, dt * 5f);
            if (vrT <= 0.001f)
            {
                if (vrRoot.gameObject.activeSelf) vrRoot.gameObject.SetActive(false);
                vrWasTouch = false; vrSeeking = false; vrWasTrig = false; vrVolDrag = false;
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
            VPut(qArtLogo, new Rect(art.center.x - ph * 0.5f, art.center.y - ph * 0.5f, ph, ph), logo, new Color(1f, 1f, 1f, 0.30f), logo != null && srcSpotify);
            float dim = Mathf.Lerp(0.5f, 1f, playT);
            VPut(qCover, art, coverTex, new Color(dim, dim, dim, coverFade), coverTex != null && hasSession);
            var logoR = new Rect(Width - Pad - logoSz + 2f, 8f, logoSz, logoSz);
            bool useLogo = logo != null && srcSpotify;
            VPut(qLogo, logoR, logo, Color.white, useLogo);
            VPut(qBadge, logoR, circleTex, srcColor, !useLogo);
            TPut(tBadge, srcLetter, logoR, logoSz * 0.5f, Color.white, TextAlignmentOptions.Center, !useLogo);

            Color white = Color.white;
            Color artistCol = new Color(0.86f, 0.87f, 0.90f, 1f);
            Color albumCol = new Color(0.58f, 0.60f, 0.66f, 1f);

            TPut(tNone, "Nothing playing", new Rect(TextX, 46f, TextW - logoSz - 8f, 24f), 15f, new Color(0.85f, 0.86f, 0.90f, 1f), TextAlignmentOptions.Left, !active);
            TPut(tHint, HintText, new Rect(TextX, 70f, TextW, 18f), 12f, albumCol, TextAlignmentOptions.Left, !active);

            TPut(tTitle, title, new Rect(TextX, 11f, TextW - logoSz - 8f, 24f), 16f, white, TextAlignmentOptions.Left, active);
            TPut(tArtist, artist, new Rect(TextX, 35f, TextW, 20f), 13f, artistCol, TextAlignmentOptions.Left, active);
            TPut(tAlbum, album, new Rect(TextX, 55f, TextW - 28f, 18f), 11f, albumCol, TextAlignmentOptions.Left, active && !string.IsNullOrEmpty(album));

            float t = Time.unscaledTime;
            Color eqc = Color.Lerp(new Color(0.65f, 0.65f, 0.68f, 1f), Color.Lerp(accent, Color.white, 0.1f), playT);
            for (int i = 0; i < qEq.Length; i++)
            {
                float f1 = 0.5f + 0.5f * Mathf.Sin(t * (5.2f + i * 1.7f) + i * 1.9f);
                float f2 = 0.5f + 0.5f * Mathf.Sin(t * (3.1f + i * 0.9f) + i * 0.7f);
                float h = Mathf.Lerp(3f, 2f + 11f * Mathf.Lerp(f1, f2, 0.5f), playT);
                VPut(qEq[i], new Rect(Width - Pad - 18f + i * 5.5f, 71f - h, 3f, h), whiteTex, eqc, active);
            }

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

            bool vsh = active && VolShown;
            float vfw = Mathf.Max(4f, VolW * vol);
            Texture2D vic = vol < 0.005f ? iconMute : vol < 0.5f ? iconVolLow : iconVolHigh;
            VPut(qVolIcon, new Rect(VolIconX, BtnCenterY - VolIconSz * 0.5f, VolIconSz, VolIconSz), vic, new Color(1f, 1f, 1f, vrIconHover ? 1f : 0.75f), vsh);
            VPut(qVolTrack, new Rect(VolX, BtnCenterY - 2f, VolW, 4f), volTrackTex, new Color(1f, 1f, 1f, vrVolDrag ? 0.22f : 0.14f), vsh);
            VPut(qVolFill, new Rect(VolX, BtnCenterY - 2f, vfw, 4f), volTrackTex, fill, vsh);
            float vkr = vrVolDrag ? 6f : 4f;
            VPut(qVolKnob, new Rect(VolX + vfw - vkr, BtnCenterY - vkr, vkr * 2f, vkr * 2f), knobTex, Color.white, vsh);
        }
    }
}
