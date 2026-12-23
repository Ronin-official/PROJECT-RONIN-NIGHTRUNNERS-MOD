using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PlanetJem.Rendering;

namespace Ronin.SkyFix
{
    [BepInPlugin("ronin.skyfix", "NR Sky Off Reset", "1.2.0")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource L;
        public static Type SkyPatchType;
        public static FieldInfo ModeField;
        public static int OffMode = -1;
        public static int Applied;

        public override void Load()
        {
            L = Log;
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!asm.GetName().Name.Equals("Ronin.NRPermanentSunset338", StringComparison.OrdinalIgnoreCase)) continue;
                    SkyPatchType = asm.GetType("Ronin.PermanentSunset338.SkyPatch", false);
                    if (SkyPatchType != null) ModeField = SkyPatchType.GetField("Mode", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    break;
                }
            }
            catch (Exception e) { L.LogWarning("[skyfix] find SkyPatch failed: " + e.GetType().Name); }
            L.LogInfo("[skyfix] v1.2 loaded SkyPatch=" + (SkyPatchType != null) + " ModeField=" + (ModeField != null));
            var harmony = new Harmony("ronin.skyfix");
            harmony.PatchAll(typeof(Plugin).Assembly);
        }
    }

    // 车漆反射烘焙在 URP 下失败时游戏会每帧重试（bake didn't finish 死循环）。
    // 修法：每台车只允许预烘焙一次，失败后不再重试 → 保留反射烘焙机会、不再卡死。
    [HarmonyPatch(typeof(PlanetJem.Environment.Reflections.CarReflection), "PreBake", new Type[] { typeof(bool) })]
    internal static class PatchCarReflectionPreBake
    {
        private static readonly HashSet<IntPtr> _seen = new HashSet<IntPtr>();
        private static bool Prefix(PlanetJem.Environment.Reflections.CarReflection __instance)
        {
            try
            {
                IntPtr k = IntPtr.Zero;
                try { k = __instance.Pointer; } catch { }
                if (k != IntPtr.Zero)
                {
                    if (_seen.Contains(k)) return false;   // 已经烤过一次，不再重试
                    _seen.Add(k);
                }
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(SkySystem), "LateUpdate")]
    internal static class PatchSkyLateUpdate
    {
        private static void Postfix(SkySystem __instance)
        {
            try
            {
                if (Plugin.ModeField == null) return;
                var mode = Plugin.ModeField.GetValue(null);
                string m = mode == null ? "?" : mode.ToString();
                int off = (m == "Off") ? 1 : 0;                if (Plugin.OffMode != off)
                {
                    Plugin.OffMode = off;
                    if (off == 1)
                    {
                        // 菜单4：关闭天空模式 → 清掉时间覆盖，交还游戏当前时间
                        var n = new Il2CppSystem.Nullable<float>();
                        try { n.hasValue = false; n.value = 0f; } catch { }
                        SkySystem.SetTimeOverride(n);
                        Plugin.Applied++;
                        try { Plugin.L.LogInfo("[skyfix] 关闭天空模式：已清除时间覆盖（回到游戏当前时间）"); } catch { }
                    }
                }
            }
            catch { }
        }
    }
}