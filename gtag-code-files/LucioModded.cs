using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace LucioModded
{
    // Makes the private code LUCIO a real modded lobby.
    //  1. When this PC creates LUCIO, it is created with the MODDED_ mode that Utilla understands.
    //  2. If LUCIO already exists as a normal lobby and nobody else is in it, leave and remake it as modded.
    // With other players in a normal LUCIO nothing is changed. WalkSim checks the real lobby itself and
    // disconnects you from a normal one, so mods must not be told that it is modded.
    [BepInPlugin("com.example.luciomodded", "LucioModded", "1.3.0")]
    [BepInDependency("org.legoandmars.gorillatag.utilla", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string Code = "LUCIO";
        const int MaxRemakes = 2;
        static BepInEx.Logging.ManualLogSource log;
        static Type controller;
        static FieldInfo instanceField, privateTrigger, customRoomId;

        float nextCheck, aloneSince = -1f, rejoinAt = -1f;
        int remakes;
        bool toldNotAlone;

        void Awake()
        {
            log = Logger;
            controller = AccessTools.TypeByName("GorillaNetworking.PhotonNetworkController");
            instanceField = AccessTools.Field(controller, "Instance");
            privateTrigger = AccessTools.Field(controller, "privateTrigger");
            customRoomId = AccessTools.Field(controller, "customRoomID");
            var target = AccessTools.Method(AccessTools.TypeByName("GorillaNetworking.GorillaNetworkJoinTrigger"), "GetDesiredGameType");
            if (target == null || instanceField == null || privateTrigger == null || customRoomId == null)
            {
                Logger.LogError("Game code changed; code lucio left unchanged");
                enabled = false;
                return;
            }
            new Harmony("com.example.luciomodded").Patch(target,
                postfix: new HarmonyMethod(typeof(Plugin), "Postfix") { priority = Priority.Last });
            Logger.LogInfo("Code LUCIO will be a modded lobby");
        }

        internal static bool IsCode(string name) { return string.Equals(name, Code, StringComparison.OrdinalIgnoreCase); }

        static void Postfix(object __instance, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || __result.StartsWith("MODDED_")) return;
                object pnc = instanceField.GetValue(null);
                if (pnc == null || !ReferenceEquals(__instance, privateTrigger.GetValue(pnc))) return;
                if (!IsCode(customRoomId.GetValue(pnc) as string)) return;
                __result = "MODDED_" + __result;
                log.LogInfo("Code LUCIO: using " + __result);
            }
            catch (Exception e) { log.LogWarning("LucioModded: " + e.Message); }
        }

        void Update()
        {
            if (Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.5f;
            try { Tick(); }
            catch (Exception e) { rejoinAt = -1f; remakes = MaxRemakes; log.LogWarning("LucioModded: " + e.Message); }
        }

        void Tick()
        {
            float now = Time.unscaledTime;
            var room = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom : null;

            if (rejoinAt >= 0f)
            {
                if (room != null && !IsCode(room.Name)) { rejoinAt = -1f; return; }   // went somewhere else
                if (room != null || now < rejoinAt) return;
                rejoinAt = -1f;
                var pnc = instanceField.GetValue(null);
                var join = AccessTools.Method(controller, "AttemptToJoinSpecificRoom");
                join.Invoke(pnc, new object[] { Code, Enum.ToObject(join.GetParameters()[1].ParameterType, 0) });
                log.LogInfo("Remaking code LUCIO as modded");
                return;
            }

            if (room == null) { aloneSince = -1f; toldNotAlone = false; return; }
            if (!IsCode(room.Name)) { aloneSince = -1f; remakes = 0; return; }

            object mode;
            if (!room.CustomProperties.TryGetValue("gameMode", out mode) || mode == null) return;
            if (mode.ToString().Contains("MODDED_")) { aloneSince = -1f; remakes = 0; return; }

            if (room.PlayerCount > 1)
            {
                aloneSince = -1f;
                if (!toldNotAlone) { toldNotAlone = true; log.LogInfo("LUCIO is a normal lobby with " + room.PlayerCount + " players; it will be remade as modded once you are alone"); }
                return;
            }
            if (remakes >= MaxRemakes) return;
            if (aloneSince < 0f) { aloneSince = now; return; }
            if (now - aloneSince < 3f) return;   // settled in, and still alone
            aloneSince = -1f;
            remakes++;
            rejoinAt = now + 4f;                 // give the empty room time to close
            log.LogInfo("LUCIO is a normal lobby and you are alone; leaving to remake it as modded");
            PhotonNetwork.LeaveRoom();
        }
    }
}
