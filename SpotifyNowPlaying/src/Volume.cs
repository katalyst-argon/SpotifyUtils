using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        float vol = 0.5f, volBeforeMute = 0.5f, holdVolUntil, nextVolSend;
        bool volAvail, volDragging;
        bool VolShown { get { return cfgVolSlider.Value && srcSpotify && volAvail && hasSession && !string.IsNullOrEmpty(title); } }

        static float VolAt(float localX)
        {
            return Mathf.Clamp01((localX - VolX) / VolW);
        }

        void SetVol(float f, bool force)
        {
            vol = Mathf.Clamp01(f);
            // helper reading lags behind, ignore it for a bit
            holdVolUntil = Time.unscaledTime + 1.5f;
            if (force || Time.unscaledTime >= nextVolSend)
            {
                nextVolSend = Time.unscaledTime + 0.08f;
                SendCommand("vol:" + (int)Mathf.Round(vol * 100f));
            }
        }

        void ToggleMute()
        {
            PlayClick();
            if (vol > 0.01f) { volBeforeMute = vol; SetVol(0f, true); }
            else SetVol(volBeforeMute > 0.01f ? volBeforeMute : 0.5f, true);
        }
    }
}
