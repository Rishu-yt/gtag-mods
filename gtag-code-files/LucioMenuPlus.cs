using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LucioMenuPlus
{
    // Adds two buttons to the first page group of the LucioKeys menu:
    //   WalkSim - same switch and same modded-room rule as Ctrl+Shift+S
    //   Freeze  - others see you standing still while you move (S+L)
    // Also fixes WalkSim leaving your arms stuck after it is turned off.
    // Freeze needs a real modded lobby in a no-tag mode, and switches itself off anywhere else.
    [BepInPlugin("com.example.luciomenuplus", "LucioMenuPlus", "1.5.0")]
    [BepInDependency("com.example.luciokeys")]
    [BepInDependency("com.example.lucioextras", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.example.walktoggle", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.kylethescientist.gorillatag.walksimulator", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static Plugin me;
        static bool frozen, havePose;
        static InputStruct pose;

        BaseUnityPlugin lucio, walkToggle;
        MethodInfo madd, scaleOk;
        bool walkClicked;
        string toast = "";
        float toastUntil;

        void Awake()
        {
            me = this;
            lucio = Find("com.example.luciokeys");
            walkToggle = Find("com.example.walktoggle");
            var h = new Harmony("com.example.luciomenuplus");
            madd = lucio == null ? null : lucio.GetType().GetMethod("MAdd", All);
            scaleOk = lucio == null ? null : lucio.GetType().GetMethod("ScaleOk", All);
            if (madd != null) h.Patch(madd, postfix: new HarmonyMethod(typeof(Plugin), "MenuPost"));
            else Logger.LogWarning("Menu not found; keys still work");
            try { MenuLook.Install(h, lucio, Logger); }
            catch (Exception e) { Logger.LogWarning("New menu look not installed: " + e.Message); }
            var write = AccessTools.Method(AccessTools.TypeByName("VRRig"), "SerializeWriteShared");
            if (write != null) h.Patch(write, postfix: new HarmonyMethod(typeof(Plugin), "WritePost"));
            else Logger.LogWarning("SerializeWriteShared not found; Freeze will not work");
            var walkSim = Find("com.kylethescientist.gorillatag.walksimulator");
            var setEnabled = walkSim == null ? null : walkSim.GetType().GetMethod("set_Enabled", All);
            if (setEnabled != null) h.Patch(setEnabled, prefix: new HarmonyMethod(typeof(Plugin), "WalkOffPre"));
            else Logger.LogWarning("WalkSim not found; arm fix not installed");
            Logger.LogInfo("Menu buttons ready: WalkSim, Freeze");
        }

        static BaseUnityPlugin Find(string guid)
        {
            BepInEx.PluginInfo info;
            return Chainloader.PluginInfos.TryGetValue(guid, out info) ? info.Instance : null;
        }

        static string OnOff(bool b) { return b ? "ON" : "OFF"; }

        // The voice changer is the last button on the first tab, so ours go right after it.
        static void MenuPost(object __instance, object __0, string __1)
        {
            if (__1 == null || !__1.StartsWith("Voice changer (F2)")) return;
            me.madd.Invoke(__instance, new object[] { __0, me.InVr() ? "WalkSim (keyboard only, not in VR)" : "WalkSim (Ctrl+Shift+S): " + OnOff(me.WalkOn()), new Action(me.ClickWalk) });
            me.madd.Invoke(__instance, new object[] { __0, "Freeze me (S+L): " + OnOff(frozen), new Action(me.ToggleFreeze) });
        }

        // Only the pose is held. Everything else the game sends stays live.
        static void WritePost(ref InputStruct __result)
        {
            if (!frozen) { havePose = false; return; }
            if (!havePose) { pose = __result; havePose = true; return; }
            __result.headRotation = pose.headRotation;
            __result.rotation = pose.rotation;
            __result.usingNewIK = pose.usingNewIK;
            __result.bodyRotation = pose.bodyRotation;
            __result.leftUpperArmRotation = pose.leftUpperArmRotation;
            __result.rightUpperArmRotation = pose.rightUpperArmRotation;
            __result.leftHandLong = pose.leftHandLong;
            __result.rightHandLong = pose.rightHandLong;
            __result.position = pose.position;
            __result.handPosition = pose.handPosition;
        }

        // WalkSim destroys its Rig when it turns off, but not the hand and head drivers the Rig made.
        // They stay switched on and keep hold of the arms. Release them while the Rig still exists.
        static void WalkOffPre(object __instance, bool __0)
        {
            if (__0) return;
            try
            {
                var rigType = __instance.GetType().Assembly.GetType("WalkSimulator.Rigging.Rig");
                var getRig = rigType == null ? null : rigType.GetMethod("get_Instance", All);
                var rig = getRig == null ? null : getRig.Invoke(null, null) as UnityEngine.Object;
                if (rig == null) return;
                try { rigType.GetMethod("set_Animator", All).Invoke(rig, new object[] { null }); }   // normal cleanup
                catch (Exception e) { me.Logger.LogWarning("WalkSim cleanup: " + (e.InnerException ?? e).Message); }
                int released = 0;
                foreach (var name in new[] { "leftHand", "rightHand", "headDriver" })
                {
                    var f = rigType.GetField(name, All);
                    var driver = f == null ? null : f.GetValue(rig) as Behaviour;
                    if (driver == null) continue;
                    driver.enabled = false;            // its OnDisable gives the arm back
                    Destroy(driver.gameObject);
                    released++;
                }
                me.Logger.LogInfo("WalkSim off: released " + released + " drivers");
            }
            catch (Exception e) { me.Logger.LogWarning("Arm fix: " + (e.InnerException ?? e).Message); }
        }

        bool FreezeAllowed()
        {
            var room = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom : null;
            if (room == null || room.IsVisible || lucio == null || scaleOk == null) return false;
            object mode;
            return room.CustomProperties.TryGetValue("gameMode", out mode) && mode != null
                && mode.ToString().Contains("MODDED_") && (bool)scaleOk.Invoke(lucio, null);
        }

        void ToggleFreeze()
        {
            if (frozen) { frozen = false; Show("Freeze me OFF"); }
            else if (!FreezeAllowed()) Show("Freeze needs a private modded lobby with no tag");
            else { havePose = false; frozen = true; Show("Freeze me ON: you look frozen, but you can move"); }
        }

        bool WalkOn()
        {
            var f = walkToggle == null ? null : walkToggle.GetType().GetField("on", All);
            return f != null && (bool)f.GetValue(walkToggle);
        }

        object Lucio(string method, params object[] args)
        {
            var m = lucio == null ? null : lucio.GetType().GetMethod(method, All);
            return m == null ? null : m.Invoke(lucio, args);
        }

        bool InVr() { return Lucio("VrActive") as bool? ?? false; }

        // WalkSim pauses LucioKeys, and the menu with it. The normal menu buttons (F1, or grip + A/B/X/Y in VR)
        // now switch WalkSim off and bring the menu back.
        bool comboHeld;
        int openAt = -1;
        void MenuRescue()
        {
            if (openAt >= 0 && Time.frameCount >= openAt)
            {
                openAt = -1;
                var open = lucio.GetType().GetField("menuOpen", All);
                if (lucio.enabled && open != null && !(bool)open.GetValue(lucio)) Lucio("OpenMenu", InVr());
            }
            if (lucio == null || !WalkOn()) { comboHeld = true; return; }   // a held button must be let go first
            bool inVr = InVr();
            bool combo = inVr && (Lucio("AnyGrip") as bool? ?? false) && (Lucio("FaceBtnHeld") as bool? ?? false);
            var k = Keyboard.current;
            bool f1 = k != null && k.f1Key.wasPressedThisFrame;
            bool pressed = f1 || (combo && !comboHeld);
            comboHeld = combo;
            if (!pressed) return;
            var prev = lucio.GetType().GetField("menuComboPrev", All);
            if (prev != null) prev.SetValue(lucio, true);   // so the same press does not also close the menu
            SwitchWalk();
            openAt = Time.frameCount + 2;
        }

        // The menu redraws right after a click, so switch on the next frame.
        void ClickWalk() { walkClicked = true; }

        void SwitchWalk()
        {
            if (walkToggle == null) { Show("WalkToggle is not installed"); return; }
            var t = walkToggle.GetType();
            var walk = t.GetProperty("Walk", All).GetValue(walkToggle, null);
            if (WalkOn()) { t.GetMethod("TurnOff", All).Invoke(walkToggle, new object[] { "WalkSim OFF" }); return; }
            if (walk == null) { Show("WalkSim is not loaded"); return; }
            if (InVr()) { Show("WalkSim is for keyboard and mouse, not VR"); return; }
            if (!(bool)t.GetMethod("Allowed", All).Invoke(walkToggle, null)) { Show("WalkSim needs a modded lobby (this one is not)"); return; }
            lucio.GetType().GetMethod("CloseMenu", All).Invoke(lucio, null);
            t.GetField("on", All).SetValue(walkToggle, true);
            t.GetMethod("PauseLucio", All).Invoke(walkToggle, null);
            t.GetMethod("SetWalk", All).Invoke(walkToggle, new object[] { walk, true });
            Show("WalkSim ON (Ctrl+Shift+S turns it off)");
        }

        void Update()
        {
            MenuLook.TakeOver();
            YellowDot.HideIfClosed();
            try
            {
                if (walkClicked) { walkClicked = false; SwitchWalk(); }
                MenuRescue();
                if (frozen && !FreezeAllowed()) { frozen = false; Show("Freeze me OFF"); }
                var k = Keyboard.current;
                if (k == null || !k.sKey.isPressed || !k.lKey.wasPressedThisFrame || k.ctrlKey.isPressed || k.altKey.isPressed) return;
                var typing = lucio == null ? null : lucio.GetType().GetField("typing", All);
                if (typing != null && (bool)typing.GetValue(lucio)) return;
                ToggleFreeze();
            }
            catch (Exception e) { frozen = false; Logger.LogWarning("LucioMenuPlus: " + (e.InnerException ?? e).Message); }
        }

        void OnDisable() { frozen = false; }

        void Show(string text) { toast = text; toastUntil = Time.unscaledTime + 3f; Logger.LogInfo(text); }

        void OnGUI() { if (Time.unscaledTime < toastUntil) GUI.Label(new Rect(20, 50, 700, 30), toast); }
    }

    // Plain red menu with [RishuYtMenu] at the top, on the PC screen and in VR.
    static class MenuLook
    {
        const string Title = "[RishuYtMenu]";
        const float Unit = 520f, Left = 40f, Top = 40f, TitleH = 46f, Pad = 14f;
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static readonly Color Panel = new Color(0.86f, 0.10f, 0.10f, 1f);
        static readonly Color Row = new Color(0.70f, 0.05f, 0.05f, 1f);
        static readonly Color On = new Color(1f, 0.92f, 0.92f, 1f);
        static readonly Color Tab = new Color(0.58f, 0.03f, 0.03f, 1f);
        static readonly Color Red = new Color(0.45f, 0.02f, 0.02f, 1f);
        static readonly Color Ink = new Color(1f, 1f, 1f, 1f);

        static readonly Color OnInk = new Color(0.70f, 0.02f, 0.02f, 1f);   // red text on the light ON buttons
        static readonly Color Hover = new Color(1f, 0.30f, 0.30f, 1f);

        static BaseUnityPlugin lucio;
        static BepInEx.Logging.ManualLogSource log;
        static Harmony harmony;
        static FieldInfo open, btns, root, cx, cy, w, h, text, act, col, rend, hover;
        static MethodInfo vr, gui, render;
        static bool took, broken;
        static GUIStyle button, title, hint;
        static Font font;

        internal static void Install(Harmony harm, BaseUnityPlugin plugin, BepInEx.Logging.ManualLogSource logger)
        {
            lucio = plugin; log = logger; harmony = harm;
            var t = lucio.GetType();
            var b = t.GetNestedType("MBtn", BindingFlags.Public | BindingFlags.NonPublic);
            open = Need(t, "menuOpen"); btns = Need(t, "menuBtns"); root = Need(t, "menuRoot");
            cx = Need(b, "cx"); cy = Need(b, "cy"); w = Need(b, "w"); h = Need(b, "h");
            text = Need(b, "text"); act = Need(b, "act"); col = Need(b, "col");
            rend = b.GetField("rend", All); hover = t.GetField("menuHover", All);
            var pointer = t.GetMethod("VrMenuPointer", All);
            if (pointer != null && rend != null && hover != null) harm.Patch(pointer, postfix: new HarmonyMethod(typeof(MenuLook), "PointerPostfix"));
            vr = t.GetMethod("VrActive", All); gui = t.GetMethod("MenuGui", All); render = t.GetMethod("Render3DMenu", All);
            if (vr == null || gui == null || render == null) throw new MissingMethodException("menu drawing");
            YellowDot.Install(harm, plugin, logger);
            var add = t.GetMethod("AddBtn", All);
            if (add != null) harm.Patch(add, prefix: new HarmonyMethod(typeof(MenuLook), "AddPrefix"));
            harm.Patch(gui, prefix: new HarmonyMethod(typeof(MenuLook), "GuiPrefix"));
            harm.Patch(render, prefix: new HarmonyMethod(typeof(MenuLook), "RenderPrefix"),
                postfix: new HarmonyMethod(typeof(MenuLook), "RenderPostfix") { priority = Priority.Last });
        }

        static FieldInfo Need(Type t, string name)
        {
            var f = t == null ? null : t.GetField(name, All);
            if (f == null) throw new MissingFieldException(name);
            return f;
        }

        // LucioExtras paints the old menu blue. Its patches go on in Start, so take them off on the first Update.
        internal static void TakeOver()
        {
            if (took || gui == null) return;
            took = true;
            try
            {
                harmony.Unpatch(gui, HarmonyPatchType.Prefix, "com.example.lucioextras");
                harmony.Unpatch(render, HarmonyPatchType.Postfix, "com.example.lucioextras");
                log.LogInfo("Menu look ready: " + Title);
            }
            catch (Exception e) { log.LogWarning("Old blue menu still on: " + e.Message); }
        }

        // The 7th row used to overlap Prev / Stop / Next, so move that bottom row down.
        static void AddPrefix(ref float __1) { if (__1 < -0.35f) __1 = -0.41f; }

        static bool IsOn(string s) { return s != null && s.EndsWith(": ON"); }

        // The VR pointer highlights in blue; use bright red.
        static void PointerPostfix()
        {
            try
            {
                var list = btns.GetValue(lucio) as IList;
                int i = (int)hover.GetValue(lucio);
                if (list == null || i < 0 || i >= list.Count) return;
                var r = rend.GetValue(list[i]) as Renderer;
                if (r != null && r.sharedMaterial != null && !IsOn((string)text.GetValue(list[i]))) r.sharedMaterial.color = Hover;
            }
            catch (Exception) { }
        }

        static Color ColorFor(object b)
        {
            var s = (string)text.GetValue(b) ?? "";
            if (s == "Close" || s == "Stop all sounds") return Red;
            if (IsOn(s)) return On;
            return (float)w.GetValue(b) > 0.5f ? Row : Tab;
        }

        static GUIStyle Flat(Color c)
        {
            var tex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };   // survives map changes
            tex.SetPixel(0, 0, c);
            tex.Apply();
            var st = new GUIStyle();
            st.normal.background = tex;
            st.normal.textColor = Ink;
            st.alignment = TextAnchor.MiddleCenter;
            st.clipping = TextClipping.Clip;
            return st;
        }

        static void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        static bool GuiPrefix()
        {
            if (broken) return true;
            if (!(bool)open.GetValue(lucio) || (bool)vr.Invoke(lucio, null)) return false;
            var oldMatrix = GUI.matrix;
            var oldDepth = GUI.depth;
            Action clicked = null;
            try
            {
                if (button == null)
                {
                    button = Flat(Color.clear); button.fontSize = 17;
                    title = Flat(Color.clear); title.fontSize = 26; title.fontStyle = FontStyle.Bold;
                    hint = Flat(Color.clear); hint.fontSize = 13;
                }
                float height = TitleH + 0.845f * Unit + Pad + 20f;
                // Bigger on high-resolution screens, and always small enough to fit.
                float scale = Mathf.Clamp(Screen.height / 1000f, 0.5f, 3f);
                scale = Mathf.Min(scale, Screen.height / (height + 2f * Top), Screen.width / (Unit + 2f * Left));
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                GUI.depth = -1000;

                Fill(new Rect(Left - 2f, Top - 2f, Unit + 4f, height + 4f), new Color(0.45f, 0.02f, 0.02f, 1f));
                Fill(new Rect(Left, Top, Unit, height), Panel);
                GUI.Label(new Rect(Left, Top, Unit, TitleH), Title, title);

                var mouse = Event.current.mousePosition;
                foreach (var b in (IEnumerable)btns.GetValue(lucio))
                {
                    float bw = (float)w.GetValue(b) * Unit, bh = (float)h.GetValue(b) * Unit;
                    var r = new Rect(Left + Unit * 0.5f + (float)cx.GetValue(b) * Unit - bw * 0.5f,
                                     Top + TitleH + (0.385f - (float)cy.GetValue(b)) * Unit - bh * 0.5f, bw, bh);
                    var c = ColorFor(b);
                    bool lit = IsOn((string)text.GetValue(b));
                    Fill(r, r.Contains(mouse) && !lit ? Hover : c);
                    button.normal.textColor = lit ? OnInk : Ink;
                    if (GUI.Button(r, (string)text.GetValue(b), button)) clicked = act.GetValue(b) as Action;
                }
                GUI.Label(new Rect(Left, Top + height - 24f, Unit, 20f), "F1 closes the menu", hint);
            }
            catch (Exception e) { broken = true; log.LogWarning("Menu look: " + (e.InnerException ?? e).Message + " (using the old menu)"); }
            finally { GUI.matrix = oldMatrix; GUI.depth = oldDepth; }
            if (clicked != null) clicked();   // after the loop, because a click rebuilds the button list
            return false;
        }

        // Every redraw made new materials and never freed the old ones.
        static void RenderPrefix()
        {
            var go = root.GetValue(lucio) as GameObject;
            if (go == null) return;
            foreach (Transform child in go.transform)
            {
                var r = child.GetComponent<Renderer>();
                if (r != null && child.GetComponent<TextMesh>() == null && r.sharedMaterial != null) UnityEngine.Object.Destroy(r.sharedMaterial);
            }
            // Set button colors first: the VR pointer puts this color back after highlighting.
            foreach (var b in (IEnumerable)btns.GetValue(lucio)) col.SetValue(b, ColorFor(b));
        }

        static void RenderPostfix()
        {
            try
            {
                var go = root.GetValue(lucio) as GameObject;
                if (go == null) return;
                Transform back = null;
                foreach (Transform child in go.transform)
                {
                    var tm = child.GetComponent<TextMesh>();
                    bool panel = tm == null && child.localPosition.z > 0.001f;
                    if (tm != null) tm.color = IsOn(tm.text) ? OnInk : Ink;
                    else if (panel) back = child;   // the last one is the current panel
                    // These see-through materials are otherwise drawn by distance, which can put the panel over the buttons.
                    var cr = child.GetComponent<Renderer>();
                    if (cr != null) cr.sortingOrder = tm != null ? 12 : panel ? 10 : 11;
                }
                if (back != null)
                {
                    back.localScale = new Vector3(1f, 1.01f, 1f);
                    back.localPosition = new Vector3(0f, 0.025f, 0.01f);
                    var r = back.GetComponent<Renderer>();
                    if (r != null && r.sharedMaterial != null) r.sharedMaterial.color = Panel;
                }
                if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                var label = new GameObject("title");
                label.transform.SetParent(go.transform, false);
                label.transform.localPosition = new Vector3(0f, 0.45f, -0.003f);
                var t = label.AddComponent<TextMesh>();
                t.text = Title; t.font = font; t.fontSize = 64; t.characterSize = 0.016f;
                t.anchor = TextAnchor.MiddleCenter; t.alignment = TextAlignment.Center; t.color = Ink;
                var lr = label.GetComponent<MeshRenderer>();
                lr.sharedMaterial = font.material;
                lr.sortingOrder = 12;
                log.LogInfo("VR menu drawn: " + ((IList)btns.GetValue(lucio)).Count + " buttons, shader " + (back == null ? "?" : back.GetComponent<Renderer>().sharedMaterial.shader.name));
            }
            catch (Exception e) { log.LogWarning("VR menu look: " + e.Message); }
        }
    }

    // VR menu: a small yellow dot in front of the right hand does the clicking, instead of the finger.
    static class YellowDot
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const float Ahead = 0.08f, Size = 0.02f;   // meters: distance from the hand, and width of the dot
        static readonly Color Yellow = new Color(1f, 0.9f, 0f, 1f);

        static BaseUnityPlugin lucio;
        static FieldInfo open, root, hands, touch;
        static MethodInfo vr, sizeK, mat;
        static GameObject dot;

        internal static void Install(Harmony harm, BaseUnityPlugin plugin, BepInEx.Logging.ManualLogSource log)
        {
            lucio = plugin;
            var t = lucio.GetType();
            open = t.GetField("menuOpen", All); root = t.GetField("menuRoot", All);
            hands = t.GetField("rightHandTs", All); touch = t.GetField("menuTouch", All);
            vr = t.GetMethod("VrActive", All); sizeK = t.GetMethod("SizeK", All); mat = t.GetMethod("menuMat", All);
            var tip = t.GetMethod("FingerTipPos", All);
            if (open == null || root == null || hands == null || touch == null || vr == null || sizeK == null || mat == null || tip == null)
            { open = null; log.LogWarning("Yellow dot not installed; the finger still clicks"); return; }
            harm.Patch(tip, prefix: new HarmonyMethod(typeof(YellowDot), "TipPrefix"));
        }

        // LucioKeys asks where the fingertip is, only while the VR menu is open. Answer with the dot.
        static bool TipPrefix(ref Vector3 __result)
        {
            var list = hands.GetValue(lucio) as IList;
            var hand = list == null || list.Count == 0 ? null : list[0] as Transform;
            var menu = root.GetValue(lucio) as GameObject;
            if (hand == null || menu == null) return true;
            float k = (float)sizeK.Invoke(lucio, null);
            var pos = hand.position + hand.forward * (Ahead * k);
            if (dot == null)
            {
                dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                dot.name = "RishuYtMenu dot";
                UnityEngine.Object.Destroy(dot.GetComponent<Collider>());
                var r = dot.GetComponent<Renderer>();
                r.sharedMaterial = mat.Invoke(lucio, new object[] { Yellow }) as Material;
                r.sortingOrder = 100;   // stays visible over the menu
            }
            if (!dot.activeSelf) dot.SetActive(true);
            dot.transform.position = pos;
            dot.transform.localScale = Vector3.one * (Size * k * ((bool)touch.GetValue(lucio) ? 1.5f : 1f));   // grows on a click
            // The menu clicks 0.07 units before contact. Step back so it clicks when the dot really touches.
            var m = menu.transform;
            float early = 0.07f * m.lossyScale.z - Size * 0.5f * k;
            __result = pos - m.forward * Mathf.Max(0f, early);
            return false;
        }

        internal static void HideIfClosed()
        {
            if (dot == null || !dot.activeSelf || open == null) return;
            if (!lucio.enabled || !(bool)open.GetValue(lucio) || !(bool)vr.Invoke(lucio, null)) dot.SetActive(false);
        }
    }
}
