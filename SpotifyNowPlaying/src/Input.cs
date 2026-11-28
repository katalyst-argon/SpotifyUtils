using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        Vector2 panelPx = new Vector2(-1f, -1f);
        bool dragging;
        Vector2 dragOffset;
        bool seeking;
        float seekFrac;
        Btn pressedBtn = Btn.None;
        Vector2 mouseLocal = new Vector2(-9999f, -9999f);
        float holdPosUntil, holdPlayUntil;

        Vector2 PanelPoints(float s)
        {
            Vector2 px = panelPx;
            if (px.x < 0f || px.y < 0f) px = new Vector2(Margin * s, Margin * s);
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

        Rect RectOf(Btn b)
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
                    SendCommand("prev");
                    break;
                case Btn.Next:
                    SendCommand("next");
                    break;
                case Btn.Play:
                    SendCommand("toggle");
                    playing = !playing;
                    holdPlayUntil = Time.unscaledTime + 1.0f;
                    break;
            }
        }

        void HandleInput(Event ev, float s)
        {
            Vector2 pp = PanelPoints(s);
            Vector2 m = ev.mousePosition / s;
            Vector2 lm = m - pp;
            bool inBox = new Rect(0f, 0f, Width, Height).Contains(lm);
            bool active = hasSession && !string.IsNullOrEmpty(title);

            if (ev.type == EventType.ScrollWheel && inBox && active && VolShown)
            {
                SetVol(vol - ev.delta.y * 0.04f, true);
                ev.Use();
                return;
            }

            if (ev.type == EventType.MouseDown && inBox && appear > 0.95f)
            {
                // right click puts the panel back in the corner
                if (ev.button == 1)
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
                    if (VolShown && VolIconHit.Contains(lm)) { ToggleMute(); ev.Use(); return; }
                    if (VolShown && VolBarHit.Contains(lm)) { volDragging = true; SetVol(VolAt(lm.x), true); ev.Use(); return; }
                    if (PlayRect.Contains(lm)) { pressedBtn = Btn.Play; ev.Use(); return; }
                    if (PrevRect.Contains(lm)) { pressedBtn = Btn.Prev; ev.Use(); return; }
                    if (NextRect.Contains(lm)) { pressedBtn = Btn.Next; ev.Use(); return; }
                }

                dragging = true;
                dragOffset = lm;
                ev.Use();
                return;
            }

            if (ev.type == EventType.MouseDrag)
            {
                if (volDragging) { SetVol(VolAt(lm.x), false); ev.Use(); }
                else if (seeking) { seekFrac = SeekAt(lm.x); ev.Use(); }
                else if (dragging) { SetPanelPoints(m - dragOffset, s); ev.Use(); }
                return;
            }

            if (ev.rawType == EventType.MouseUp && ev.button == 0)
            {
                if (volDragging) { volDragging = false; SetVol(vol, true); }
                else if (seeking) CommitSeek();
                else if (dragging) { dragging = false; SavePosition(); }
                else if (pressedBtn != Btn.None)
                {
                    if (RectOf(pressedBtn).Contains(lm)) FireButton(pressedBtn);
                    pressedBtn = Btn.None;
                }
                if (ev.type == EventType.MouseUp) ev.Use();
            }
        }
    }
}
