using System;
using System.Text;
using UnityEngine;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        AudioSource? audioSrc;
        AudioClip? clickClip;

        void SetupSound()
        {
            try
            {
                byte[]? wav = ReadResource("Wii_button_sound.wav");
                if (wav == null) return;
                clickClip = LoadWav(wav, "SNP_click");
                if (clickClip == null) { Logger.LogWarning("Click sound could not be decoded"); return; }

                audioSrc = gameObject.AddComponent<AudioSource>();
                audioSrc.playOnAwake = false;
                audioSrc.spatialBlend = 0f;
                audioSrc.ignoreListenerPause = true;
                audioSrc.priority = 0;
            }
            catch (Exception e) { Logger.LogWarning("Sound setup failed: " + e.Message); }
        }

        static AudioClip? LoadWav(byte[] b, string name)
        {
            if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return null;
            int pos = 12, channels = 0, rate = 0, bits = 0, dataStart = -1, dataLen = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                int body = pos + 8;
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(b, body + 2);
                    rate = BitConverter.ToInt32(b, body + 4);
                    bits = BitConverter.ToInt16(b, body + 14);
                }
                else if (id == "data")
                {
                    dataStart = body;
                    dataLen = Mathf.Min(size < 0 ? int.MaxValue : size, b.Length - body);
                    break;
                }
                if (size < 0) break;
                pos = body + size + (size & 1);
            }
            if (bits != 16 || channels < 1 || rate <= 0 || dataStart < 0) return null;
            int frames = dataLen / 2 / channels;
            if (frames <= 0) return null;
            var f = new float[frames * channels];
            for (int i = 0; i < f.Length; i++) f[i] = BitConverter.ToInt16(b, dataStart + i * 2) / 32768f;
            AudioClip clip = AudioClip.Create(name, frames, channels, rate, false);
            clip.SetData(f, 0);
            return clip;
        }

        void PlayClick()
        {
            float v = Mathf.Clamp01(cfgVolume.Value);
            if (clickClip == null || audioSrc == null || v <= 0f) return;
            audioSrc.PlayOneShot(clickClip, v);
        }
    }
}
