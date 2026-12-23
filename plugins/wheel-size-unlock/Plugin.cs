using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PlanetJem.Customization;
using UnityEngine;

namespace Ronin.WheelSize
{
    [BepInPlugin("ronin.wheelsize", "NR Wheel Size Unlock", "6.1.0")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource L;
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> MaxRim;
        public static ConfigEntry<float> MinRim;
        public static ConfigEntry<bool> Verbose;
        public static ConfigEntry<int> MaxTireWidth;
        public static string CfgPath;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("Wheel", "Enabled", false, "轮毂尺寸解锁开关（F2 菜单里切换）");
            MaxRim = Config.Bind("Wheel", "MaxRimSize", 32f, "允许的最大轮毂直径（英寸）");
            MinRim = Config.Bind("Wheel", "MinRimSize", 10f, "允许的最小轮毂直径（英寸）");
            Verbose = Config.Bind("Wheel", "Verbose", true, "打印诊断日志");
            MaxTireWidth = Config.Bind("Wheel", "MaxTireWidth", 450, "允许的最大胎宽（mm，原版上限约 355）");
            try { CfgPath = Config.ConfigFilePath; } catch { }
            var harmony = new Harmony("ronin.wheelsize");
            harmony.PatchAll(typeof(Plugin).Assembly);
            L.LogInfo("[wsz] v6 loaded enabled=" + Enabled.Value + " max=" + MaxRim.Value);
        }

        [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
        internal static class TickPatch
        {
            private static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
            {
                WheelOps.Poll();
                return true;
            }
        }
    }

    internal static class WheelOps
    {
        public static bool Armed = false;      // F2 菜单里的开关
        public static bool UiPresent = false;  // 是否打开着轮毂改装界面
        public static bool Active => Armed && UiPresent;

        private static int lastFrame = -1;
        private static int syncCounter;

        public static void Poll()
        {
            try
            {
                int f = Time.frameCount;
                if (f == lastFrame) return;
                lastFrame = f;
                if (++syncCounter % 30 == 0) SyncEnabled();
                if (!Active) return;
                if (f % 15 != 0) return;
                Enforce();
            }
            catch (Exception e) { Plugin.L.LogWarning("[wsz] poll: " + e.Message); }
        }

        private static void SyncEnabled()
        {
            bool cur = Plugin.Enabled.Value;
            try
            {
                if (!string.IsNullOrEmpty(Plugin.CfgPath) && File.Exists(Plugin.CfgPath))
                {
                    foreach (var line in File.ReadAllLines(Plugin.CfgPath))
                    {
                        var s = line.Trim();
                        if (s.StartsWith("Enabled", StringComparison.OrdinalIgnoreCase) && s.Contains("="))
                        {
                            cur = s.Substring(s.IndexOf('=') + 1).Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        }
                    }
                }
            }
            catch { }
            if (cur != Armed)
            {
                Armed = cur;
                Plugin.L.LogInfo("[wsz] unlock " + (Armed ? "ENABLED" : "DISABLED"));
            }
        }

        private static void Enforce()
        {
            var cars = Resources.FindObjectsOfTypeAll<CarLocalCustom>();
            if (cars == null || cars.Length == 0) return;
            foreach (var c in cars)
            {
                if (c == null) continue;
                var s = c.wheelSuspension;
                if (s == null) continue;
                float f0 = s.frontRimSize, r0 = s.rearRimSize;
                if (f0 <= 0f && r0 <= 0f) continue;
                var o = c.carOrigin;
                if (o != null)
                {
                    try
                    {
                        float wantMax = Plugin.MaxRim.Value / 50f;
                        if (o.chassis_maxWheelSize < wantMax) o.chassis_maxWheelSize = wantMax;
                    }
                    catch { }
                }
                float fC = f0 > Plugin.MaxRim.Value ? Plugin.MaxRim.Value : f0;
                float rC = r0 > Plugin.MaxRim.Value ? Plugin.MaxRim.Value : r0;
                if (!Mathf.Approximately(f0, fC) || !Mathf.Approximately(r0, rC))
                {
                    s.frontRimSize = fC;
                    s.rearRimSize = rC;
                    c.newWheelSize = true;
                    try { c.wheelSize(); } catch { }
                    if (Plugin.Verbose.Value) Plugin.L.LogInfo("[wsz] clamp " + f0 + "/" + r0 + " -> " + fC + "/" + rC);
                }
            }
        }
    }

    // UI 状态维护：只有打开轮毂改装界面时才允许补丁生效
    internal static class UiStatePatches
    {
        [HarmonyPatch(typeof(WheelStanceEdit), "TryBegin")]
        internal static class PatchTryBegin
        {
            private static void Postfix(ref bool __result)
            {
                if (__result) WheelOps.UiPresent = true;
            }
        }

        [HarmonyPatch(typeof(WheelStanceEdit), "BeginExit")]
        internal static class PatchBeginExit
        {
            private static void Prefix() { WheelOps.UiPresent = false; }
        }

        [HarmonyPatch(typeof(WheelStanceEdit), "ForceClose")]
        internal static class PatchForceClose
        {
            private static void Prefix() { WheelOps.UiPresent = false; }
        }
    }

    internal static class GatedPatches
    {
        [HarmonyPatch(typeof(CarLocalCustom), "clamp_rimSize")]
        internal static class PatchClampRimSize
        {
            private static bool Prefix(float rimSizeRaw, ref float __result)
            {
                if (!WheelOps.Active) return true;
                __result = Mathf.Clamp(rimSizeRaw, Plugin.MinRim.Value, Plugin.MaxRim.Value);
                return false;
            }
        }

        [HarmonyPatch(typeof(CarLocalCustom), "rimSizeLimits")]
        internal static class PatchRimSizeLimits
        {
            private static void Postfix(ref Vector2 __result)
            {
                if (!WheelOps.Active) return;
                __result = new Vector2(Plugin.MinRim.Value, Plugin.MaxRim.Value);
            }
        }

        [HarmonyPatch(typeof(WheelStanceEdit), "ResolveMaxTireWidth")]
        internal static class PatchResolveMaxTireWidth
        {
            private static bool Prefix(bool front, ref int __result)
            {
                if (!WheelOps.Active) return true;
                __result = Plugin.MaxTireWidth.Value;
                return false;
            }
        }

        [HarmonyPatch(typeof(car_carOrigin), nameof(car_carOrigin.isWheelSizeOkay))]
        internal static class PatchIsWheelSizeOkay
        {
            private static bool Prefix(ref bool __result)
            {
                if (!WheelOps.Active) return true;
                __result = true;
                return false;
            }
        }
    }
}