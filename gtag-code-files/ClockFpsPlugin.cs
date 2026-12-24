using System;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.XR;

namespace GTClockFps
{
    // A small, local-only, cosmetic overlay locked to the top-right corner of your view:
    // clock, FPS, your own refresh rate, your own platform, and a repeating countdown timer.
    // It does not touch networking, movement, physics, other players, or any game systems.
    [BepInPlugin("com.example.gtclockfps", "GT Clock and FPS", "1.1.0")]
    public class ClockFpsPlugin : BaseUnityPlugin
    {
        private ConfigEntry<bool> showClock;
        private ConfigEntry<bool> showFps;
        private ConfigEntry<bool> use24Hour;
        private ConfigEntry<bool> showHz;
        private ConfigEntry<bool> showPlatform;
        private ConfigEntry<bool> showTimer;
        private ConfigEntry<int> timerMinutes;
        private ConfigEntry<int> fontSize;
        private ConfigEntry<float> textScale;
        private ConfigEntry<float> posX;
        private ConfigEntry<float> posY;
        private ConfigEntry<float> posZ;

        private string platformName;
        private float nextHzCheck;
        private string hzText = "";
        private float timerStart;
        private TextMesh text;
        private float smoothedDelta = 1f / 72f;

        // Menu (press A to open): left stick up/down to move, A to change the highlighted row, B to close.
        // Rows: 0 Clock, 1 FPS, 2 Refresh rate, 3 Platform, 4 Timer on/off, 5 Timer length.
        private const int MenuRows = 6;
        private static readonly int[] MenuChoices = { 1, 2, 5, 10, 15, 20, 30, 60 };
        private bool menuOpen;
        private int menuIndex;
        private bool prevA;
        private bool prevB;
        private int prevStickDir;

        private void Awake()
        {
            showClock = Config.Bind("Display", "ShowClock", true, "Show the time of day.");
            showFps = Config.Bind("Display", "ShowFps", true, "Show frames per second.");
            use24Hour = Config.Bind("Display", "Use24Hour", false, "Use a 24 hour clock.");
            showHz = Config.Bind("Display", "ShowRefreshRate", true, "Show your own display or headset refresh rate (Hz).");
            showPlatform = Config.Bind("Display", "ShowPlatform", true, "Show which platform your own copy of the game runs from (Steam or Meta).");
            showTimer = Config.Bind("Timer", "ShowTimer", true, "Show a countdown timer that restarts when it reaches zero.");
            timerMinutes = Config.Bind("Timer", "TimerMinutes", 10, "Length of the repeating countdown in minutes.");
            fontSize = Config.Bind("Style", "FontSize", 14, "Font size.");
            textScale = Config.Bind("Style", "TextScale", 0.64f, "How big the text looks in your view. Raise it if the text is too small.");
            posX = Config.Bind("Position", "X", 0.22f, "Left/right position in your view. Higher is further right.");
            posY = Config.Bind("Position", "Y", 0.16f, "Up/down position in your view. Higher is further up.");
            posZ = Config.Bind("Position", "Z", 0.8f, "Distance in front of your eyes.");

            platformName = DetectPlatform();
            timerStart = Time.unscaledTime;
        }

        // Works out the platform of YOUR install from the game's folder path. Local only.
        private static string DetectPlatform()
        {
            string path = (Application.dataPath ?? "").ToLowerInvariant();
            if (path.Contains("steamapps")) return "Steam";
            if (path.Contains("oculus") || path.Contains("another-axiom")) return "Meta (PC)";
            return "PC";
        }

        // Tries the headset refresh rate first, then falls back to the display refresh rate.
#pragma warning disable CS0618
        private static int ReadRefreshRate()
        {
            try
            {
                Type xr = Type.GetType("UnityEngine.XR.XRDevice, UnityEngine.VRModule");
                if (xr != null)
                {
                    var prop = xr.GetProperty("refreshRate");
                    if (prop != null)
                    {
                        float hz = Convert.ToSingle(prop.GetValue(null, null));
                        if (hz > 1f) return Mathf.RoundToInt(hz);
                    }
                }
            }
            catch (Exception) { /* fall through to display value */ }
            return Screen.currentResolution.refreshRate;
        }
#pragma warning restore CS0618

        private void EnsureText()
        {
            if (text != null) return;
            Camera cam = Camera.main;
            if (cam == null) return; // wait until the player camera exists

            GameObject go = new GameObject("GTClockFpsText");
            // Parented to the camera, so it stays locked to the top-right of your view at all times.
            go.transform.SetParent(cam.transform, false);
            go.transform.localPosition = new Vector3(posX.Value, posY.Value, posZ.Value);
            go.transform.localRotation = Quaternion.identity;

            text = go.AddComponent<TextMesh>();
            text.anchor = TextAnchor.UpperRight;
            text.alignment = TextAlignment.Right;
            text.fontSize = Mathf.Max(1, fontSize.Value);
            // In-world text size = fontSize x characterSize, so keep the look steady for any font size.
            text.characterSize = textScale.Value / text.fontSize;
            text.color = Color.green;

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null) font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (font != null)
            {
                text.font = font;
                MeshRenderer mr = go.GetComponent<MeshRenderer>();
                mr.material = font.material;
                mr.material.color = Color.green;
            }
        }

        // Reads the controllers. This only READS buttons; it never changes or blocks the game's own input.
        private void HandleMenuInput()
        {
            bool a = false, b = false;
            InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (right.isValid)
            {
                right.TryGetFeatureValue(CommonUsages.primaryButton, out a);   // A
                right.TryGetFeatureValue(CommonUsages.secondaryButton, out b); // B
            }

            int stickDir = 0;
            InputDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (left.isValid)
            {
                Vector2 axis;
                if (left.TryGetFeatureValue(CommonUsages.primary2DAxis, out axis))
                {
                    if (axis.y > 0.6f) stickDir = -1;       // up = previous choice
                    else if (axis.y < -0.6f) stickDir = 1;  // down = next choice
                }
            }

            bool aPressed = a && !prevA;
            bool bPressed = b && !prevB;

            if (!menuOpen)
            {
                if (aPressed)
                {
                    menuOpen = true;
                    menuIndex = 0;
                }
            }
            else
            {
                if (stickDir != 0 && stickDir != prevStickDir)
                {
                    menuIndex = (menuIndex + stickDir + MenuRows) % MenuRows;
                }
                if (aPressed)
                {
                    ChangeRow(menuIndex); // every change is saved to the config automatically
                }
                else if (bPressed)
                {
                    menuOpen = false;
                }
            }

            prevA = a;
            prevB = b;
            prevStickDir = stickDir;
        }

        // A on a row: toggles it on/off, or (timer length) steps to the next length and restarts the timer.
        private void ChangeRow(int row)
        {
            switch (row)
            {
                case 0: showClock.Value = !showClock.Value; break;
                case 1: showFps.Value = !showFps.Value; break;
                case 2: showHz.Value = !showHz.Value; break;
                case 3: showPlatform.Value = !showPlatform.Value; break;
                case 4:
                    showTimer.Value = !showTimer.Value;
                    if (showTimer.Value) timerStart = Time.unscaledTime;
                    break;
                case 5:
                    int i = Array.IndexOf(MenuChoices, timerMinutes.Value);
                    i = (i + 1) % MenuChoices.Length; // if the saved value isn't in the list, this starts at the first choice
                    timerMinutes.Value = MenuChoices[i];
                    timerStart = Time.unscaledTime;
                    break;
            }
        }

        private static string OnOff(bool v) { return v ? "ON" : "OFF"; }

        private string BuildMenuText()
        {
            string[] rows =
            {
                "Clock: " + OnOff(showClock.Value),
                "FPS: " + OnOff(showFps.Value),
                "Hz: " + OnOff(showHz.Value),
                "Platform: " + OnOff(showPlatform.Value),
                "Timer: " + OnOff(showTimer.Value),
                "Timer length: " + timerMinutes.Value + " min"
            };
            string s = "MENU\n";
            for (int i = 0; i < rows.Length; i++)
            {
                s += (i == menuIndex ? "> " : "  ") + rows[i] + "\n";
            }
            s += "L-stick: move\nA: change  B: close";
            return s;
        }

        private void Update()
        {
            EnsureText();
            if (text == null) return;

            HandleMenuInput();

            smoothedDelta += (Time.unscaledDeltaTime - smoothedDelta) * 0.1f;
            string line = "";

            if (showClock.Value)
            {
                line += DateTime.Now.ToString(use24Hour.Value ? "HH:mm" : "h:mm tt");
            }
            if (showFps.Value)
            {
                if (line.Length > 0) line += "\n";
                line += Mathf.RoundToInt(1f / Mathf.Max(smoothedDelta, 0.0001f)) + " FPS";
            }
            if (showHz.Value)
            {
                if (Time.unscaledTime >= nextHzCheck)
                {
                    nextHzCheck = Time.unscaledTime + 2f;
                    int hz = ReadRefreshRate();
                    hzText = hz > 0 ? hz + " Hz" : "Hz ?";
                }
                if (line.Length > 0) line += "\n";
                line += hzText;
            }
            if (showPlatform.Value)
            {
                if (line.Length > 0) line += "\n";
                line += platformName;
            }
            if (showTimer.Value)
            {
                float length = Mathf.Max(1, timerMinutes.Value) * 60f;
                float elapsed = (Time.unscaledTime - timerStart) % length;
                int remaining = Mathf.CeilToInt(length - elapsed);
                if (remaining > (int)length) remaining = (int)length;
                if (line.Length > 0) line += "\n";
                line += "Timer " + (remaining / 60).ToString("00") + ":" + (remaining % 60).ToString("00");
            }
            if (menuOpen) line += "\n\n" + BuildMenuText();
            text.text = line;
        }

        private void OnDestroy()
        {
            if (text != null) Destroy(text.gameObject);
        }
    }
}
