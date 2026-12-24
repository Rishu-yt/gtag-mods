using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

namespace WalkToggle
{
    // Ctrl+Shift+S swaps between LucioKeys (default) and WalkSim.
    [BepInDependency("com.kylethescientist.gorillatag.walksimulator", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.example.luciokeys", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInPlugin("com.example.walktoggle", "WalkToggle", "1.4.0")]
    public class Plugin : BaseUnityPlugin
    {
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private bool on;
        private string toast = "";
        private float toastUntil;

        private static BaseUnityPlugin Find(string guid)
        {
            BepInEx.PluginInfo info;
            return Chainloader.PluginInfos.TryGetValue(guid, out info) ? info.Instance : null;
        }
        private static BaseUnityPlugin Walk { get { return Find("com.kylethescientist.gorillatag.walksimulator"); } }
        private static BaseUnityPlugin Lucio { get { return Find("com.example.luciokeys"); } }

        // Offline, or a modded-mode room (private or public). Never normal public lobbies.
        private static bool Allowed()
        {
            if (!PhotonNetwork.InRoom) return true;
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return false;
            object mode;
            return room.CustomProperties.TryGetValue("gameMode", out mode) && mode != null
                && mode.ToString().ToUpper().Contains("MODDED");
        }

        private static void SetWalk(BaseUnityPlugin walk, bool value)
        {
            var prop = walk.GetType().GetProperty("Enabled", All);
            if (prop == null || (bool)prop.GetValue(walk, null) == value) return;
            prop.SetValue(walk, value, null);
        }

        // Undo LucioKeys noclip and fly before pausing it, so nothing stays stuck on.
        private void PauseLucio()
        {
            var lucio = Lucio;
            if (lucio == null) return;
            foreach (var pair in new[] { new[] { "noclip", "SetNoclip" }, new[] { "flyCol", "SetFlyCol" } })
            {
                try
                {
                    var field = lucio.GetType().GetField(pair[0], All);
                    var method = lucio.GetType().GetMethod(pair[1], All);
                    if (field != null && method != null && (bool)field.GetValue(lucio))
                        method.Invoke(lucio, new object[] { false });
                }
                catch (System.Exception e) { Logger.LogWarning(e.Message); }
            }
            var esp = lucio.GetType().GetField("esp", All);
            var espTick = lucio.GetType().GetMethod("EspTick", All);
            if (esp != null) esp.SetValue(lucio, false);
            if (espTick != null) espTick.Invoke(lucio, null);
            lucio.enabled = false;
        }

        // In public modded lobbies, keep WalkSim to walking, looking and emotes.
        private static bool PublicRoom()
        {
            return PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null && PhotonNetwork.CurrentRoom.IsVisible;
        }

        private void WalkOnly(BaseUnityPlugin walk)
        {
            var rigType = walk.GetType().Assembly.GetType("WalkSimulator.Rigging.Rig");
            if (rigType == null) return;
            var instance = rigType.GetField("Instance", BindingFlags.Static | BindingFlags.Public);
            var rig = instance == null ? null : instance.GetValue(null);
            var prop = rigType.GetProperty("Animator", All);
            var walkField = walk.GetType().GetField("walkAnimator", All);
            var emoteField = walk.GetType().GetField("emoteAnimator", All);
            if (rig == null || prop == null || walkField == null || emoteField == null) return;
            var current = prop.GetValue(rig, null) as Object;
            if (current == null) return;   // VR mode
            var walking = walkField.GetValue(walk) as Object;
            if (current != walking && current != emoteField.GetValue(walk) as Object)
                prop.SetValue(rig, walking, null);
        }

        private void Show(string text)
        {
            toast = text;
            toastUntil = Time.unscaledTime + 3f;
            Logger.LogInfo(text);
        }

        private void TurnOff(string why)
        {
            on = false;
            var walk = Walk;
            if (walk != null) SetWalk(walk, false);
            var lucio = Lucio;
            if (lucio != null) lucio.enabled = true;
            Show(why);
        }

        // Ask WalkSim to pick Modded Casual, so a LUCIO room you open is modded.
        // WalkSim tries at most once a second and stops after it succeeds.
        private void PickModded()
        {
            var walk = Walk;
            if (walk == null) return;
            var method = walk.GetType().GetMethod("TryInitializeGamemode", All);
            if (method != null) method.Invoke(walk, null);
        }

        private void Update()
        {
            PickModded();
            var k = Keyboard.current;
            if (k == null || !k.sKey.wasPressedThisFrame || !k.ctrlKey.isPressed || !k.shiftKey.isPressed) return;
            if (on) TurnOff("WalkSim OFF");
            else if (Walk == null) Show("WalkSim is not loaded (it needs Utilla)");
            else if (!Allowed()) Show("WalkSim needs a modded room (this one is not)");
            else
            {
                on = true;
                PauseLucio();
                SetWalk(Walk, true);
                Show("WalkSim ON");
            }
        }

        // WalkSim turns itself on at startup and on room changes, so hold it to our switch.
        private void LateUpdate()
        {
            var walk = Walk;
            if (walk == null) return;
            if (on && !Allowed()) TurnOff("WalkSim OFF (this room is not allowed)");
            else if (!on) SetWalk(walk, false);
            else
            {
                SetWalk(walk, true);   // hold WalkSim on across room changes
                if (PublicRoom()) WalkOnly(walk);
            }
        }

        private void OnGUI()
        {
            if (Time.unscaledTime < toastUntil) GUI.Label(new Rect(20, 20, 600, 30), toast);
        }
    }
}
