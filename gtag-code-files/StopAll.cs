using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace StopAll
{
    // Hold Ctrl and press S, T, O, P: every mod switches off until the game is restarted.
    [BepInPlugin("com.example.stopall", "StopAll", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        readonly float[] pressed = { -10f, -10f, -10f, -10f };
        bool stopped;
        float toastUntil;

        void Update()
        {
            var k = Keyboard.current;
            if (stopped || k == null) return;
            if (!k.ctrlKey.isPressed) { for (int i = 0; i < 4; i++) pressed[i] = -10f; return; }
            var keys = new[] { k.sKey, k.tKey, k.oKey, k.pKey };
            bool all = true;
            for (int i = 0; i < 4; i++)
            {
                if (keys[i].wasPressedThisFrame || keys[i].isPressed) pressed[i] = Time.unscaledTime;
                if (Time.unscaledTime - pressed[i] > 2f) all = false;
            }
            if (all) Stop();
        }

        static object Field(object o, string name)
        {
            var f = o.GetType().GetField(name, All);
            return f == null ? null : f.GetValue(o);
        }
        static bool Flag(object o, string name) { return Field(o, name) as bool? == true; }
        static void Set(object o, string name, bool value)
        {
            var f = o.GetType().GetField(name, All);
            if (f != null) f.SetValue(o, value);
        }
        void Try(object o, string method, params object[] args)
        {
            try
            {
                var m = Array.Find(o.GetType().GetMethods(All), x => x.Name == method && x.GetParameters().Length == args.Length);
                if (m != null) m.Invoke(o, args);
            }
            catch (Exception e) { Logger.LogWarning(method + ": " + e.Message); }
        }

        void CleanLucio(BaseUnityPlugin p)
        {
            if (Flag(p, "following")) Try(p, "StopFollow", "");
            if (Flag(p, "noclip")) Try(p, "SetNoclip", false);
            if (Flag(p, "flyCol")) Try(p, "SetFlyCol", false);
            if (Flag(p, "upside")) { Set(p, "upside", false); Try(p, "SetGravityFlip", false); }
            if (Flag(p, "chicken")) Try(p, "EndChicken");
            if (Flag(p, "ragdoll")) { Try(p, "SetRagHitbox", false); Set(p, "ragdoll", false); }
            if (Flag(p, "iHidden") || Flag(p, "ragdollLookOn")) { Set(p, "iHidden", false); Try(p, "FallLook", false); }
            if (Flag(p, "nameOff")) Try(p, "RestoreName");
            foreach (var name in new[] { "esp", "followCam", "swimOn", "autoJoin", "mouseLook", "flipping", "longArms", "trailOn", "typing" })
                Set(p, name, false);
            Try(p, "EspTick");
            Try(p, "UpdateFollowCam");
            Try(p, "RemovePlatform");
            Try(p, "StopAllSounds");
            Try(p, "VoiceRestoreTick", true);
            if (Flag(p, "menuOpen")) Try(p, "CloseMenu");
            Try(p, "ReleaseMouse");
        }

        void Stop()
        {
            stopped = true;
            foreach (var info in new List<BepInEx.PluginInfo>(Chainloader.PluginInfos.Values))
            {
                var p = info.Instance;
                if (p == null || p == this) continue;
                try
                {
                    var guid = info.Metadata.GUID;
                    if (guid == "com.example.luciokeys") CleanLucio(p);
                    if (guid == "com.example.lucioextras")
                    {
                        Try(p, "FixSink", false);
                        var dots = Field(p, "dots") as GameObject[];
                        if (dots != null) foreach (var d in dots) if (d != null) Destroy(d);
                    }
                    if (guid == "com.kylethescientist.gorillatag.walksimulator")
                    {
                        var prop = p.GetType().GetProperty("Enabled", All);
                        if (prop != null) prop.SetValue(p, false, null);
                    }
                    p.StopAllCoroutines();
                    p.enabled = false;
                    Logger.LogInfo("Stopped " + info.Metadata.Name);
                }
                catch (Exception e) { Logger.LogWarning(info.Metadata.Name + ": " + e.Message); }
            }
            Harmony.UnpatchAll();
            toastUntil = Time.unscaledTime + 5f;
        }

        void OnGUI()
        {
            if (Time.unscaledTime < toastUntil)
                GUI.Label(new Rect(20, 20, 600, 30), "All mods stopped. Restart the game to turn them back on.");
        }
    }
}
