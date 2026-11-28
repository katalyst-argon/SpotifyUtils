using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        GUIStyle titleStyle = null!, artistStyle = null!, albumStyle = null!, fallbackStyle = null!, hintStyle = null!, timeStyle = null!, timeRightStyle = null!, badgeStyle = null!;
        bool stylesBuilt;

        class Marquee
        {
            public string Text = "";
            public float Width;
            public float T;
        }

        readonly Marquee titleM = new Marquee(), artistM = new Marquee(), albumM = new Marquee();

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

            badgeStyle = new GUIStyle(titleStyle) { fontSize = 14, alignment = TextAnchor.MiddleCenter };
            badgeStyle.normal.textColor = Color.white;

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
            if (kev.type == EventType.KeyDown && kev.keyCode == KeyCode.L) { vrToggleRequested = true; kev.Use(); }

            if (!cfgDesktop.Value) return;
            Event ev = Event.current;
            float s = Mathf.Clamp(cfgScale.Value, 0.5f, 3f);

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
            float e = appear * appear * (3f - 2f * appear);
            ga = e;
            var box = new Rect(pp.x, pp.y + (1f - e) * -14f, Width, Height);
            float logoSz = Mathf.Clamp(cfgLogo.Value, 12f, 64f);

            SetCol(new Color(0f, 0f, 0f, 0.55f));
            Tex(new Rect(box.x - ShadowPad, box.y - ShadowPad + 6f, Width + ShadowPad * 2f, Height + ShadowPad * 2f), shadowTex);

            SetCol(BodyColor);
            Tex(box, panelTex);

            SetCol(accent, 0.55f);
            Tex(box, gradTex);

            SetCol(Color.Lerp(accent, Color.white, 0.15f), dragging ? 0.95f : 0.60f);
            Tex(box, ringTex);

            var art = new Rect(box.x + Pad, box.y + ArtY, ArtSize, ArtSize);
            SetCol(new Color(0f, 0f, 0f, 0.45f));
            Tex(new Rect(art.x - ShadowPad, art.y - ShadowPad + 4f, ArtSize + ShadowPad * 2f, ArtSize + ShadowPad * 2f), artShadowTex);

            SetCol(new Color(1f, 1f, 1f, 0.07f));
            Tex(art, artMaskTex);
            if (logo != null && srcSpotify)
            {
                const float ph = 44f;
                SetCol(Color.white, 0.30f);
                GUI.DrawTexture(new Rect(art.center.x - ph * 0.5f, art.center.y - ph * 0.5f, ph, ph), logo, ScaleMode.ScaleToFit, true);
            }

            if (coverTex != null && hasSession)
            {
                float dim = Mathf.Lerp(0.5f, 1f, playT);
                SetCol(new Color(dim, dim, dim, 1f), coverFade);
                Tex(art, coverTex);
            }

            var logoRect = new Rect(box.xMax - Pad - logoSz + 2f, box.y + 8f, logoSz, logoSz);
            if (logo != null && srcSpotify)
            {
                SetCol(Color.white);
                GUI.DrawTexture(logoRect, logo, ScaleMode.ScaleToFit, true);
            }
            else
            {
                SetCol(srcColor);
                Tex(logoRect, circleTex);
                SetCol(Color.white);
                badgeStyle.fontSize = Mathf.Max(8, (int)(logoSz * 0.5f));
                GUI.Label(logoRect, srcLetter, badgeStyle);
            }

            float textX = box.x + TextX;
            float textR = box.xMax - Pad;
            SetCol(Color.white);

            if (!hasSession || string.IsNullOrEmpty(title))
            {
                GUI.Label(new Rect(textX, box.y + 46f, TextW - logoSz - 8f, 24f), "Nothing playing", fallbackStyle);
                GUI.Label(new Rect(textX, box.y + 70f, TextW, 18f), HintText, hintStyle);
                return;
            }

            DrawMarquee(new Rect(textX, box.y + 11f, TextW - logoSz - 8f, 24f), title, titleStyle, titleM);
            DrawMarquee(new Rect(textX, box.y + 35f, TextW, 20f), artist, artistStyle, artistM);
            if (!string.IsNullOrEmpty(album))
                DrawMarquee(new Rect(textX, box.y + 55f, TextW - 28f, 18f), album, albumStyle, albumM);

            DrawEq(textR - 18f, box.y + 71f);

            Vector2 lm = mouseLocal;
            bool free = !dragging && !seeking;
            DrawSideButton(box, PrevRect, iconPrev, free && PrevRect.Contains(lm), pressedBtn == Btn.Prev);
            DrawSideButton(box, NextRect, iconNext, free && NextRect.Contains(lm), pressedBtn == Btn.Next);
            DrawPlayButton(box, free && PlayRect.Contains(lm), pressedBtn == Btn.Play);

            if (VolShown) DrawVolume(box, free);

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

        void DrawVolume(Rect box, bool free)
        {
            Vector2 lm = mouseLocal;
            bool hoverIcon = free && !volDragging && VolIconHit.Contains(lm);
            bool hoverBar = volDragging || (free && VolBarHit.Contains(lm));
            float cy = box.y + BtnCenterY;

            Texture2D ic = vol < 0.005f ? iconMute : vol < 0.5f ? iconVolLow : iconVolHigh;
            SetCol(Color.white, hoverIcon ? 1f : 0.75f);
            Tex(new Rect(box.x + VolIconX, cy - VolIconSz * 0.5f, VolIconSz, VolIconSz), ic);

            var track = new Rect(box.x + VolX, cy - 2f, VolW, 4f);
            SetCol(new Color(1f, 1f, 1f, hoverBar ? 0.22f : 0.14f));
            Tex(track, volTrackTex);

            float fw = Mathf.Max(4f, VolW * vol);
            Color fill = Color.Lerp(new Color(0.72f, 0.72f, 0.74f, 1f), Color.Lerp(accent, Color.white, 0.2f), playT);
            GUI.BeginGroup(new Rect(track.x, track.y, fw, 4f));
            SetCol(fill);
            Tex(new Rect(0f, 0f, VolW, 4f), volTrackTex);
            GUI.EndGroup();

            float kr = hoverBar ? 6f : 4f;
            SetCol(Color.white);
            Tex(new Rect(track.x + fw - kr, cy - kr, kr * 2f, kr * 2f), knobTex);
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

            const float isz = 20f;
            var ir = new Rect(c.x - isz * 0.5f, c.y - isz * 0.5f, isz, isz);
            Color ink = new Color(0.07f, 0.075f, 0.088f, 1f);
            SetCol(ink, 1f - playT);
            Tex(ir, iconPlay);
            SetCol(ink, playT);
            Tex(ir, iconPause);
        }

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

        void DrawMarquee(Rect rect, string text, GUIStyle style, Marquee m)
        {
            if (text != m.Text)
            {
                m.Text = text;
                m.T = 0f;
                m.Width = style.CalcSize(new GUIContent(text)).x;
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
