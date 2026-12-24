using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace NoFocus
{
    // Lets mod keys work while the game window is not selected. F8 turns this on/off.
    [BepInPlugin("com.example.nofocus", "NoFocus", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        readonly List<KeyValuePair<int, Key>> map = new List<KeyValuePair<int, Key>>();
        readonly List<Key> down = new List<Key>();
        bool on = true, sending, f8Was, runWas;
        InputSettings.BackgroundBehavior behaviorWas;
        string toast = ""; float toastUntil;

        void Add(int code, Key key) { map.Add(new KeyValuePair<int, Key>(code, key)); }
        static bool IsDown(int code) { return (GetAsyncKeyState(code) & 0x8000) != 0; }

        void Awake()
        {
            for (int i = 0; i < 26; i++) Add(0x41 + i, (Key)((int)Key.A + i));
            for (int i = 1; i <= 9; i++) Add(0x30 + i, (Key)((int)Key.Digit1 + i - 1));
            Add(0x30, Key.Digit0);
            Add(0x20, Key.Space); Add(0x09, Key.Tab); Add(0x1B, Key.Escape);
            Add(0xA0, Key.LeftShift); Add(0xA1, Key.RightShift);
            Add(0xA2, Key.LeftCtrl); Add(0xA3, Key.RightCtrl);
            Add(0xA4, Key.LeftAlt); Add(0xA5, Key.RightAlt);
            Add(0x25, Key.LeftArrow); Add(0x26, Key.UpArrow); Add(0x27, Key.RightArrow); Add(0x28, Key.DownArrow);
            Add(0x70, Key.F1);
        }

        void OnEnable()
        {
            runWas = Application.runInBackground;
            behaviorWas = InputSystem.settings.backgroundBehavior;
            Apply();
        }

        void Apply()
        {
            Application.runInBackground = on || runWas;
            InputSystem.settings.backgroundBehavior = on ? InputSettings.BackgroundBehavior.IgnoreFocus : behaviorWas;
        }

        // Let go of every key we were holding, so none stays stuck.
        void Release()
        {
            if (sending && Keyboard.current != null) InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
            sending = false;
        }

        void OnDisable()
        {
            Release();
            Application.runInBackground = runWas;
            InputSystem.settings.backgroundBehavior = behaviorWas;
        }

        void Update()
        {
            bool f8 = IsDown(0x77);
            if (f8 && !f8Was)
            {
                on = !on;
                if (!on) Release();
                Apply();
                toast = on ? "Keys work without focus (F8)" : "Keys need the game window (F8)";
                toastUntil = Time.unscaledTime + 3f;
            }
            f8Was = f8;

            if (!on || Application.isFocused || Keyboard.current == null) { Release(); return; }
            down.Clear();
            foreach (var pair in map) if (IsDown(pair.Key)) down.Add(pair.Value);
            InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(down.ToArray()));
            sending = true;
        }

        void OnGUI()
        {
            if (Time.unscaledTime < toastUntil) GUI.Label(new Rect(20, 45, 600, 30), toast);
        }
    }
}
