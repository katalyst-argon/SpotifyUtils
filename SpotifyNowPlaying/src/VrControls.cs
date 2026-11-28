using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.XR;

namespace SpotifyNowPlaying
{
    internal partial class Plugin
    {
        bool vrVolDrag, vrVolByTrig, vrIconHover;
        InputDevice devL, devR;
        float nextDevRefresh;
        bool vrWasTrig, vrSeekByTrig, legacyKeyBroken;
        float vrArmedUntil;
        readonly List<InputDevice> devTmp = new List<InputDevice>();
        bool altWas;
        float nextCamSearch, lastToggleAt = -10f;

        void RefreshDevices()
        {
            if (devL.isValid && devR.isValid) return;
            if (Time.unscaledTime < nextDevRefresh) return;
            nextDevRefresh = Time.unscaledTime + 1f;
            if (!devL.isValid) devL = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (!devR.isValid) devR = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        }

        Type? pollerType;
        object? poller;
        MemberInfo? pollerX;
        float nextPollerFind;
        bool pollerBroken, kbBroken;

        bool ReadPollerX()
        {
            if (pollerBroken) return false;
            try
            {
                if (poller is UnityEngine.Object uo && uo == null) poller = null;
                if (poller == null)
                {
                    if (Time.unscaledTime < nextPollerFind) return false;
                    nextPollerFind = Time.unscaledTime + 2f;

                    if (pollerType == null)
                    {
                        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                        {
                            Type? t = null;
                            try { t = asm.GetType("ControllerInputPoller", false); } catch { }
                            if (t != null) { pollerType = t; break; }
                        }
                        if (pollerType == null) { nextPollerFind = Time.unscaledTime + 10f; return false; }
                    }

                    var statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;
                    foreach (var name in new[] { "instance", "Instance" })
                    {
                        var f = pollerType.GetField(name, statics);
                        if (f != null) { poller = f.GetValue(null); if (poller != null) break; }
                        var pr = pollerType.GetProperty(name, statics);
                        if (pr != null) { poller = pr.GetValue(null, null); if (poller != null) break; }
                    }
                    if (poller == null) return false;

                    var inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    pollerX = (MemberInfo?)pollerType.GetField("leftControllerPrimaryButton", inst)
                              ?? pollerType.GetProperty("leftControllerPrimaryButton", inst);
                }

                if (pollerX is FieldInfo fi) return (bool)fi.GetValue(poller)!;
                if (pollerX is PropertyInfo pi) return (bool)pi.GetValue(poller, null)!;
            }
            catch (Exception e)
            {
                pollerBroken = true;
                Logger.LogWarning("controller poller read failed: " + e.Message);
            }
            return false;
        }

        bool ReadAltToggle()
        {
            bool v;
            try { if (devL.TryGetFeatureValue(CommonUsages.primaryButton, out v) && v) return true; } catch { }
            try
            {
                devTmp.Clear();
                InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Left | InputDeviceCharacteristics.Controller, devTmp);
                for (int i = 0; i < devTmp.Count; i++)
                    if (devTmp[i].TryGetFeatureValue(CommonUsages.primaryButton, out v) && v) return true;
            }
            catch { }
            return ReadPollerX();
        }

        void Buzz(XRNode node, float amp, float dur)
        {
            try
            {
                InputDevice d = node == XRNode.LeftHand ? devL : devR;
                if (d.isValid) d.SendHapticImpulse(0u, amp, dur);
            }
            catch { }
        }

        bool vrToggleRequested, vrLoggedNoHands;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool KbLPressed()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && kb.lKey.wasPressedThisFrame;
        }

        void ToggleVrKey(string source)
        {
            if (Time.unscaledTime - lastKeyToggleAt < 0.35f) return;
            lastKeyToggleAt = Time.unscaledTime;
            ToggleVr(source);
        }

        float lastKeyToggleAt = -10f;

        void ToggleVr(string source)
        {
            if (vrFailed) { Logger.LogWarning("VR panel is disabled because its build failed (see earlier error)"); return; }
            vrVisible = !vrVisible;
            lastToggleAt = Time.unscaledTime;
            Logger.LogInfo("VR panel " + (vrVisible ? "ON" : "OFF") + " (" + source + ")");
            if (vrVisible) { if (!vrBuilt) BuildVr(); vrSnap = true; }
            if (vrBuilt) Buzz(XRNode.LeftHand, 0.3f, 0.05f);
        }

        void VrPoke(Transform hand)
        {
            if (vrContent == null) return;
            float now = Time.unscaledTime;
            Vector3 lp = vrContent.InverseTransformPoint(hand.position);
            float zM = lp.z * vrContent.lossyScale.x;
            Vector2 pt = new Vector2(lp.x + Width * 0.5f, -lp.y + Height * 0.5f);

            bool active = hasSession && !string.IsNullOrEmpty(title);
            bool hoverZone = active && zM > -0.12f && zM < 0.08f;
            bool touch = active && zM > -0.03f && zM < 0.10f;
            if (zM < -0.04f) vrArmedUntil = now + 0.5f;

            Btn hov = Btn.None;
            if (hoverZone)
            {
                if (VrPlayHit.Contains(pt)) hov = Btn.Play;
                else if (VrPrevHit.Contains(pt)) hov = Btn.Prev;
                else if (VrNextHit.Contains(pt)) hov = Btn.Next;
            }
            vrHover = hov;
            bool vs = VolShown;
            bool iconHover = vs && hoverZone && hov == Btn.None && VrVolIconHit.Contains(pt);
            bool volHover = vs && hoverZone && hov == Btn.None && !iconHover && VrVolBarHit.Contains(pt);
            vrIconHover = iconHover;
            bool barHover = hoverZone && hov == Btn.None && !iconHover && !volHover && durSec > 0.5f && VrBarHit.Contains(pt);

            bool trig = false;
            if (devR.isValid) devR.TryGetFeatureValue(CommonUsages.triggerButton, out trig);
            bool trigRising = trig && !vrWasTrig;
            vrWasTrig = trig;

            bool pokeRising = touch && !vrWasTouch && now < vrArmedUntil;

            if (hov != Btn.None && now > vrCooldown && (pokeRising || trigRising))
            {
                FireButton(hov);
                vrCooldown = now + 0.25f;
                vrArmedUntil = 0f;
                Buzz(XRNode.RightHand, 0.5f, 0.08f);
            }
            else if (!vrVolDrag && iconHover && now > vrCooldown && (pokeRising || trigRising))
            {
                ToggleMute();
                vrCooldown = now + 0.25f;
                vrArmedUntil = 0f;
                Buzz(XRNode.RightHand, 0.5f, 0.08f);
            }
            else if (!vrVolDrag && !vrSeeking && volHover && (pokeRising || trigRising))
            {
                vrVolDrag = true;
                vrVolByTrig = trigRising && !pokeRising;
                SetVol(VolAt(pt.x), true);
                Buzz(XRNode.RightHand, 0.25f, 0.04f);
            }
            else if (!vrSeeking && !vrVolDrag && barHover && (pokeRising || trigRising))
            {
                vrSeeking = true;
                vrSeekByTrig = trigRising && !pokeRising;
                vrSeekFrac = SeekAt(pt.x);
                Buzz(XRNode.RightHand, 0.25f, 0.04f);
            }

            if (vrSeeking)
            {
                bool held = vrSeekByTrig ? (trig && hoverZone) : touch;
                if (held) vrSeekFrac = SeekAt(pt.x);
                else
                {
                    vrSeeking = false;
                    SeekTo(vrSeekFrac);
                    Buzz(XRNode.RightHand, 0.4f, 0.06f);
                }
            }
            if (vrVolDrag)
            {
                bool volHeld = vrVolByTrig ? (trig && hoverZone) : touch;
                if (volHeld) SetVol(VolAt(pt.x), false);
                else
                {
                    vrVolDrag = false;
                    SetVol(vol, true);
                    Buzz(XRNode.RightHand, 0.4f, 0.06f);
                }
            }
            vrWasTouch = touch;
        }
    }
}
