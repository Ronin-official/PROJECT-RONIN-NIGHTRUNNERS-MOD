using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PlanetJem.Core;

namespace Ronin.GarageFix
{
    [BepInPlugin("ronin.garagefix", "NR Garage Spawn Fix", "14.2.0")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource L;
        public static int Repaired;
        public static int Guarded;
        public static int Swallowed;
        public static int Cleared;
        public static int Synced;
        public static int NeonSkipped;

        public override void Load()
        {
            L = Log;
            var harmony = new Harmony("ronin.garagefix");
            harmony.PatchAll(typeof(Plugin).Assembly);
            L.LogInfo("[garagefix] v14.2 loaded (keep donor origin loaded + sync to actual saveID + neon index guard)");
        }

        public static void Report(string where, Exception e)
        {
            Swallowed++;
            if (Swallowed <= 8)
            {
                try { L.LogWarning("[garagefix] v14 swallowed " + where + " #" + Swallowed + ": " + e.GetType().Name); } catch { }
            }
        }

        public static void ClearStale()
        {
            try
            {
                if (ResourceProvider.assets_ != null) ResourceProvider.assets_.Clear();
                if (ResourceProvider.ids_ != null) ResourceProvider.ids_.Clear();
                Cleared++;
                if (Cleared <= 5)
                {
                    try { L.LogInfo("[garagefix] v14 cleared stale resource cache #" + Cleared); } catch { }
                }
            }
            catch (Exception e)
            {
                try { L.LogWarning("[garagefix] v11 cache clear failed: " + e.GetType().Name); } catch { }
            }
        }
    }

    // 24/7 storage checkout: the spawned KymotoCurina (actual CarLocalCustom saveID=681) did not update
    // GodConstant.player_currentDrivingCarSaveID (stayed 27 -> aventador_lb11). CustomCars then mounted the
    // old Aventador LB11 over the new itasha, CarSpec skipped 681 as unmapped and CarSound used the old carId.
    // Sync the global to the actual player car's CarLocalCustom save ID before CustomCars decides what to mount.
    internal static class SaveIdSync
    {
        static string _tracePath;
        static int _tCur = int.MinValue, _tActual = int.MinValue;
        static bool _tPlayer = false;
        static string _tCar = "";
        static string _tScene = "";
        static bool _traceDead;

        static void Trace(GodConstant gc, CarLocalCustom cl, int actual, int cur, bool isPlayer)
        {
            if (_traceDead) return;
            try
            {
                string carName = "";
                try { carName = cl.gameObject.name; } catch { }
                string scene = "";
                try { scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
                if (cur == _tCur && actual == _tActual && isPlayer == _tPlayer && carName == _tCar && scene == _tScene) return;
                _tCur = cur; _tActual = actual; _tPlayer = isPlayer; _tCar = carName; _tScene = scene;
                if (string.IsNullOrEmpty(_tracePath))
                {
                    string root = @"D:\NR3312";
                    try
                    {
                        string bp = BepInEx.Paths.BepInExRootPath;
                        if (!string.IsNullOrEmpty(bp)) root = Path.GetDirectoryName(bp.TrimEnd('\\', '/'));
                    }
                    catch { }
                    _tracePath = Path.Combine(root, "garagefix_trace.log");
                }
                string line = DateTime.Now.ToString("HH:mm:ss.fff") + " scene=" + scene + " car=" + carName + " isPlayer=" + isPlayer
                    + " cur=" + cur + " actual=" + actual + " player_currentDrivingCarSaveID=" + cur + "\n";
                File.AppendAllText(_tracePath, line);
            }
            catch { _traceDead = true; }
        }

        public static void FromCar(CarLocalCustom cl)
        {
            try
            {
                var gc = GodConstant.Instance;
                if (gc == null || cl == null) return;
                var pc = gc.playerCar;
                bool isPlayer = false;
                try { isPlayer = pc != null && pc.carLocal == cl; } catch { }
                int actual = 0;
                try { actual = cl.carLocal_saveID; } catch { }
                int cur = 0;
                try { cur = gc.player_currentDrivingCarSaveID; } catch { }
                Trace(gc, cl, actual, cur, isPlayer);
                if (!isPlayer || actual <= 0) return;
                if (actual <= 0) return;
                if (cur == actual) return;
                gc.player_currentDrivingCarSaveID = actual;
                Plugin.Synced++;
                if (Plugin.Synced <= 12)
                    try { Plugin.L.LogInfo("[garagefix] synced player_currentDrivingCarSaveID " + cur + " -> " + actual + " (actual player car)"); } catch { }
                try { File.AppendAllText(_tracePath, "   -> SYNCED " + cur + " -> " + actual + "\n"); } catch { }
            }
            catch { }
        }

        public static void FromCurrent()
        {
            try
            {
                var gc = GodConstant.Instance;
                if (gc != null && gc.playerCar != null) FromCar(gc.playerCar.carLocal);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(GodConstant), "Update")]
    internal static class PatchSyncGodUpdate
    {
        private static void Prefix() { SaveIdSync.FromCurrent(); }
    }

    [HarmonyPatch(typeof(CarLocalCustom), "Start")]
    internal static class PatchSyncCarStart
    {
        private static void Prefix(CarLocalCustom __instance) { SaveIdSync.FromCar(__instance); }
    }

    [HarmonyPatch(typeof(CarLocalCustom), "Update")]
    internal static class PatchSyncCarUpdate
    {
        private static void Prefix(CarLocalCustom __instance) { SaveIdSync.FromCar(__instance); }
    }

    [HarmonyPatch(typeof(CarLight), "ApplyNeonIndices")]
    internal static class PatchNeonIndices
    {
        // KymotoCurina itasha (saveID 681) has saved neon indices outside the light array -> IndexOutOfRange
        // inside CarParent.OwnedCarSpawn; the coroutine aborts so the 24/7 switch never completes and the old
        // car (Aventador) stays current. Swallow only this index error so the spawn coroutine can continue.
        private static Exception Finalizer(Exception __exception, int __0, int __1)
        {
            if (__exception == null) return null;
            if (!(__exception is IndexOutOfRangeException)) return __exception;
            Plugin.NeonSkipped++;
            if (Plugin.NeonSkipped <= 8)
                try { Plugin.L.LogWarning("[garagefix] v14.2 skipped invalid CarLight.ApplyNeonIndices ext=" + __0 + " int=" + __1 + " -> spawn continues"); } catch { }
            return null;
        }
    }

    internal static class Keys
    {
        public static long LastId;
        public static string LastKey;
    }

    // 车库生成 + 换车时 releaseCustomization 直接调 Addressables.Release 抛异常：
    // 1) 吞掉防止协程中断（空车/卡转盘）
    // 2) 清理 ResourceProvider 里残留的失效 handle 缓存，
    //    否则下一步 Acquire 会读到 invalid operation handle（车源加载失败）
    [HarmonyPatch(typeof(CarParent), "releaseCustomization")]
    internal static class PatchReleaseCustomization
    {
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                Plugin.Report("releaseCustomization", __exception);
                Plugin.ClearStale();
            }
            return null;
        }
    }

    // 换车出库时 CarOriginOwner.OnDestroy 会释放 donor 车源 handle，
    // 释放异常导致后续重新加载同一车源失败（carOrigin failed → 空转盘）。
    // 这里直接跳过释放：车源句柄留在内存里，后续加载命中已加载资源即可成功。
    [HarmonyPatch(typeof(PlanetJem.Customization.CarOriginOwner), "OnDestroy")]
    internal static class PatchCarOriginOwnerDestroy
    {
        private static bool Prefix()
        {
            return false;
        }
    }

    [HarmonyPatch(typeof(ResourceProvider), "Release", new Type[] { typeof(long), typeof(bool) })]
    internal static class PatchReleaseLongBool
    {
        private static void Prefix(long __0)
        {
            Keys.LastId = __0;
            Keys.LastKey = null;
            try
            {
                string k;
                if (ResourceProvider.ids_ != null && ResourceProvider.ids_.TryGetValue(__0, out k)) Keys.LastKey = k;
            }
            catch { }
        }

        private static Exception Finalizer(Exception __exception, long __0)
        {
            if (__exception == null) return null;
            Plugin.Repaired++;
            Plugin.ClearStale();
            return null;
        }
    }

    [HarmonyPatch(typeof(ResourceProvider), "Release", new Type[] { typeof(long) })]
    internal static class PatchReleaseLong
    {
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception != null) { Plugin.Repaired++; Plugin.ClearStale(); }
            return null;
        }
    }

    // 车源加载失败（invalid handle）时立即清缓存，下一次进/出车库就能自愈
    [HarmonyPatch(typeof(CarParent), "FailOwnedCarSpawn")]
    internal static class PatchFailOwnedCarSpawn
    {
        private static void Prefix()
        {
            try { Plugin.L.LogWarning("[garagefix] v14 OwnedCarSpawn failed -> clearing resource cache for retry"); } catch { }
            Plugin.ClearStale();
        }
    }

    [HarmonyPatch(typeof(GodConstant), "LoadingScreen_Stop")]
    internal static class PatchLoadingScreenStop
    {
        // 转场收尾前先清一次资源缓存：换车/出库加载车源时就不会读到失效 handle
        private static void Prefix()
        {
            Plugin.ClearStale();
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                Plugin.Guarded++;
                if (Plugin.Guarded <= 5)
                    try { Plugin.L.LogWarning("[garagefix] v11 guarded LoadingScreen_Stop #" + Plugin.Guarded + ": " + __exception.GetType().Name); } catch { }
            }
            return null;
        }
    }
}
