using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        const float Width = 392f;
        const float Height = 142f;
        const float Margin = 18f;
        const float Pad = 12f;
        const float ArtSize = 108f;
        const float ArtY = (Height - ArtSize) * 0.5f;
        const float CornerPanel = 22f;
        const float CornerArt = 14f;
        const float ShadowPad = 18f;
        const float ScrollSpeed = 35f;
        const float ScrollGap = 40f;
        const float ScrollPause = 1.5f;
        const float TextX = Pad + ArtSize + 14f;
        const float TextW = Width - Pad - TextX;
        const float TrackW = TextW;
        const float BarY = 118f;
        const float BtnCenterY = 91f;
        const float BtnCenterX0 = TextX + TextW * 0.5f;
        const float BtnCenterXVol = TextX + 72f;
        const float VolIconX = 288f, VolIconSz = 16f;
        const float VolX = 312f, VolW = 64f;
        const float BtnGap = 56f;
        const int Ss = 2;
        float btnCx = BtnCenterX0;
        Rect PlayRect { get { return new Rect(btnCx - 19f, BtnCenterY - 19f, 38f, 38f); } }
        Rect PrevRect { get { return new Rect(btnCx - BtnGap - 16f, BtnCenterY - 16f, 32f, 32f); } }
        Rect NextRect { get { return new Rect(btnCx + BtnGap - 16f, BtnCenterY - 16f, 32f, 32f); } }
        static readonly Rect VolBarHit = new Rect(VolX - 6f, BtnCenterY - 10f, VolW + 12f, 20f);
        static readonly Rect VolIconHit = new Rect(VolIconX - 4f, BtnCenterY - 10f, VolIconSz + 8f, 20f);
        static readonly Rect BarHit = new Rect(TextX - 6f, BarY - 8f, TrackW + 12f, 16f);
        static readonly Color SpotifyGreen = new Color32(0x1D, 0xB9, 0x54, 255);
        static readonly Color BodyColor = new Color(0.070f, 0.075f, 0.088f, 0.96f);
        enum Btn { None, Prev, Play, Next }
        static readonly Rect VrBarHit = new Rect(TextX - 10f, BarY - 16f, TrackW + 20f, 32f);
        const float VrPad = 10f;
        Rect VrPlayHit { get { Rect r = PlayRect; return new Rect(r.x - VrPad, r.y - VrPad, r.width + VrPad * 2f, r.height + VrPad * 2f); } }
        Rect VrPrevHit { get { Rect r = PrevRect; return new Rect(r.x - VrPad, r.y - VrPad, r.width + VrPad * 2f, r.height + VrPad * 2f); } }
        Rect VrNextHit { get { Rect r = NextRect; return new Rect(r.x - VrPad, r.y - VrPad, r.width + VrPad * 2f, r.height + VrPad * 2f); } }
        static readonly Rect VrVolBarHit = new Rect(VolX - 10f, BtnCenterY - 14f, VolW + 20f, 28f);
        static readonly Rect VrVolIconHit = new Rect(VolIconX - 6f, BtnCenterY - 14f, VolIconSz + 12f, 28f);
    }
}
