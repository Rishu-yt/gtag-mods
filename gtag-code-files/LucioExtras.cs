using System.Collections;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace LucioExtras
{
    // Add-on for LucioKeys: blue menu, swim fix, green hand markers (only you see them).
    [BepInDependency("com.example.luciokeys")]
    [BepInPlugin("com.example.lucioextras", "LucioExtras", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Color Blue = new Color(0.05f, 0.15f, 0.6f, 0.96f);
        static Plugin me;
        BaseUnityPlugin lucio;
        readonly GameObject[] dots = new GameObject[2];
        readonly Transform[] hands = new Transform[2];
        float nextFind;
        Rigidbody floating;
        bool gravityWas;

        T Get<T>(string name)
        {
            var f = lucio.GetType().GetField(name, All);
            return f == null ? default(T) : (T)f.GetValue(lucio);
        }
        object Call(string name, params object[] args)
        {
            var m = lucio.GetType().GetMethod(name, All);
            return m == null ? null : m.Invoke(lucio, args);
        }

        void Start()
        {
            me = this;
            lucio = Chainloader.PluginInfos["com.example.luciokeys"].Instance;
            var h = new Harmony("com.example.lucioextras");
            var t = lucio.GetType();
            Patch(h, t, "Render3DMenu", null, "MenuPost");
            Patch(h, t, "MenuGui", "GuiPre", null);
            Patch(h, t, "SwimTick", "SwimPre", null);
            var allowed = t.GetMethod("InAllowedRoom", BindingFlags.Static | BindingFlags.NonPublic);
            if (allowed == null) Logger.LogWarning("Not found: InAllowedRoom");
            else h.Patch(allowed, null, new HarmonyMethod(typeof(Plugin).GetMethod("RoomPost", BindingFlags.Static | BindingFlags.NonPublic)));
        }

        void Patch(Harmony h, System.Type t, string method, string pre, string post)
        {
            var target = t.GetMethod(method, All);
            if (target == null) { Logger.LogWarning("Not found: " + method); return; }
            h.Patch(target,
                pre == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic)),
                post == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(post, BindingFlags.Static | BindingFlags.NonPublic)));
        }

        // LucioKeys also works in private rooms running a modded mode. Never in public ones.
        static void RoomPost(ref bool __result)
        {
            var room = Photon.Pun.PhotonNetwork.CurrentRoom;
            object mode;
            if (!__result && Photon.Pun.PhotonNetwork.InRoom && room != null && !room.IsVisible
                && room.CustomProperties.TryGetValue("gameMode", out mode) && mode != null
                && mode.ToString().ToUpper().Contains("MODDED"))
                __result = true;
        }

        // VR menu: repaint the biggest flat panel, which is the background.
        static void MenuPost()
        {
            var root = me.Get<GameObject>("menuRoot");
            if (root == null) return;
            Renderer back = null;
            float best = 0f;
            // The panel built last is the current one (old ones are destroyed at the end of the frame).
            foreach (Transform child in root.transform)
            {
                var r = child.GetComponent<Renderer>();
                float area = Mathf.Abs(child.localScale.x * child.localScale.y);
                if (r != null && child.GetComponent<TextMesh>() == null && area >= best) { best = area; back = r; }
            }
            var mat = me.Call("menuMat", Blue) as Material;
            if (back != null && mat != null) back.sharedMaterial = mat;
        }

        // Desktop menu: paint a blue panel behind the buttons.
        static void GuiPre()
        {
            if (!me.Get<bool>("menuOpen") || (bool)me.Call("VrActive")) return;
            var buttons = me.Get<ICollection>("menuBtns");
            var old = GUI.color;
            GUI.color = Blue;
            GUI.DrawTexture(new Rect(40f, 40f, 520f, 40 + buttons.Count * 46), Texture2D.whiteTexture);
            GUI.color = old;
        }

        // Swimming used to stop dead on touching anything. Slide along the surface instead.
        static void SwimPre()
        {
            if (!me.Get<bool>("swimOn")) return;
            var player = GorillaLocomotion.GTPlayer.Instance;
            var rb = player == null ? null : player.GetComponent<Rigidbody>();
            var field = me.lucio.GetType().GetField("swimVel", All);
            if (rb == null || field == null) return;
            var v = (Vector3)field.GetValue(me.lucio);
            RaycastHit hit;
            if (v.sqrMagnitude > 0.0001f && rb.SweepTest(v.normalized, out hit, v.magnitude * Time.deltaTime + 0.05f))
                field.SetValue(me.lucio, Vector3.ProjectOnPlane(v, hit.normal));
        }

        // Swimming also sank slowly because gravity stayed on.
        void FixSink(bool swimming)
        {
            if (swimming && floating == null)
            {
                var player = GorillaLocomotion.GTPlayer.Instance;
                floating = player == null ? null : player.GetComponent<Rigidbody>();
                if (floating != null) { gravityWas = floating.useGravity; floating.useGravity = false; }
            }
            else if (!swimming && floating != null)
            {
                floating.useGravity = gravityWas;
                floating = null;
            }
        }

        void LateUpdate()
        {
            if (lucio == null) return;
            bool active = lucio.enabled && Get<bool>("wasActive");
            FixSink(active && Get<bool>("swimOn"));

            if (active && Time.unscaledTime >= nextFind)
            {
                nextFind = Time.unscaledTime + 3f;
                for (int i = 0; i < 2; i++)
                {
                    var list = Call("FindHandTransforms", i == 0) as IList;
                    hands[i] = list != null && list.Count > 0 ? list[0] as Transform : null;
                }
            }
            for (int i = 0; i < 2; i++)
            {
                bool show = active && hands[i] != null;
                if (show && dots[i] == null)
                {
                    var mat = Call("menuMat", new Color(0.1f, 1f, 0.2f, 0.45f)) as Material;
                    if (mat == null) continue;
                    dots[i] = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    Destroy(dots[i].GetComponent<Collider>());
                    dots[i].transform.localScale = Vector3.one * 0.09f;
                    dots[i].GetComponent<Renderer>().sharedMaterial = mat;
                }
                if (dots[i] == null) continue;
                dots[i].SetActive(show);
                if (show) dots[i].transform.position = hands[i].position;
            }
        }
    }
}
