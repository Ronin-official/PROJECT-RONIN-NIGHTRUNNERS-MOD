using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.NoDirt
{
    /// <summary>
    /// No Dirt —— 车身不脏。
    /// 1) 跳过 CarLocalCustom.carDirt_getColors（车漆脏污上色）
    /// 2) 每 2 秒把所有车的 car_dirtAmount 清零、关掉脏污贴图
    /// </summary>
    [BepInPlugin(Guid, "No Dirt", "0.1.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nodirt";
        public static BepInEx.Logging.ManualLogSource L;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> PollSeconds;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("Dirt", "Enabled", true, "清除车身脏污");
            PollSeconds = Config.Bind("Dirt", "PollSeconds", 2f, "强制清零的间隔（秒）");

            try
            {
                Harmony h = new Harmony(Guid);
                h.CreateClassProcessor(typeof(PatchCarDirtColors)).Patch();
                h.CreateClassProcessor(typeof(PatchCarDirtUpdate)).Patch();
                int n = 0; foreach (var m in h.GetPatchedMethods()) n++;
                L.LogInfo("[nodirt] loaded, patches=" + n);
            }
            catch (Exception e) { L.LogError(e); }
        }
    }

    /// <summary>车漆脏污上色：直接跳过</summary>
    [HarmonyPatch(typeof(CarLocalCustom), "carDirt_getColors")]
    internal static class PatchCarDirtColors
    {
        private static bool Prefix(CarLocalCustom __instance)
        {
            try
            {
                if (Plugin.Enabled == null || !Plugin.Enabled.Value) return true;
                if (__instance != null)
                {
                    try { __instance.car_dirtAmount = 0f; } catch { }
                    try { __instance.carHasDirt_texture = false; } catch { }
                }
                return false;
            }
            catch { return true; }
        }
    }

    /// <summary>每帧的脏污更新：全部跳过</summary>
    [HarmonyPatch(typeof(CarLocalCustom), "update_carDirt")]
    internal static class PatchCarDirtUpdate
    {
        private static float _next;

        private static bool Prefix(CarLocalCustom __instance)
        {
            try
            {
                if (Plugin.Enabled == null || !Plugin.Enabled.Value) return true;

                if (__instance != null)
                {
                    try { __instance.car_dirtAmount = 0f; } catch { }
                    try { __instance.carHasDirt_texture = false; } catch { }
                }

                // 每 N 秒把全场车辆再清一遍（防止其它系统把脏污加回来）
                if (Time.unscaledTime >= _next)
                {
                    _next = Time.unscaledTime + (Plugin.PollSeconds != null ? Mathf.Max(0.5f, Plugin.PollSeconds.Value) : 2f);
                    try
                    {
                        var all = Resources.FindObjectsOfTypeAll<CarLocalCustom>();
                        if (all != null)
                        {
                            for (int i = 0; i < all.Length; i++)
                            {
                                var c = all[i];
                                if (c == null) continue;
                                try { c.car_dirtAmount = 0f; } catch { }
                                try { c.carHasDirt_texture = false; } catch { }
                            }
                        }
                    }
                    catch { }
                }
                return false;
            }
            catch { return true; }
        }
    }
}
