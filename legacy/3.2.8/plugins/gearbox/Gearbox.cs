using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.LongGear
{
    /// <summary>
    /// 3.2.8 · 超长齿比 + 极速封顶（F2 菜单第 6 项）
    ///  · LongGear 开：每档极速 ×RatioScale，并把所有档位/表速封在 TargetTopSpeed
    ///  · LongGear 关：精确还原原厂
    ///  · 0.5 秒轮询一次，反射句柄只解析一次
    /// </summary>
    [BepInPlugin(Guid, "NR Ronin Final Gearbox", "0.9.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrgearbox328";
        public static BepInEx.Logging.ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> RatioScale;
        internal static ConfigEntry<bool> LongGear;
        internal static ConfigEntry<float> TargetTopSpeed;

        static RCC_CarControllerV3 _car;
        static float[] _maxOrig, _tgtOrig;
        static float _maxOrigV, _orgOrigV;
        static bool _cached, _on;
        static float _next;

        static PropertyInfo _pMaxGear, _pTgtGear, _pMaxSpeed, _pOrgMax;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("Gear", "Enabled", true, "总开关");
            RatioScale = Config.Bind("Gear", "RatioScale", 1.7f, "超长齿比倍数");
            LongGear = Config.Bind("Gear", "LongGear", false, "超长齿比开关（F2 菜单第 6 项）");
            TargetTopSpeed = Config.Bind("Gear", "TargetTopSpeed", 615f, "极速封顶 km/h（0 = 不封顶）");

            try
            {
                var t = typeof(RCC_CarControllerV3);
                _pMaxGear = t.GetProperty("maxSpeedForGear");
                _pTgtGear = t.GetProperty("targetSpeedForGear");
                _pMaxSpeed = t.GetProperty("maxspeed");
                _pOrgMax = t.GetProperty("orgMaxSpeed");
            }
            catch { }

            try { Harmony.CreateAndPatchAll(typeof(TickPatch), Guid); } catch (Exception e) { L.LogWarning("tick: " + e.Message); }
            L.LogInfo("RoninFinalGearbox 0.9.0 loaded (cap=" + TargetTopSpeed.Value + ")");
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.5f;

            if (Enabled == null || !Enabled.Value) return;
            var gc = GodConstant.Instance;
            var car = gc != null ? gc.playerCar : null;
            if (car == null) return;

            if (car != _car)
            {
                _car = car;
                _cached = false;
                Cache(car);
            }
            if (!_cached) return;

            bool want = LongGear != null && LongGear.Value;
            if (want != _on)
            {
                _on = want;
                Apply();
                L?.LogInfo("[gear] " + (_on ? "ON 超长齿比 x" + RatioScale.Value.ToString("F2") + " 封顶 " + TargetTopSpeed.Value.ToString("F0") : "OFF 原厂齿比"));
            }
        }

        static void Cache(RCC_CarControllerV3 car)
        {
            try
            {
                _maxOrig = ReadArray(_pMaxGear, car);
                _tgtOrig = ReadArray(_pTgtGear, car);
                _maxOrigV = ReadFloat(_pMaxSpeed, car);
                _orgOrigV = ReadFloat(_pOrgMax, car);
                _cached = _maxOrig != null || _maxOrigV > 0f;
                L?.LogInfo("[gear] 缓存原厂值 gears=" + (_maxOrig != null ? _maxOrig.Length : 0)
                    + " maxspeed=" + _maxOrigV.ToString("F0"));
            }
            catch (Exception e) { L?.LogWarning("[gear] cache: " + e.Message); }
        }

        static void Apply()
        {
            float k = _on ? RatioScale.Value : 1f;
            WriteArray(_pMaxGear, _car, _maxOrig, k);
            WriteArray(_pTgtGear, _car, _tgtOrig, k);
            WriteFloat(_pMaxSpeed, _car, _maxOrigV * k);
            WriteFloat(_pOrgMax, _car, _orgOrigV * k);

            if (_on) ClampTop();
        }

        static void ClampTop()
        {
            try
            {
                float cap = TargetTopSpeed != null ? TargetTopSpeed.Value : 0f;
                if (cap <= 1f) return;
                ClampArray(_pMaxGear, _car, cap);
                ClampArray(_pTgtGear, _car, cap);
                WriteFloat(_pMaxSpeed, _car, cap);
            }
            catch { }
        }

        static void ClampArray(PropertyInfo p, RCC_CarControllerV3 car, float cap)
        {
            if (p == null || car == null) return;
            try
            {
                object v = p.GetValue(car);
                if (v is Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> sf)
                {
                    for (int i = 0; i < sf.Length; i++) if (sf[i] > cap) sf[i] = cap;
                }
                else if (v is float[] f)
                {
                    for (int i = 0; i < f.Length; i++) if (f[i] > cap) f[i] = cap;
                }
            }
            catch { }
        }

        static float[] ReadArray(PropertyInfo p, RCC_CarControllerV3 car)
        {
            if (p == null) return null;
            try
            {
                object v = p.GetValue(car);
                if (v is Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> sf)
                {
                    var a = new float[sf.Length];
                    for (int i = 0; i < sf.Length; i++) a[i] = sf[i];
                    return a;
                }
                if (v is float[] f) return (float[])f.Clone();
            }
            catch { }
            return null;
        }

        static void WriteArray(PropertyInfo p, RCC_CarControllerV3 car, float[] src, float k)
        {
            if (p == null || src == null || car == null) return;
            try
            {
                object v = p.GetValue(car);
                if (v is Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> sf)
                {
                    for (int i = 0; i < sf.Length && i < src.Length; i++) sf[i] = src[i] * k;
                }
                else if (v is float[] f)
                {
                    for (int i = 0; i < f.Length && i < src.Length; i++) f[i] = src[i] * k;
                }
            }
            catch { }
        }

        static float ReadFloat(PropertyInfo p, RCC_CarControllerV3 car)
        {
            if (p == null) return 0f;
            try { return Convert.ToSingle(p.GetValue(car)); } catch { return 0f; }
        }

        static void WriteFloat(PropertyInfo p, RCC_CarControllerV3 car, float v)
        {
            if (p == null || !p.CanWrite || v <= 0f || car == null) return;
            try { p.SetValue(car, (object)v); } catch { }
        }

        [HarmonyPatch(typeof(GodConstant), "Update")]
        internal static class TickPatch
        {
            static void Postfix() { try { Tick(); } catch { } }
        }
    }
}
