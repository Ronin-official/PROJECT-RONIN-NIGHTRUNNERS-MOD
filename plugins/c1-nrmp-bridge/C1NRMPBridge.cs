using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.C1NRMPBridge;

[BepInPlugin(Guid, "C1TA NRMP Bridge", "0.1.0")]
[BepInDependency("com.nightrunners.multiplayer", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    public const string Guid = "ronin.c1nrmpbridge";
    public static ManualLogSource L;
    public static ConfigEntry<bool> Enabled;
    static Harmony _harmony;
    static Type _netType, _mapsType;
    static MethodInfo _refreshOrigin, _watchJump;
    static bool _patched, _tried;
    static float _logNext;

    public override void Load()
    {
        L = Log;
        Enabled = Config.Bind("General", "Enabled", true,
            "C1 联机桥：在 FukuokaRoam 的 C1Map 里把 NRMP 的浮动原点偏移当作 0（用 C1 本地坐标同步），并跳过 NRMP 的 WatchJump 刷屏。只影响 C1 地图，Haruna/其它图保持 NRMP 原样。");
        try
        {
            _harmony = new Harmony(Guid);
            TryPatch();
        }
        catch (Exception e) { L.LogError("[c1nrmp] load: " + e); }
    }

    static bool C1Active()
    {
        try
        {
            GameObject r = GameObject.Find("RoninFukuokaRoam");
            if (r == null || !r.activeInHierarchy) return false;
            // 只认 C1 地图（Ronin.FukuokaRoam.MenuApi.CurrentFolder 包含 C1）
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = a.GetType("Ronin.FukuokaRoam.MenuApi", false); } catch { }
                if (t == null) continue;
                object v = null;
                PropertyInfo pi = t.GetProperty("CurrentFolder", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (pi != null) { try { v = pi.GetValue(null, null); } catch { } }
                else
                {
                    MethodInfo m = t.GetMethod("CurrentFolder", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (m != null) { try { v = m.Invoke(null, null); } catch { } }
                }
                string s = v != null ? Convert.ToString(v) : "";
                return s.IndexOf("C1", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return false;
        }
        catch { return false; }
    }

    static void TryPatch()
    {
        if (_patched || _tried && _netType != null && _refreshOrigin != null) return;
        _tried = true;
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (_netType == null) _netType = a.GetType("NightRunnersMP.NetBehaviour", false);
                if (_mapsType == null) _mapsType = a.GetType("NightRunnersMP.Maps", false);
            }
            catch { }
        }
        if (_netType == null && _mapsType == null) return;
        try
        {
            if (_refreshOrigin == null && _netType != null)
                _refreshOrigin = _netType.GetMethod("RefreshOrigin", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (_watchJump == null && _mapsType != null)
                _watchJump = _mapsType.GetMethod("WatchJump", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (_refreshOrigin != null)
            {
                _harmony.Patch(_refreshOrigin,
                    postfix: new HarmonyMethod(typeof(Plugin).GetMethod("ZeroOriginPostfix", BindingFlags.Static | BindingFlags.NonPublic)));
                _patched = true;
                L.LogInfo("[c1nrmp] patched NightRunnersMP.NetBehaviour.RefreshOrigin (postfix: C1 -> System.Numerics offset=0)");
            }
            if (_watchJump != null)
            {
                _harmony.Patch(_watchJump,
                    prefix: new HarmonyMethod(typeof(Plugin).GetMethod("SkipWatchJumpPrefix", BindingFlags.Static | BindingFlags.NonPublic)));
                L.LogInfo("[c1nrmp] patched NightRunnersMP.Maps.WatchJump (skip in C1)");
            }
            if (!_patched) L.LogWarning("[c1nrmp] NRMP types found but RefreshOrigin method missing; not patched");
        }
        catch (Exception e) { L.LogError("[c1nrmp] patch: " + e); }
    }

    static bool _wasC1;

    static bool NowC1()
    {
        bool a = Enabled != null && Enabled.Value && C1Active();
        if (a != _wasC1)
        {
            _wasC1 = a;
            try { L?.LogInfo(a ? "[c1nrmp] C1 active -> NRMP origin offset forced 0, WatchJump skipped" : "[c1nrmp] left C1 -> NRMP origin restored"); } catch { }
        }
        return a;
    }

    // Harmony postfix: return 0 offset in C1 (local C1 coordinates become the "world" position)
    static void ZeroOriginPostfix(ref System.Numerics.Vector3 __result)
    {
        if (NowC1()) __result = System.Numerics.Vector3.Zero;
    }

    // Harmony prefix: skip NRMP Maps.WatchJump in C1
    static bool SkipWatchJumpPrefix()
    {
        return !NowC1();
    }

    // BepInEx has no Update on BasePlugin in IL2CPP; use Harmony on ImguiDrawer? No — retry patch lazily via OnGUI patch if NRMP loads later.
    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    static class Tick
    {
        static float _next;
        static void Prefix()
        {
            if (!_patched && Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + 2f;
                try { TryPatch(); } catch { }
            }
        }
    }
}


