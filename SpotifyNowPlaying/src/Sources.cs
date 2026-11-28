using System;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        string app = "";
        string srcName = "Spotify", srcLetter = "S";
        Color srcColor = SpotifyGreen;
        bool srcSpotify = true;
        const string HintText = "Play something in a media app";

        static readonly string[][] KnownApps =
        {
            new[] { "spotify",      "Spotify",       "1DB954" },
            new[] { "soundcloud",   "SoundCloud",    "FF5500" },
            new[] { "applemusic",   "Apple Music",   "FA243C" },
            new[] { "apple music",  "Apple Music",   "FA243C" },
            new[] { "itunes",       "iTunes",        "FA243C" },
            new[] { "youtubemusic", "YouTube Music", "FF0033" },
            new[] { "youtube",      "YouTube",       "FF0000" },
            new[] { "tidal",        "Tidal",         "20D0D8" },
            new[] { "deezer",       "Deezer",        "A238FF" },
            new[] { "amazonmusic",  "Amazon Music",  "25D1DA" },
            new[] { "amazon music", "Amazon Music",  "25D1DA" },
            new[] { "pandora",      "Pandora",       "3668FF" },
            new[] { "plexamp",      "Plexamp",       "E5A00D" },
            new[] { "zunemusic",    "Groove Music",  "E8318A" },
            new[] { "vlc",          "VLC",           "FF8800" },
            new[] { "foobar",       "foobar2000",    "8A8A95" },
            new[] { "musicbee",     "MusicBee",      "D9A21B" },
            new[] { "winamp",       "Winamp",        "E8B000" },
            new[] { "msedge",       "Edge",          "4C8DFF" },
            new[] { "chrome",       "Chrome",        "4C8DFF" },
            new[] { "firefox",      "Firefox",       "4C8DFF" },
            new[] { "brave",        "Brave",         "4C8DFF" },
            new[] { "opera",        "Opera",         "4C8DFF" },
            new[] { "vivaldi",      "Vivaldi",       "4C8DFF" },
        };

        static Color HexColor(string hex)
        {
            return new Color32(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16), 255);
        }

        void ApplySource(string id)
        {
            string l = (id ?? "").ToLowerInvariant();
            string name = "", hex = "9A8CFF";
            foreach (var k in KnownApps)
                if (l.Contains(k[0])) { name = k[1]; hex = k[2]; break; }

            // unknown app, make a name out of the id
            if (name.Length == 0)
            {
                string n = id ?? "";
                int bang = n.IndexOf('!'); if (bang > 0) n = n.Substring(0, bang);
                int us = n.IndexOf('_'); if (us > 0) n = n.Substring(0, us);
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                int dot = n.LastIndexOf('.'); if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
                name = n.Length > 0 ? n : "Media";
            }

            srcName = name;
            srcLetter = name.Substring(0, 1).ToUpperInvariant();
            srcColor = HexColor(hex);
            srcSpotify = l.Contains("spotify");
        }
    }
}
