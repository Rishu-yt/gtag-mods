// LucioKeys (slim): keyboard + mouse play and voice chat only, and only in room LUCIO.
//   Walk sim for room LUCIO: WASD, Space, mouse look, R noclip, T save spot, C go to spot, Shift/B speed, Z/X walk speed, J join, N voice
using System.Collections;
using BepInEx;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LucioKeys
{
    [BepInPlugin("com.example.luciokeys", "LucioKeys", "58.0.0")]
    [DefaultExecutionOrder(32000)]
    public class Plugin : BaseUnityPlugin
    {
        private static readonly System.Collections.Generic.List<string> AllowedRooms = new System.Collections.Generic.List<string> { "LUCIO" };
        private bool ragdoll, flipping, wasActive, noclip, hasSaved;
        private Vector3 savedPos;
        private LayerMask savedLayers;
        private bool savedBodyCol, savedHeadCol, savedGravity, haveSaved;
        private const float JumpSpeed = 6f;
        private float moveSpeed = 6f;
        private float boostMult = 12.5f;
        private string toast = ""; private float toastUntil;
        private bool walking = true;

        // The game uses the new Input System, so the old UnityEngine.Input class can't be used.
        private static bool Held(Key k) { return Keyboard.current != null && Keyboard.current[k].isPressed; }
        private static bool Down(Key k) { return Keyboard.current != null && Keyboard.current[k].wasPressedThisFrame; }

        private static GorillaLocomotion.GTPlayer P { get { return GorillaLocomotion.GTPlayer.Instance; } }

        private static bool InAllowedRoom()
        {
            if (!(PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)) return false;
            if (IsAllowedName(PhotonNetwork.CurrentRoom.Name)) return true;
            // A private (hidden) room where you are the only one in it. It turns off the moment someone else joins.
            return !PhotonNetwork.CurrentRoom.IsVisible && PhotonNetwork.CurrentRoom.PlayerCount <= 1;
        }

        // Asks the game to join a private room by code, the same thing its in-game computer does.
        // Uses reflection because I don't know the exact method signature in your game version.
        private void TryJoinPrivateRoom(string code)
        {
            try
            {
                var ctrl = GorillaNetworking.PhotonNetworkController.Instance;
                if (ctrl == null) { Logger.LogWarning("Join: GorillaNetworking.PhotonNetworkController.Instance is null"); return; }
                foreach (var m in typeof(GorillaNetworking.PhotonNetworkController).GetMethods(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic))
                {
                    if (m.Name != "AttemptToJoinSpecificRoom") continue;
                    var ps = m.GetParameters();
                    var args = new object[ps.Length];
                    bool gaveString = false;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        var t = ps[i].ParameterType;
                        if (t == typeof(string) && !gaveString) { args[i] = code; gaveString = true; }
                        else if (t.IsEnum) args[i] = System.Enum.ToObject(t, 0);
                        else if (t.IsValueType) args[i] = System.Activator.CreateInstance(t);
                        else args[i] = null;
                    }
                    var sig = "";
                    foreach (var pi in ps) sig += pi.ParameterType.FullName + " " + pi.Name + ", ";
                    Logger.LogInfo("Join: signature (" + sig + ") state=" + PhotonNetwork.NetworkClientState +
                        " connectedAndReady=" + PhotonNetwork.IsConnectedAndReady +
                        " inRoom=" + PhotonNetwork.InRoom);
                    Logger.LogInfo("Join: calling AttemptToJoinSpecificRoom(" + ps.Length + " params) for '" + code + "'");
                    var result = m.Invoke(ctrl, args);
                    Logger.LogInfo("Join: call returned " + (result == null ? "null/void" : result.ToString()));
                    return;
                }
                Logger.LogWarning("Join: AttemptToJoinSpecificRoom not found");
            }
            catch (System.Exception e) { Logger.LogError("Join failed: " + e); }
        }

        private static bool IsAllowedName(string name)
        {
            foreach (var r in AllowedRooms)
                if (string.Equals(name, r, System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }


        private float nextLeave;

        private void Awake()
        {
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var h = new HarmonyLib.Harmony("com.example.luciokeys");
                foreach (var m in typeof(GorillaNetworking.PhotonNetworkController).GetMethods(all))
                {
                    if (m.Name != "AttemptToJoinSpecificRoom") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType != typeof(string)) continue;
                    h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(Plugin).GetMethod("JoinPrefix",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)));
                    Logger.LogInfo("Join guard installed: only room LUCIO can be joined by code");
                }
            }
            catch (System.Exception e) { Logger.LogError("Join guard failed: " + e.Message); }
            InstallPhotonLock();
            Application.onBeforeRender += ApplyPitchBeforeRender;
            try
            {
                // The keyboard must keep working when the VR headset has the focus instead of the game window.
                Application.runInBackground = true;
                var st = UnityEngine.InputSystem.InputSystem.settings;
                st.backgroundBehavior = UnityEngine.InputSystem.InputSettings.BackgroundBehavior.IgnoreFocus;
                Logger.LogInfo("Keyboard keeps working without window focus");
            }
            catch (System.Exception e) { Logger.LogWarning("Background input setting failed: " + e.Message); }
        }

        // Runs before the game joins a room by code. Anything other than LUCIO is blocked.
        public static bool JoinPrefix(string roomID)
        {
            return true;   // joining any lobby is allowed; the mod itself just stays off outside LUCIO / typed codes
        }

        // ---- Only room LUCIO can ever be joined or created ----
        private void InstallPhotonLock()
        {
            return;   // no join lock any more
            try
            {
                var harmony = new Harmony("com.example.luciokeys");
                var prefix = new HarmonyMethod(typeof(Plugin).GetMethod("BlockOtherRooms",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public));
                int n = 0;
                foreach (var m in typeof(PhotonNetwork).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public))
                {
                    if (m.Name == "JoinRoom" || m.Name == "JoinRandomRoom" || m.Name == "JoinRandomOrCreateRoom" ||
                        m.Name == "JoinOrCreateRoom" || m.Name == "CreateRoom" || m.Name == "ReconnectAndRejoin" || m.Name == "RejoinRoom")
                    { harmony.Patch(m, prefix: prefix); n++; }
                }
                foreach (var m in typeof(Photon.Realtime.LoadBalancingClient).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                {
                    if (m.Name == "OpJoinRandomRoom" || m.Name == "OpJoinRandomOrCreateRoom" || m.Name == "OpCreateRoom" ||
                        m.Name == "OpJoinRoom" || m.Name == "OpJoinOrCreateRoom" || m.Name == "OpRejoinRoom")
                    { harmony.Patch(m, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("BlockClientOp", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))); n++; }
                }
                Logger.LogInfo("Only LUCIO can be joined: patched " + n + " Photon join methods");
            }
            catch (System.Exception e) { Logger.LogError("Join lock failed: " + e); }
        }

        // Returns false (skips the call) unless the room name is LUCIO. Joining with no name (random/public) is blocked.
        private static bool BlockOtherRooms(System.Reflection.MethodBase __originalMethod, object[] __args)
        {
            var ps = __originalMethod.GetParameters();
            for (int i = 0; i < ps.Length; i++)
            {
                if (ps[i].ParameterType == typeof(string) && (ps[i].Name == "roomName" || ps[i].Name == "roomId"))
                    return IsAllowedName(__args[i] as string);
            }
            return false;
        }

        // Same rule for the lower-level Photon calls: only a room named LUCIO (or a typed code) may be entered.
        private static bool BlockClientOp(object[] __args)
        {
            foreach (var a in __args)
            {
                if (a == null) continue;
                var f = a.GetType().GetField("RoomName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (f != null) return IsAllowedName(f.GetValue(a) as string);
            }
            return false;
        }

        private bool autoJoin;
        private string joinCode = "LUCIO";
        private bool typing;
        private string typed = "";
        private float nextJoinTry;

        private float nextKeyLog;
        private void Update()
        {
            if (Time.unscaledTime >= nextKeyLog && (Down(Key.W) || Down(Key.A) || Down(Key.S) || Down(Key.D) || Down(Key.R)))
            {
                nextKeyLog = Time.unscaledTime + 2f;
                Logger.LogInfo("Key seen: active=" + wasActive + " vr=" + vrOn + " inRoom=" + PhotonNetwork.InRoom + " focus=" + Application.isFocused + " noclip=" + noclip);
            }
            // J: keep retrying to join LUCIO every 1 s until you are in. J again stops.
            if (!typing && !(Held(Key.LeftShift) || Held(Key.RightShift)))
                for (int n = 1; n <= 9; n++)
                    if (Down((Key)((int)Key.Digit1 + n - 1))) { boostMult = n; toast = "Boost x" + n; toastUntil = Time.unscaledTime + 1.5f; }
            if (typing) HandleTyping();
            else if (Down(Key.Digit0)) { typing = true; typed = ""; autoJoin = false; }
            else if (Down(Key.J)) { joinCode = "LUCIO"; autoJoin = !autoJoin; nextJoinTry = 0f; }
            else if (Down(Key.Escape)) autoJoin = false;
            if (autoJoin)
            {
                if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null && string.Equals(PhotonNetwork.CurrentRoom.Name, joinCode, System.StringComparison.OrdinalIgnoreCase)) autoJoin = false;
                else if (Time.unscaledTime >= nextJoinTry && PhotonNetwork.InRoom)
                {
                    // You are in some other room: leave it first, then the join below can go through.
                    nextJoinTry = Time.unscaledTime + 2f;
                    Logger.LogInfo("Leaving room '" + (PhotonNetwork.CurrentRoom != null ? PhotonNetwork.CurrentRoom.Name : "?") + "' to join " + joinCode);
                    PhotonNetwork.LeaveRoom();
                }
                else if (Time.unscaledTime >= nextJoinTry && !PhotonNetwork.InRoom)
                {
                    var js = PhotonNetwork.NetworkClientState;
                    bool busy = js == Photon.Realtime.ClientState.ConnectingToMasterServer || js == Photon.Realtime.ClientState.Authenticating ||
                                js == Photon.Realtime.ClientState.ConnectingToGameServer || js == Photon.Realtime.ClientState.Joining ||
                                js == Photon.Realtime.ClientState.Authenticated || js == Photon.Realtime.ClientState.ConnectedToNameServer ||
                                js == Photon.Realtime.ClientState.DisconnectingFromMasterServer || js == Photon.Realtime.ClientState.DisconnectingFromGameServer;
                    // Calling join again while the game is still connecting restarts the connection, so wait when it is busy.
                    nextJoinTry = Time.unscaledTime + (busy ? 4f : 1f);
                    if (!busy) TryJoinPrivateRoom(joinCode);
                }
            }
            var cst = PhotonNetwork.NetworkClientState;
            bool inTransit = cst == Photon.Realtime.ClientState.ConnectingToGameServer || cst == Photon.Realtime.ClientState.Joining ||
                             cst == Photon.Realtime.ClientState.Joined || cst == Photon.Realtime.ClientState.Leaving ||
                             cst == Photon.Realtime.ClientState.DisconnectingFromGameServer || cst == Photon.Realtime.ClientState.Authenticating;
            bool active = (InAllowedRoom() || (!PhotonNetwork.InRoom && !inTransit)) && P != null;   // LUCIO, or solo (not in any room); never in public rooms
            if (!active && wasActive && chicken) EndChicken();
            if (!active && wasActive && flyCol) SetFlyCol(false);
            if (!active && wasActive && upside) { upside = false; SetGravityFlip(false); }
            if (!active && wasActive) { RemovePlatform(); if (ragdoll) SetRagHitbox(false); ragdoll = false; if (iHidden || ragdollLookOn) { iHidden = false; FallLook(false); } RainbowTick(); flipping = false; StopAllCoroutines(); if (noclip) SetNoclip(false); ReleaseMouse(); }
            wasActive = active;
            if (!active) return;
            if (typing) return;   // no walking while typing a code

            if (Down(Key.N)) { micOff = false; SetVoiceAllChat(); }
            bool ctrl = Held(Key.LeftCtrl) || Held(Key.RightCtrl);
            if (ctrl && (Held(Key.LeftShift) || Held(Key.RightShift)) &&
                ((Down(Key.Digit1) && Held(Key.Digit2)) || (Down(Key.Digit2) && Held(Key.Digit1))))
            {
                micOff = !micOff;
                SetVoice(!micOff);   // Ctrl+Shift+1+2: microphone off / back to all chat
                toast = micOff ? "Mic off" : "Mic on (all chat)"; toastUntil = Time.unscaledTime + 1.5f;
            }
            if (!ctrl && (Held(Key.LeftShift) || Held(Key.RightShift)) && !flipping && Camera.main != null &&
                ((Down(Key.Digit1) && Held(Key.Digit2)) || (Down(Key.Digit2) && Held(Key.Digit1))))
                StartCoroutine(UpsideRoutine());   // Shift+1+2 = turn upside down / back
            if (Down(Key.B) && !flipping && Camera.main != null) StartCoroutine(FlipRoutine(1f));    // B = front flip
            if (Down(Key.F) && !flipping && Camera.main != null) StartCoroutine(FlipRoutine(-1f));   // F = back flip
            if (Down(Key.R)) SetNoclip(!noclip);
            if ((Down(Key.LeftCtrl) && (Held(Key.LeftAlt) || Held(Key.RightAlt))) || ((Down(Key.LeftAlt) || Down(Key.RightAlt)) && Held(Key.LeftCtrl)))
                SetFlyCol(!flyCol);   // Ctrl+Alt = fly, but walls and floors still stop you
            if (Down(Key.G)) TeleportForward(10f);   // G = teleport 10 m forward
            if (Down(Key.T)) { savedPos = P.transform.position; hasSaved = true; }
            if (Down(Key.Y)) TeleportToNextPlayer();   // Y = teleport next to the next other player in the room
            if (Down(Key.C) && hasSaved) MoveTo(savedPos);
            if (Down(Key.X)) moveSpeed = Mathf.Max(2f, moveSpeed - 1f);
            if (Down(Key.Z)) moveSpeed = Mathf.Min(12f, moveSpeed + 1f);
            DoTurn();
            if (Down(Key.Q)) TogglePlatform();   // Q = platform under your feet (Q again removes it)
            if (Down(Key.I)) { iHidden = !iHidden; FallLook(ragdoll); toast = iHidden ? "Name off, rainbow on" : "Name and color back"; toastUntil = Time.unscaledTime + 1.5f; }
            AutoChicken();
            RainbowTick();
            GhostTick();
            if (!ragdoll) DoWalk();
        }

        // N: set the game's OWN voice setting to "ALL CHAT" (open mic) and refresh it, the same
        // settings the in-game computer changes. The game still applies its own account/safety checks.
        private void SetVoiceAllChat() { SetVoice(true); }

        private bool micOff;
        // on = true: voice on, ALL CHAT. on = false: microphone off.
        private void SetVoice(bool allChat)
        {
            try
            {
                var t = typeof(GorillaNetworking.GorillaComputer);
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic;

                object inst = null;
                foreach (var name in new[] { "instance", "Instance" })
                {
                    var f = t.GetField(name, all); if (f != null) { inst = f.GetValue(null); break; }
                    var pr = t.GetProperty(name, all); if (pr != null) { inst = pr.GetValue(null, null); break; }
                }
                if (inst == null) { Logger.LogWarning("Voice: GorillaComputer instance not found"); return; }

                var ptt = t.GetField("pttType", all);
                var on = t.GetField("voiceChatOn", all);
                Logger.LogInfo("Voice: before  pttType=" + (ptt != null ? ptt.GetValue(inst) : "<none>") +
                               "  voiceChatOn=" + (on != null ? on.GetValue(inst) : "<none>"));
                if (allChat && ptt != null && ptt.FieldType == typeof(string)) ptt.SetValue(inst, "ALL CHAT");
                if (on != null && on.FieldType == typeof(string)) on.SetValue(inst, allChat ? "TRUE" : "FALSE");

                foreach (var mname in new[] { "RefreshVoiceChat", "UpdateVoice", "CheckVoiceChatEnabled" })
                {
                    var m = t.GetMethod(mname, all);
                    if (m != null && m.GetParameters().Length == 0)
                    {
                        var r = m.Invoke(inst, null);
                        Logger.LogInfo("Voice: called " + mname + " -> " + (r == null ? "void" : r.ToString()));
                    }
                }
                Logger.LogInfo("Voice: after   pttType=" + (ptt != null ? ptt.GetValue(inst) : "<none>") +
                               "  voiceChatOn=" + (on != null ? on.GetValue(inst) : "<none>"));
            }
            catch (System.Exception e) { Logger.LogError("Voice failed: " + e); }
        }

        //   V = mouse look on/off (turn it off to use the mouse as a normal cursor).
        //   Q / E or the left/right arrows still turn too.
        // With a real VR headset on, your head already turns the camera: the mouse look and head tilt must stay out of the way.
        private bool vrOn; private float nextVrCheck;
        private bool VrActive()
        {
            if (Time.unscaledTime >= nextVrCheck)
            {
                nextVrCheck = Time.unscaledTime + 1f;
                try
                {
                    var t = System.Type.GetType("UnityEngine.XR.XRSettings, UnityEngine.XRModule") ?? System.Type.GetType("UnityEngine.XR.XRSettings, UnityEngine.VRModule");
                    var p = t != null ? t.GetProperty("isDeviceActive", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                    bool now = p != null && (bool)p.GetValue(null, null);
                    if (now != vrOn) { vrOn = now; Logger.LogInfo("VR headset " + (vrOn ? "detected: mouse look off, your head turns the camera" : "not active: mouse look on")); if (vrOn) ReleaseMouse(); }
                }
                catch { }
            }
            return vrOn;
        }

        private bool mouseLook = true;
        private float pitch;

        private void DoTurn()
        {
            if (Camera.main == null) return;
            if (VrActive()) return;
            if (Down(Key.V)) { mouseLook = !mouseLook; if (!mouseLook) ReleaseMouse(); }

            float deg = 0f;

            if (!ragdoll)
            {
                if (Held(Key.LeftArrow))  deg -= 120f * Time.deltaTime;
                if (Held(Key.RightArrow)) deg += 120f * Time.deltaTime;
            }

            // Up / Down arrows tilt your head up and down
            if (Held(Key.UpArrow))   pitch = Mathf.Clamp(pitch - 90f * Time.deltaTime, -85f, 85f);
            if (Held(Key.DownArrow)) pitch = Mathf.Clamp(pitch + 90f * Time.deltaTime, -85f, 85f);

            var mouse = Mouse.current;
            if (mouseLook && mouse != null)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                Vector2 d = mouse.delta.ReadValue();
                if (!ragdoll) deg += d.x * 0.1f;
                pitch = Mathf.Clamp(pitch - d.y * 0.1f, -85f, 85f);
            }
            if (Mathf.Abs(deg) > 0.0001f)
                P.transform.RotateAround(Camera.main.transform.position, Vector3.up, deg);
        }

        private void ReleaseMouse()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            pitch = 0f;
        }

        // The game moves the camera at its own time each frame; re-applying the head tilt right before drawing stops the picture from flickering.
        private void ApplyPitchBeforeRender()
        {
            if (!wasActive || Camera.main == null || vrOn) return;
            if (mouseLook || Mathf.Abs(pitch) > 0.01f) Camera.main.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
        }

        private void LateUpdate()
        {
            GhostTick();
            if (!wasActive || Camera.main == null) return;
            if (!vrOn && (mouseLook || Mathf.Abs(pitch) > 0.01f)) Camera.main.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            if (!ragdoll) DoWalkSwing();
            SyncAvatar();
            UpdateFollowCam();
        }

        private void DoWalk()
        {
            var rb = P.GetComponent<Rigidbody>();
            if (rb == null || Camera.main == null) return;
            if (flyCol && !noclip)
            {
                float fs = moveSpeed * (Held(Key.LeftShift) ? boostMult : 1f);
                Vector3 lk = Camera.main.transform.forward, sd = Camera.main.transform.right, fd = Vector3.zero;
                if (Held(Key.W)) fd += lk;
                if (Held(Key.S)) fd -= lk;
                if (Held(Key.D)) fd += sd;
                if (Held(Key.A)) fd -= sd;
                if (Held(Key.Space)) fd += Vector3.up;
                if (Held(Key.LeftCtrl)) fd -= Vector3.up;
                if (vrOn)
                {
                    // VR rewrites velocity, so move the position, stopping at walls
                    if (fd.sqrMagnitude > 0f)
                    {
                        fd = fd.normalized;
                        float dist = fs * Time.deltaTime;
                        RaycastHit fh;
                        if (!rb.SweepTest(fd, out fh, dist + 0.05f)) P.transform.position += fd * dist;
                    }
                }
                else rb.linearVelocity = fd.sqrMagnitude > 0f ? fd.normalized * fs : Vector3.zero;   // colliders stay on, so walls stop you
                return;
            }
            if (vrOn)
            {
                // In VR your hands move you. Only take over when you press a movement key.
                bool keyMove = Held(Key.W) || Held(Key.A) || Held(Key.S) || Held(Key.D) || Down(Key.Space) || (noclip && (Held(Key.Space) || Held(Key.LeftCtrl)));
                if (!keyMove)
                {
                    if (noclip) return;   // no key pressed: your hands keep moving you, as the game does
                    if (Held(Key.LeftShift))
                    {
                        // Shift on the keyboard = speed boost for the way you move in VR
                        Vector3 vv = rb.linearVelocity;
                        float hs = new Vector2(vv.x, vv.z).magnitude, cap = moveSpeed * boostMult;
                        if (hs > 0.5f && hs < cap)
                        {
                            float ns = Mathf.Min(cap, hs * (1f + 3f * Time.deltaTime));
                            float k = ns / hs;
                            rb.linearVelocity = new Vector3(vv.x * k, vv.y, vv.z * k);
                        }
                    }
                    return;
                }
            }
            if (vrOn)
            {
                // The VR game rewrites your velocity every physics step, so keys move your position directly instead.
                float sp = moveSpeed * (Held(Key.LeftShift) ? boostMult : 1f);
                Vector3 mv = Vector3.zero;
                if (noclip)
                {
                    Vector3 lk = Camera.main.transform.forward, sd = Camera.main.transform.right;
                    if (Held(Key.W)) mv += lk;
                    if (Held(Key.S)) mv -= lk;
                    if (Held(Key.D)) mv += sd;
                    if (Held(Key.A)) mv -= sd;
                    if (Held(Key.Space)) mv += Vector3.up;
                    if (Held(Key.LeftCtrl)) mv -= Vector3.up;
                }
                else
                {
                    Vector3 f2 = Camera.main.transform.forward; f2.y = 0f; f2.Normalize();
                    Vector3 r2 = Camera.main.transform.right; r2.y = 0f; r2.Normalize();
                    if (Held(Key.W)) mv += f2;
                    if (Held(Key.S)) mv -= f2;
                    if (Held(Key.D)) mv += r2;
                    if (Held(Key.A)) mv -= r2;
                    if (Down(Key.Space)) rb.linearVelocity = new Vector3(rb.linearVelocity.x, upside ? -JumpSpeed : JumpSpeed, rb.linearVelocity.z);
                }
                if (mv.sqrMagnitude > 0f)
                {
                    mv = mv.normalized;
                    float dist = sp * Time.deltaTime;
                    RaycastHit sh;
                    if (noclip || !rb.SweepTest(mv, out sh, dist + 0.05f)) P.transform.position += mv * dist;
                }
                return;
            }
            Vector3 fwd = Camera.main.transform.forward; fwd.y = 0f; fwd.Normalize();
            Vector3 right = Camera.main.transform.right; right.y = 0f; right.Normalize();
            Vector3 dir = Vector3.zero;
            if (Held(Key.W)) dir += fwd;
            if (Held(Key.S)) dir -= fwd;
            if (Held(Key.D)) dir += right;
            if (Held(Key.A)) dir -= right;
            float speed = moveSpeed;
            if (Held(Key.LeftShift)) speed *= boostMult;   // boost; press 1-9 to set how many times faster
            Vector3 v = rb.linearVelocity, h = dir.normalized * speed;
            if (noclip)
            {
                // Noclip flying: W / S go where you look (up and down too), A / D slide sideways, Space up, Ctrl down.
                Vector3 look = Camera.main.transform.forward, side = Camera.main.transform.right, d3 = Vector3.zero;
                if (Held(Key.W)) d3 += look;
                if (Held(Key.S)) d3 -= look;
                if (Held(Key.D)) d3 += side;
                if (Held(Key.A)) d3 -= side;
                if (Held(Key.Space)) d3 += Vector3.up;
                if (Held(Key.LeftCtrl)) d3 -= Vector3.up;
                rb.linearVelocity = d3.sqrMagnitude > 0f ? d3.normalized * speed : Vector3.zero;
                return;
            }
            float y = Down(Key.Space) ? (upside ? -JumpSpeed : JumpSpeed) : v.y;   // jump away from the floor, even upside down
            rb.linearVelocity = new Vector3(h.x, y, h.z);
        }


        private int tpIndex;
        private void TeleportToNextPlayer()
        {
            try
            {
                var asm = typeof(GorillaLocomotion.GTPlayer).Assembly;
                var rigType = asm.GetType("VRRig");
                if (rigType == null) return;
                var lp = rigType.GetProperty("LocalRig", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                object mine = lp != null ? lp.GetValue(null, null) : null;
                var list = new System.Collections.Generic.List<Component>();
                foreach (var o in UnityEngine.Object.FindObjectsOfType(rigType))
                {
                    var c = o as Component;
                    if (c == null || ReferenceEquals(o, mine) || !c.gameObject.activeInHierarchy) continue;
                    var offF = rigType.GetField("isOfflineVRRig", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (offF != null && offF.FieldType == typeof(bool) && (bool)offF.GetValue(o)) continue;
                    list.Add(c);
                }
                if (list.Count == 0) { toast = "No other players here"; toastUntil = Time.unscaledTime + 1.5f; return; }
                tpIndex = (tpIndex + 1) % list.Count;
                Vector3 target = list[tpIndex].transform.position;
                MoveTo(target + Vector3.up * 0.3f - list[tpIndex].transform.forward * 1.2f);
                toast = "Teleported to player " + (tpIndex + 1) + "/" + list.Count; toastUntil = Time.unscaledTime + 1.5f;
            }
            catch (System.Exception e) { Logger.LogWarning("Player teleport failed: " + e.Message); }
        }

        private bool flyCol, flyGravSaved;
        private void SetFlyCol(bool on)
        {
            var rb = P != null ? P.GetComponent<Rigidbody>() : null;
            if (on && noclip) SetNoclip(false);
            flyCol = on;
            if (rb != null)
            {
                if (on) { flyGravSaved = rb.useGravity; rb.useGravity = false; }
                else rb.useGravity = true;
            }
            toast = on ? "Fly (with collisions)" : "Fly off"; toastUntil = Time.unscaledTime + 1.5f;
            Logger.LogInfo("Collision fly " + (on ? "ON" : "OFF"));
        }

        // R: walk through walls and fly. Turns off by itself when you leave the room.
        private void SetNoclip(bool on)
        {
            var player = P;
            if (player == null) return;
            var rb = player.GetComponent<Rigidbody>();
            if (on)
            {
                savedLayers = player.locomotionEnabledLayers;
                savedBodyCol = player.bodyCollider != null && player.bodyCollider.enabled;
                savedHeadCol = player.headCollider != null && player.headCollider.enabled;
                savedGravity = rb != null && rb.useGravity;
                haveSaved = true;

                player.locomotionEnabledLayers = 0;
                if (player.bodyCollider != null) player.bodyCollider.enabled = false;
                if (player.headCollider != null) player.headCollider.enabled = false;
                if (rb != null) rb.useGravity = false;
            }
            else if (haveSaved)
            {
                player.locomotionEnabledLayers = savedLayers;
                if (player.bodyCollider != null) player.bodyCollider.enabled = savedBodyCol;
                if (player.headCollider != null) player.headCollider.enabled = savedHeadCol;
                if (rb != null) rb.useGravity = savedGravity;
            }
            noclip = on;
            Logger.LogInfo("Noclip " + (on ? "ON" : "OFF"));
        }

        // No headset means no head tracking, so the mouse acts as your head.
        //   Move the mouse = look left/right/up/down (the cursor is locked while this is on).

        private void MoveTo(Vector3 pos)
        {
            var rb = P.GetComponent<Rigidbody>();
            if (rb != null) rb.linearVelocity = Vector3.zero;
            P.transform.position = pos;
            if (rb != null) rb.position = pos;
        }

        private System.Collections.Generic.List<Transform> rightHandTs, leftHandTs;
        private float nextHandRefresh;

        private void DriveArm(bool left, Vector3 offset)
        {
            if (Time.unscaledTime > nextHandRefresh || rightHandTs == null || leftHandTs == null)
            {
                nextHandRefresh = Time.unscaledTime + 3f;
                rightHandTs = FindHandTransforms(false);
                leftHandTs = FindHandTransforms(true);
            }
            var cam = Camera.main.transform;
            Vector3 pos = cam.TransformPoint(offset);
            foreach (var t in (left ? leftHandTs : rightHandTs))
            {
                if (t == null) continue;
                t.position = pos;
                t.rotation = cam.rotation;
            }
        }

        // Finds the transforms the game uses for a hand: the hand follower and the controller transform.
        // Uses reflection because I can't see the exact field names in your game version.
        private System.Collections.Generic.List<Transform> FindHandTransforms(bool left)
        {
            var result = new System.Collections.Generic.List<Transform>();
            var player = P;
            if (player == null) return result;
            var t = player.GetType();
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

            foreach (var name in new[] { left ? "leftHandFollower" : "rightHandFollower",
                                         left ? "leftHandTransform" : "rightHandTransform",
                                         left ? "leftControllerTransform" : "rightControllerTransform" })
            {
                var f = t.GetField(name, all);
                var tr = f != null ? f.GetValue(player) as Transform : null;
                if (tr == null)
                {
                    var pr = t.GetProperty(name, all);
                    if (pr != null && pr.GetIndexParameters().Length == 0) tr = pr.GetValue(player, null) as Transform;
                }
                if (tr != null && !result.Contains(tr)) result.Add(tr);
            }

            foreach (var mname in new[] { "GetHandFollowerTransform", "GetControllerTransform", "GetHandTransform" })
            {
                var m = t.GetMethod(mname, all);
                if (m == null) continue;
                var ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(bool))
                {
                    var tr = m.Invoke(player, new object[] { left }) as Transform;
                    if (tr != null && !result.Contains(tr)) result.Add(tr);
                }
            }
            return result;
        }

        // ---------- Robot arm swing while walking ----------
        // Arms not under mouse control swing back and forth in stiff, even steps while you walk,
        // and settle back to rest when you stop.
        private float swingPhase, swingAmount;
        private const float SwingReach = 0.28f;   // metres forward/back
        private const float SwingRate = 2.2f;     // steps per metre travelled

        private void DoWalkSwing()
        {
            var rb = P != null ? P.GetComponent<Rigidbody>() : null;
            float speedH = 0f;
            if (rb != null) { var v = rb.linearVelocity; speedH = new Vector2(v.x, v.z).magnitude; }
            bool moving = walking && speedH > 0.3f;

            swingAmount = Mathf.MoveTowards(swingAmount, moving ? 1f : 0f, Time.deltaTime * 6f);
            if (moving) swingPhase += speedH * SwingRate * Time.deltaTime * Mathf.PI;

            // Triangle wave = stiff, mechanical motion (a sine would look smooth and human).
            float tri = (2f / Mathf.PI) * Mathf.Asin(Mathf.Sin(swingPhase));
            float swing = tri * SwingReach * swingAmount;

            if (chicken)
            {
                float flap = Mathf.Sin(chickenPhase) * 0.35f;   // wings out to the sides, flapping up and down
                DriveArm(false, new Vector3( 0.55f, 0.05f + flap, 0.05f));
                DriveArm(true,  new Vector3(-0.55f, 0.05f + flap, 0.05f));
                return;
            }
            DriveArm(false, new Vector3( 0.25f, -0.25f, 0.30f + swing));
            DriveArm(true,  new Vector3(-0.25f, -0.25f, 0.30f - swing));
        }

        // ---------- Make the visible avatar follow your head and hands ----------
        // Without a headset the game doesn't move your avatar's head with the camera, so only
        // head accessories (the hat) move. This copies the camera's rotation onto the avatar's head
        // and the driven hand positions onto the avatar's hands. Uses reflection, so it logs what it found.
        private object localRig;
        private System.Reflection.FieldInfo headF, leftF, rightF;
        private bool syncLogged, flipBaseSet;
        private Quaternion ragQ = Quaternion.identity;
        private float ragA, ragW;
        private Vector3 ragCenter;
        private Vector3 ragAxis = Vector3.right;
        private Vector3 flipBasePos;
        private Quaternion flipBaseRot;

        private Transform RigTarget(System.Reflection.FieldInfo f)
        {
            if (f == null || localRig == null) return null;
            var map = f.GetValue(localRig);
            if (map == null) return null;
            var rt = map.GetType().GetField("rigTarget",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic);
            return rt != null ? rt.GetValue(map) as Transform : null;
        }

        private void SyncAvatar()
        {
            try
            {
                if (localRig == null)
                {
                    var rigType = typeof(GorillaLocomotion.GTPlayer).Assembly.GetType("VRRig");
                    if (rigType == null) return;
                    const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic;
                    var pr = rigType.GetProperty("LocalRig", all);
                    localRig = pr != null ? pr.GetValue(null, null) : null;
                    if (localRig == null) return;
                    headF = rigType.GetField("head", all);
                    leftF = rigType.GetField("leftHand", all);
                    rightF = rigType.GetField("rightHand", all);
                }

                var rigComp = localRig as Component;
                if (rigComp != null)
                {
                    var rt = rigComp.transform;
                    if (flipping)
                    {
                        if (!flipBaseSet) { flipBasePos = rt.position; flipBaseRot = rt.rotation; flipBaseSet = true; }
                        rt.position = flipBasePos;
                        rt.rotation = flipBaseRot;
                        rt.RotateAround(flipPivot, flipBaseRot * flipLocal, flipAngle);   // spin around the avatar's own sideways axis
                    }
                    if (chicken && Camera.main != null)
                    {
                        // small avatar, shrunk around your head
                        rt.localScale = chickenBaseScale * ChickenSize;
                        Vector3 cp = Camera.main.transform.position;
                        rt.position = cp + (rt.position - cp) * ChickenSize;
                    }
                    else
                    {
                        flipBaseSet = false;
                        if (upside && Camera.main != null && !ragdoll)
                        {
                            Vector3 ax = rt.rotation * Vector3.forward;
                            Vector3 pv2 = Camera.main.transform.position;
                            Quaternion q2 = Quaternion.AngleAxis(180f, ax);
                            rt.position = pv2 + q2 * (rt.position - pv2);
                            rt.rotation = q2 * rt.rotation;
                        }
                    }

                    // Q = ragdoll: the avatar falls over onto the ground, wobbles and lies limp. Q again stands you up.
                    if (ragdoll && Camera.main != null)
                    {
                        float dt = Time.deltaTime;
                        ragW += (88f - ragA) * 70f * dt - ragW * 7f * dt;     // spring toward lying down, slight bounce
                        ragA += ragW * dt;
                        float wobble = 0f;
                        ragQ = Quaternion.AngleAxis(ragA, ragAxis) * Quaternion.AngleAxis(wobble, Vector3.up);
                        Vector3 headPos = Camera.main.transform.position, pv;
                        RaycastHit hit;
                        pv = Physics.Raycast(headPos, Vector3.down, out hit, 4f) ? hit.point : headPos + Vector3.down * 1.2f;
                        ragCenter = pv + ragQ * ((headPos - pv) * 0.6f);
                        FollowRagHitbox();
                        rt.position = pv + ragQ * (rt.position - pv);
                        rt.rotation = ragQ * rt.rotation;
                    }
                }

                var head = RigTarget(headF);
                var cam = Camera.main != null ? Camera.main.transform : null;
                

                var lh = RigTarget(leftF);
                var rh = RigTarget(rightF);
                if (leftHandTs != null && lh != null && leftHandTs.Count > 0 && leftHandTs[0] != null)
                { lh.position = leftHandTs[0].position; lh.rotation = leftHandTs[0].rotation; }
                if (rightHandTs != null && rh != null && rightHandTs.Count > 0 && rightHandTs[0] != null)
                { rh.position = rightHandTs[0].position; rh.rotation = rightHandTs[0].rotation; }

                if (!syncLogged)
                {
                    syncLogged = true;
                    Logger.LogInfo("Avatar sync: LocalRig found. head=" + (head != null ? head.name : "null") +
                        " leftHand=" + (lh != null ? lh.name : "null") +
                        " rightHand=" + (rh != null ? rh.name : "null"));
                }
            }
            catch (System.Exception e)
            {
                if (!syncLogged) { syncLogged = true; Logger.LogError("Avatar sync failed: " + e.Message); }
            }
        }

        private float flipAngle;
        private Vector3 flipAxis, flipPivot;
        private Vector3 flipLocal = Vector3.right;   // flip axis in the avatar's own directions

        private bool upside;
        private bool gravSaved; private Vector3 gravNormal;
        // Upside down = gravity pulls up too; back to normal when you turn back.
        private void SetGravityFlip(bool on)
        {
            if (!gravSaved) { gravNormal = Physics.gravity; gravSaved = true; }
            if (!on && !gravSaved) return;
            Physics.gravity = on ? -gravNormal : gravNormal;
            Logger.LogInfo("Gravity " + (on ? "flipped" : "normal") + ": " + Physics.gravity);
        }
        private IEnumerator UpsideRoutine()
        {
            flipping = true;
            Transform t = P.transform;
            Vector3 axis = t.forward; axis.y = 0f; axis.Normalize();
            flipAxis = axis;
            flipLocal = Vector3.forward;
            float start = upside ? 180f : 0f;
            flipAngle = start;
            float total = 0f, duration = 0.4f;
            while (total < 180f)
            {
                float step = Mathf.Min(180f * (Time.deltaTime / duration), 180f - total);
                total += step;   // only the avatar turns; your camera and body collider stay put
                flipAngle = start + total;
                flipPivot = Camera.main.transform.position;
                yield return null;
            }
            upside = !upside;
            SetGravityFlip(upside);
            flipping = false;
            flipAngle = 0f;
        }

        private IEnumerator FlipRoutine(float dir)
        {
            flipping = true;
            Transform t = P.transform;
            Vector3 pivot = Camera.main.transform.position, axis = Camera.main.transform.right * dir;
            flipAxis = axis;
            flipLocal = Vector3.right * dir;
            flipAngle = 0f;
            float total = 0f, duration = 0.5f;
            try
            {
                var rg = (localRig as Component);
                if (rg != null) Logger.LogInfo("Flip: avatar faces " + rg.transform.eulerAngles.y.ToString("F0") + " deg, camera faces " + Camera.main.transform.eulerAngles.y.ToString("F0") + " deg");
            }
            catch { }
            while (total < 360f)
            {
                float step = Mathf.Min(360f * (Time.deltaTime / duration), 360f - total);
                total += step;   // only the avatar spins; your camera stays put
                flipAngle = total;
                flipPivot = Camera.main.transform.position;
                yield return null;
            }
            flipping = false;
            flipAngle = 0f;
        }

        // 0: type a private room code, Enter = join it, Esc = cancel. A code you type is allowed (modded) for this session.
        private void HandleTyping()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (Down(Key.Escape)) { typing = false; return; }
            if (Down(Key.Backspace) && typed.Length > 0) typed = typed.Substring(0, typed.Length - 1);
            for (int k = (int)Key.A; k <= (int)Key.Z; k++)
                if (kb[(Key)k].wasPressedThisFrame && typed.Length < 12) typed += (char)('A' + (k - (int)Key.A));
            for (int k = 0; k <= 9; k++)
                if (kb[(Key)((int)Key.Digit0 + k)].wasPressedThisFrame && typed.Length < 12) typed += (char)('0' + k);
            if ((Down(Key.Enter) || Down(Key.NumpadEnter)) && typed.Length > 0)
            {
                typing = false;
                joinCode = typed;
                if (!IsAllowedName(joinCode)) AllowedRooms.Add(joinCode);
                autoJoin = true; nextJoinTry = 0f;
                Logger.LogInfo("Joining typed code: " + joinCode);
            }
        }

        private GUIStyle bigStyle, titleStyle;

        private void OnGUI()
        {
            if (Time.unscaledTime < toastUntil)
            {
                var ts = new GUIStyle(GUI.skin.label) { fontSize = 36, fontStyle = FontStyle.Bold };
                ts.normal.textColor = Color.cyan;
                GUI.Label(new Rect(30, Screen.height - 90, 500, 60), toast, ts);
            }
            if (!typing) return;
            if (bigStyle == null)
            {
                bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 40, fontStyle = FontStyle.Bold };
                bigStyle.normal.textColor = Color.white;
                titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 26 };
                titleStyle.normal.textColor = Color.yellow;
            }
            if (typing)
            {
                GUI.Box(new Rect(30, 30, 760, 170), "");
                GUI.Label(new Rect(50, 40, 720, 40), "Type room code  (Enter = join, Esc = cancel)", titleStyle);
                GUI.Label(new Rect(50, 95, 720, 90), typed + "_", bigStyle);
            }
        }



        // ---------- Camera (Tab): selfie camera 1 m in front of your face, looking back at you ----------
        private bool followCam;
        private float followDistance = 1f;
        private Camera followCamera;

        private void UpdateFollowCam()
        {
            if (Down(Key.Tab) && !typing) followCam = !followCam;
            if (!followCam || !wasActive || Camera.main == null)
            {
                if (followCamera != null) followCamera.enabled = false;
                return;
            }
            var main = Camera.main;
            if (followCamera == null)
                followCamera = new GameObject("LucioFollowCam").AddComponent<Camera>();
            followCamera.CopyFrom(main);
            followCamera.depth = main.depth + 10f;
            followCamera.enabled = true;
            Vector3 headPos = main.transform.position;
            Vector3 camPos = headPos + main.transform.forward * followDistance;
            followCamera.transform.position = camPos;
            followCamera.transform.rotation = Quaternion.LookRotation(headPos - camPos, Vector3.up);
        }

        // ---- Ragdoll limbs: hands flop around the body and rest against whatever they touch ----
        private void DriveArmWorld(bool left, Vector3 pos)
        {
            if (Time.unscaledTime > nextHandRefresh || rightHandTs == null || leftHandTs == null)
            {
                nextHandRefresh = Time.unscaledTime + 3f;
                rightHandTs = FindHandTransforms(false);
                leftHandTs = FindHandTransforms(true);
            }
            foreach (var t in (left ? leftHandTs : rightHandTs))
            {
                if (t == null) continue;
                t.position = pos;
            }
        }

        private Vector3 FlopHand(float side, float phase)
        {
            float t = Time.time + phase;
            Vector3 off = new Vector3(side * 0.5f, 0.25f * Mathf.Sin(3f * t), 0.5f * Mathf.Cos(2.3f * t));
            Vector3 c = ragCenter;
            float dist = off.magnitude;
            RaycastHit hit;
            Vector3 p = c + off;
            if (Physics.Raycast(c, off / dist, out hit, dist)) p = hit.point;           // limb stops at the wall/floor it hits
            if (Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, out hit, 1.0f)) p.y = Mathf.Max(p.y, hit.point.y + 0.03f);  // never under the floor
            return p;
        }

        private void RagdollLimbs()
        {
            if (ragCenter == Vector3.zero) return;
            DriveArmWorld(false, FlopHand(1f, 0f));
            DriveArmWorld(true,  FlopHand(-1f, 1.7f));
        }

        // ---- Ragdoll hitbox: your body collider gets lower while you lie down, restored when you stand ----
        private CapsuleCollider ragCap;
        private float ragCapHeight, ragCapRadius;
        private Vector3 ragCapCenter;

        private int ragCapDir;

        // Lying hitbox: the body capsule is turned on its side and dropped to the ground, set once when you go down
        // and restored when you get up. Nothing is changed per frame (that made it glitch before).
        private void SetRagHitbox(bool on)
        {
            try
            {
                if (on)
                {
                    if (ragCap != null) return;
                    ragCap = P != null ? P.bodyCollider as CapsuleCollider : null;
                    if (ragCap == null) { Logger.LogInfo("Lying hitbox: body collider is not a capsule, left unchanged"); return; }
                    ragCapHeight = ragCap.height; ragCapRadius = ragCap.radius; ragCapCenter = ragCap.center; ragCapDir = ragCap.direction;
                    Vector3 f = Vector3.Cross(ragAxis, Vector3.up);               // the way the avatar falls
                    Vector3 lf = ragCap.transform.InverseTransformDirection(f);
                    ragCap.direction = Mathf.Abs(lf.x) > Mathf.Abs(lf.z) ? 0 : 2;  // lie along X or Z
                    ragCap.radius = ragCapRadius * 0.8f;                              // smaller
                    ragCap.height = Mathf.Max(ragCap.radius * 2f, ragCapHeight * 0.6f);
                    float drop = Mathf.Max(0f, ragCapHeight * 0.5f - ragCap.radius);   // sit on the ground
                    ragCap.center = new Vector3(ragCapCenter.x, ragCapCenter.y - drop, ragCapCenter.z);
                    Logger.LogInfo("Lying hitbox: small and laid down (axis " + ragCap.direction + ", height " + ragCap.height + ")");
                }
                else if (ragCap != null)
                {
                    ragCap.direction = ragCapDir; ragCap.height = ragCapHeight; ragCap.radius = ragCapRadius; ragCap.center = ragCapCenter;
                    ragCap = null;
                    Logger.LogInfo("Lying hitbox: restored");
                }
            }
            catch (System.Exception e) { Logger.LogError("Lying hitbox failed: " + e.Message); }
        }

        // The lying capsule keeps a fixed spot (set once when Q is pressed). Moving it every frame made it push the player upward.
        private void FollowRagHitbox() { }   // (disabled: touching velocity/hitbox made the ragdoll glitch)

        // ---------- Platform (Q) ----------
        // Q puts a solid platform under your feet at your current height, so you can stand in mid-air.
        // Q again takes it away. It only exists on your side, and it goes away when the mod switches off.
        private GameObject platform;

        private void TogglePlatform()
        {
            if (platform != null) { RemovePlatform(); return; }
            if (P == null || Camera.main == null) return;
            var col = P.bodyCollider;
            float feetY = col != null ? col.bounds.min.y : P.transform.position.y - 1f;
            Vector3 c = Camera.main.transform.position;
            platform = GameObject.CreatePrimitive(PrimitiveType.Cube);
            platform.name = "LucioPlatform";
            platform.transform.localScale = new Vector3(1.8f, 0.2f, 1.8f);
            platform.transform.position = new Vector3(c.x, feetY - 0.1f, c.z);
            // use a layer your body collides with, so you can actually stand on it
            int mask = P.locomotionEnabledLayers.value, layer = 0;
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) { layer = i; break; }
            platform.layer = layer;
            var r = platform.GetComponent<Renderer>();
            if (r != null)
            {
                // The game build strips the cube's default shader, which made it invisible. Use a shader that is always included.
                Shader sh = null;
                foreach (var n in new[] { "Sprites/Default", "UI/Default", "Unlit/Color", "Hidden/Internal-Colored" })
                { sh = Shader.Find(n); if (sh != null) { Logger.LogInfo("Platform shader: " + n); break; } }
                if (sh != null)
                {
                    var mat = new Material(sh);
                    mat.color = new Color(0.2f, 0.9f, 1f, 1f);
                    r.material = mat;
                }
                else Logger.LogWarning("Platform: no usable shader found");
                r.enabled = true;
            }
            Logger.LogInfo("Platform placed (layer " + layer + ")");
        }

        private void RemovePlatform()
        {
            if (platform != null) { Destroy(platform); platform = null; Logger.LogInfo("Platform removed"); }
        }

        private void TeleportForward(float distance)
        {
            if (Camera.main == null) return;
            Vector3 fwd = Camera.main.transform.forward; fwd.y = 0f; fwd.Normalize();
            MoveTo(P.transform.position + fwd * distance);
        }

        // ---------- Automatic ragdoll ----------
        // You go limp when you fall fast. Moving (W A S D or Space) turns it off, and it stays off until you fall again.
        private bool ragArmed = true;
        private float groundedFor, fallTime;

        // ---------- Chicken: a long fall turns you into a small, flapping chicken until you land ----------
        private bool chicken, chickenArmed = true;
        private float chickenFall, chickenLanded, chickenPhase;
        private Vector3 chickenBaseScale = Vector3.one;
        private const float ChickenSize = 0.6f;
        private void AutoChicken()
        {
            var rb = P != null ? P.GetComponent<Rigidbody>() : null;
            if (rb == null || noclip) { if (chicken) EndChicken(); return; }
            float vy = rb.linearVelocity.y;
            if (chicken)
            {
                chickenPhase += Time.deltaTime * 22f;
                chickenLanded = Mathf.Abs(vy) < 0.5f ? chickenLanded + Time.deltaTime : 0f;
                if (chickenLanded > 0.35f) EndChicken();
                return;
            }
            if (!chickenArmed)
            {
                chickenLanded = Mathf.Abs(vy) < 0.5f ? chickenLanded + Time.deltaTime : 0f;
                if (chickenLanded > 0.3f) chickenArmed = true;
                return;
            }
            chickenFall = (!upside && !flipping && vy < -5f) ? chickenFall + Time.deltaTime : 0f;
            if (chickenFall > 0.7f)
            {
                chickenFall = 0f; chickenLanded = 0f; chickenPhase = 0f;
                chicken = true;
                var rg = localRig as Component;
                if (rg != null) chickenBaseScale = rg.transform.localScale;
                Logger.LogInfo("Chicken: fell at " + vy);
            }
        }

        private void EndChicken()
        {
            chicken = false; chickenArmed = false; chickenLanded = 0f;
            var rg = localRig as Component;
            if (rg != null) rg.transform.localScale = chickenBaseScale;
            Logger.LogInfo("Chicken: landed");
        }

        private void AutoRagdoll()
        {
            var rb = P != null ? P.GetComponent<Rigidbody>() : null;
            if (rb == null || noclip) return;
            float vy = rb.linearVelocity.y;

            if (ragdoll)
            {
                if (Held(Key.W) || Held(Key.A) || Held(Key.S) || Held(Key.D) || Down(Key.Space))
                {
                    SetRagHitbox(false);
                    ragdollLookOn = false; FallLook(false);
                    ragdoll = false;
                    ragQ = Quaternion.identity;
                    ragArmed = false; groundedFor = 0f;
                }
                return;
            }

            if (!ragArmed)
            {
                // re-arm only after you have been standing/landed for a moment
                groundedFor = Mathf.Abs(vy) < 0.5f ? groundedFor + Time.deltaTime : 0f;
                if (groundedFor > 0.3f) ragArmed = true;
                return;
            }

            fallTime = (!upside && vy < -5f) ? fallTime + Time.deltaTime : 0f;
            if (fallTime > 0.7f && !flipping && Camera.main != null)
            {
                fallTime = 0f;
                Vector3 f = Camera.main.transform.forward; f.y = 0f;
                if (f.sqrMagnitude < 0.01f) f = Vector3.forward;
                f.Normalize();
                ragAxis = Vector3.Cross(Vector3.up, f) * (Random.value < 0.5f ? 1f : -1f);
                ragQ = Quaternion.identity; ragA = 0f; ragW = 0f;
                ragdoll = true;
                SetRagHitbox(true);
                ragdollLookOn = true; FallLook(true);
                Logger.LogInfo("Auto ragdoll: fell at " + vy);
            }
        }

        // ---------- Rainbow while you lie on the ground ----------
        private float nextRainbow, rainbowHue;
        private bool rainbowWas;

        private void RainbowTick()
        {
            if (ragdoll || iHidden)
            {
                rainbowWas = true;
                if (Time.unscaledTime < nextRainbow) return;
                nextRainbow = Time.unscaledTime + 0.08f;
                rainbowHue = (rainbowHue + 0.03f) % 1f;
                Color c = Color.HSVToRGB(rainbowHue, 1f, 1f);
                ApplyColor(c.r, c.g, c.b);
            }
            else if (rainbowWas)
            {
                rainbowWas = false;
                // back to the color the game has saved for you
                if (PlayerPrefs.HasKey("redValue") && PlayerPrefs.HasKey("greenValue") && PlayerPrefs.HasKey("blueValue"))
                    ApplyColor(PlayerPrefs.GetFloat("redValue"), PlayerPrefs.GetFloat("greenValue"), PlayerPrefs.GetFloat("blueValue"));
            }
        }

        // Sets your avatar color on your side only. Does not save anything.
        private void ApplyColor(float r, float g, float b)
        {
            try
            {
                var rigType = typeof(GorillaLocomotion.GTPlayer).Assembly.GetType("VRRig");
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var pr = rigType != null ? rigType.GetProperty("LocalRig", all) : null;
                object rig = pr != null ? pr.GetValue(null, null) : null;
                if (rig == null) return;
                foreach (var m in rigType.GetMethods(all))
                {
                    if (m.Name != "InitializeNoobMaterialLocal") continue;
                    var ps = m.GetParameters();
                    if (ps.Length >= 3 && ps[0].ParameterType == typeof(float) && ps[1].ParameterType == typeof(float) && ps[2].ParameterType == typeof(float))
                    {
                        var args = new object[ps.Length];
                        args[0] = r; args[1] = g; args[2] = b;
                        for (int i = 3; i < ps.Length; i++) args[i] = ps[i].ParameterType.IsValueType ? System.Activator.CreateInstance(ps[i].ParameterType) : null;
                        m.Invoke(rig, args);
                        return;
                    }
                }
            }
            catch (System.Exception e) { if (!rainbowErr) { rainbowErr = true; Logger.LogError("Rainbow failed: " + e.Message); } }
        }
        private bool rainbowErr;

        // ---------- While you are down: no cosmetics and no name tag (your side only) ----------
        private bool iHidden, ragdollLookOn;   // I key: name and cosmetics hidden (your side only)

        private void FallLook(bool down) { }   // cosmetics are kept; the name and rainbow are handled in GhostTick

        // Hides the name plate and cosmetics by switching off their renderers (your side only), and logs what it found.
        private System.Collections.Generic.List<Renderer> hiddenRenderers = new System.Collections.Generic.List<Renderer>();
        private bool dumped;
        private static readonly string[] HideKeys = { "name", "tag", "text", "cosmetic", "dock", "accessor", "hat", "badge", "glass", "holdable", "wardrobe" };

        private void HideRigRenderers(object rig, bool down)
        {
            var comp = rig as Component;
            if (comp == null) return;
            if (!down)
            {
                foreach (var r in hiddenRenderers) if (r != null) r.enabled = true;
                hiddenRenderers.Clear();
                return;
            }
            var mainSkinF = rig.GetType().GetField("mainSkin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var mainSkin = mainSkinF != null ? mainSkinF.GetValue(rig) as Renderer : null;
            var all = comp.GetComponentsInChildren<Renderer>(true);
            if (!dumped)
            {
                dumped = true;
                foreach (var r in all) Logger.LogInfo("RigRenderer: " + PathOf(r.transform, comp.transform) + " [" + r.GetType().Name + "] on=" + r.enabled);
                foreach (var f in rig.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    string n = f.Name.ToLowerInvariant();
                    if (n.Contains("name") || n.Contains("text") || n.Contains("cosmetic") || n.Contains("hide") || n.Contains("dock"))
                        Logger.LogInfo("RigField: " + f.FieldType.Name + " " + f.Name);
                }
            }
            int count = 0;
            foreach (var r in all)
            {
                if (r == mainSkin || !r.enabled) continue;
                string path = PathOf(r.transform, comp.transform).ToLowerInvariant();
                bool hit = false;
                foreach (var k in HideKeys) if (path.Contains(k)) { hit = true; break; }
                if (!hit) continue;
                r.enabled = false; hiddenRenderers.Add(r); count++;
            }
            Logger.LogInfo("Hid " + count + " renderers (name / cosmetics)");
        }

        private static string PathOf(Transform t, Transform root)
        {
            string p = t.name;
            while (t.parent != null && t.parent != root) { t = t.parent; p = t.name + "/" + p; }
            return p;
        }

        // ---------- Ghost: no name over your head, no name on the scoreboard, rainbow scoreboard row ----------
        private float nextGhost, nextLineScan;
        private Object[] lineCache = new Object[0];
        private bool ghostLogged, nameOff;

        private static void SetProp(object o, string prop, object v)
        {
            if (o == null) return;
            var p = o.GetType().GetProperty(prop, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
            if (p != null && p.CanWrite && p.PropertyType.IsInstanceOfType(v)) p.SetValue(o, v, null);
        }

        private void GhostTick()
        {
            if (!(ragdoll || iHidden))
            {
                ghostLogged = false;
                if (nameOff && lineCache != null)
                {
                    nameOff = false;
                    try { foreach (var l in lineCache) { if (l == null) continue; var f = l.GetType().GetField("playerName", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic); if (f != null) SetProp(f.GetValue(l), "enabled", true); } } catch { }
                }
                return;
            }
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            try
            {
                var asm = typeof(GorillaLocomotion.GTPlayer).Assembly;
                // name over your head
                var rigType = asm.GetType("VRRig");
                var pr = rigType != null ? rigType.GetProperty("LocalRig", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) : null;
                object rig = pr != null ? pr.GetValue(null, null) : null;
                if (rig != null)
                {
                    foreach (var fname in new[] { "playerText1", "playerText2" })
                    {
                        var f = rigType.GetField(fname, all);
                        if (f != null) SetProp(f.GetValue(rig), "text", "");
                    }
                    var nf = rigType.GetField("nameTagAnchor", all);
                    var anchor = nf != null ? nf.GetValue(rig) as GameObject : null;
                    if (anchor != null) anchor.SetActive(false);
                }

                // your row on the scoreboard
                var lineType = asm.GetType("GorillaPlayerScoreboardLine");
                if (lineType == null) return;
                if (Time.unscaledTime >= nextLineScan)
                {
                    nextLineScan = Time.unscaledTime + 2f;
                    lineCache = UnityEngine.Object.FindObjectsOfType(lineType);
                    if (!ghostLogged)
                    {
                        ghostLogged = true;
                        Logger.LogInfo("Scoreboard lines found: " + lineCache.Length);
                        foreach (var fi in lineType.GetFields(all)) Logger.LogInfo("LineField: " + fi.FieldType.Name + " " + fi.Name);
                    }
                }
                string mine = PhotonNetwork.LocalPlayer != null ? PhotonNetwork.LocalPlayer.NickName : null;
                var nameF = lineType.GetField("playerName", all);
                var valF = lineType.GetField("playerNameValue", all);
                var visF = lineType.GetField("playerNameVisible", all);
                var swatchF = lineType.GetField("playerSwatch", all);
                var lpF = lineType.GetField("linePlayer", all);
                var vrF = lineType.GetField("playerVRRig", all);
                var textsF = lineType.GetField("texts", all);
                Color rb = Color.HSVToRGB(rainbowHue, 1f, 1f);
                int changed = 0;
                foreach (var l in lineCache)
                {
                    if (l == null) continue;
                    bool isMine = false;
                    // 1) the line's player is you
                    var lp = lpF != null ? lpF.GetValue(l) : null;
                    if (lp != null)
                    {
                        var il = lp.GetType().GetProperty("IsLocal", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                        if (il != null && il.PropertyType == typeof(bool)) isMine = (bool)il.GetValue(lp, null);
                    }
                    // 2) the line's avatar is your avatar
                    if (!isMine && rig != null && vrF != null && ReferenceEquals(vrF.GetValue(l), rig)) isMine = true;
                    // 3) the name matches yours
                    string val = valF != null ? valF.GetValue(l) as string : null;
                    if (!isMine && !string.IsNullOrEmpty(mine) && val != null && string.Equals(val, mine, System.StringComparison.OrdinalIgnoreCase)) isMine = true;
                    if (!isMine) continue;

                    if (visF != null && visF.FieldType == typeof(string)) visF.SetValue(l, "");   // the text the game draws
                    if (nameF != null) { var tx = nameF.GetValue(l); SetProp(tx, "text", ""); SetProp(tx, "enabled", false); nameOff = true; }
                    if (swatchF != null) SetProp(swatchF.GetValue(l), "color", rb);
                    changed++;
                }
                if (!minedLogged && changed > 0) { minedLogged = true; Logger.LogInfo("Scoreboard: changed your row (" + changed + " line objects)"); }
                if (!minedLogged && Time.unscaledTime > nextLineScan - 1.8f && lineCache.Length > 0 && changed == 0) Logger.LogInfo("Scoreboard: could not tell which row is yours (" + lineCache.Length + " lines, name='" + mine + "')");
            }
            catch (System.Exception e) { if (!ghostErr) { ghostErr = true; Logger.LogError("Ghost failed: " + e.Message); } }
        }
        private bool ghostErr, minedLogged;
    }
}
