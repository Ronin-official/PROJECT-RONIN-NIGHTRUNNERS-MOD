using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using PlanetJem.Core;
using PlanetJem.Debugging;

namespace Ronin.LeakFix
{
    [BepInPlugin("ronin.leakfix", "NR Leak Fix", "2.0.0")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource L;
        public static int Hidden;
        public override void Load()
        {
            L = Log;
            var harmony = new Harmony("ronin.leakfix");
            harmony.PatchAll(typeof(Plugin).Assembly);
            L.LogInfo("[leakfix] v2.0 loaded (event-driven steering hide)");
        }
    }

    // 自定义车挂载完成后通知做一次方向盘隐藏；不再每帧/每秒全场景扫描
    internal static class Triggers
    {
        public static volatile bool NeedHide;
    }

    [HarmonyPatch(typeof(CarParent), "load_customization")]
    internal static class PatchLoadCustomization
    {
        private static void Prefix() { Triggers.NeedHide = true; }
    }

    internal static class Cleaner
    {
        static string _lastScene = "";
        static int _frame = -999;
        static int _hideFrame = -999;
        static readonly HashSet<IntPtr> _done = new HashSet<IntPtr>();

        public static void Tick()
        {
            try
            {
                string scene = "";
                try { scene = SceneManager.GetActiveScene().name; } catch { }
                if (scene != _lastScene)
                {
                    _lastScene = scene;
                    if (scene.Contains("Garage")) Triggers.NeedHide = true;
                }
                if (!Triggers.NeedHide) return;
                if (Time.frameCount - _hideFrame < 30) return;
                _hideFrame = Time.frameCount;
                HideDonorSteering();
                Triggers.NeedHide = false;
            }
            catch (Exception e) { try { Plugin.L.LogWarning("[leakfix] tick: " + e.Message); } catch { } }
        }

        static void HideDonorSteering()
        {
            try
            {
                int hidden = 0;
                foreach (var tr in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (tr == null) continue;
                    string nm = "";
                    try { nm = tr.name ?? ""; } catch { }
                    if (nm != "CC_VisualRoot") continue;
                    Transform carRoot = null;
                    try { carRoot = tr.root; } catch { }
                    if (carRoot == null) continue;
                    IntPtr key = IntPtr.Zero;
                    try { key = carRoot.gameObject.Pointer; } catch { }
                    if (key != IntPtr.Zero)
                    {
                        if (_done.Contains(key)) continue;
                        _done.Add(key);
                    }
                    foreach (var r in carRoot.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null) continue;
                        bool act = false;
                        try { act = r.enabled; } catch { }
                        if (!act) continue;
                        bool underVis = false;
                        try { underVis = r.transform.IsChildOf(tr) || r.transform == tr; } catch { }
                        if (underVis) continue;
                        bool isSteer = false;
                        var tf = r.transform;
                        for (int h = 0; tf != null && h < 6; h++)
                        {
                            string n2 = "";
                            try { n2 = tf.name ?? ""; } catch { }
                            string low = n2.ToLower();
                            if (low.Contains("steer") || low.Contains("handle") || low.Contains("int_") ||
                                low.Contains("airbag") || low.Contains("column") || low.EndsWith("_sw") || low.Contains("_sw("))
                            { isSteer = true; break; }
                            if (tf == carRoot) break;
                            tf = tf.parent;
                        }
                        if (!isSteer) continue;
                        try { r.enabled = false; hidden++; } catch { }
                    }
                }
                if (hidden > 0)
                {
                    Plugin.Hidden += hidden;
                    Plugin.L.LogInfo("[leakfix] hid " + hidden + " donor steering renderer(s)");
                }
            }
            catch (Exception e) { try { Plugin.L.LogWarning("[leakfix] steer: " + e.Message); } catch { } }
        }
    }

    [HarmonyPatch(typeof(ImguiDrawer), "OnGUI")]
    internal static class PatchTick
    {
        private static void Postfix() { Cleaner.Tick(); }
    }
}