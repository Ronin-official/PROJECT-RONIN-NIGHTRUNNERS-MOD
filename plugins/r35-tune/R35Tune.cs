using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Ronin.R35LB17Tune
{
    /// <summary>
    /// LB★WORKS R35 Type 2（r35_lb17，donor 76 R32 GT-R Nismo / year 2017）专用特调：
    ///   · 下压力 450 kg（在现有 225kg 套件基础上补足；v² 到 RefKmh 给满，封顶 450kg 总目标）
    ///   · 长齿比 + 极速 410 km/h 限速（maxSpeedForGear/targetSpeedForGear × GearSpeedMult，全部封 410）
    ///   · 刹车加强（brakeTorque + ABS）
    ///   · 过弯加强（四轮 side/forward 摩擦曲线 × sqrt(GripMul)，转向角 × SteerMul）
    /// 只对 r35_lb17 生效：按 carOrigin.modelType=GTSR_1989_SINMO + modelYear=2017（或 carName 含 r35_lb17）判定；
    /// 不改 carOrigin.chassis_downforce 等共享对象，其他车完全不受影响。
    /// Tick 用 AZX 安全的 ImguiDrawer.OnGUI 方案。
    /// </summary>
    [BepInPlugin(Guid, "NR R35 LB17 Special Tune", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.r35lb17tune";
        public static ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> DownforceKg;
        internal static ConfigEntry<float> DownforceRefKmh;
        internal static ConfigEntry<float> DownforceFrontBias;
        internal static ConfigEntry<float> GearSpeedMult;
        internal static ConfigEntry<float> TopSpeedKmh;
        internal static ConfigEntry<float> BrakeTorque;
        internal static ConfigEntry<float> SteerMul;
        internal static ConfigEntry<float> HighSpeedSteerMul;
        internal static ConfigEntry<float> FrontGripMul;
        internal static ConfigEntry<float> RearGripMul;
        internal static ConfigEntry<float> LogIntervalSec;

        public override void Load()
        {
            L = Log;
            try
            {
                Enabled = Config.Bind("General", "Enabled", true, "LB R35 特调总开关（只对 r35_lb17 生效）");
                DownforceKg = Config.Bind("Aero", "DownforceKg", 450f, "目标总下压力（kg）。套件已有 225kg 时补 225kg；0=不改");
                DownforceRefKmh = Config.Bind("Aero", "RefKmh", 300f, "达到该车速时补足到目标下压力（v² 增长），以上封顶");
        DownforceFrontBias = Config.Bind("Aero", "FrontBias", 0.54f, "front aero share 0..1 (higher = more front grip, less understeer)");
                GearSpeedMult = Config.Bind("Gearbox", "GearSpeedMult", 1.70f, "长齿比：每档极速/换档点倍率");
                TopSpeedKmh = Config.Bind("Gearbox", "TopSpeedKmh", 410f, "极速限速 km/h（所有档位/表速封顶）");
        BrakeTorque = Config.Bind("Brakes", "BrakeTorque", 20000f, "brake torque written to RCC.brakeTorque");
        SteerMul = Config.Bind("Handling", "SteerAngleMul", 1.25f, "steer angle multiplier");
        HighSpeedSteerMul = Config.Bind("Handling", "HighSpeedSteerMul", 1.50f, "high-speed steer multiplier (reduce high-speed understeer)");
        FrontGripMul = Config.Bind("Handling", "FrontGripMul", 1.85f, "front grip multiplier (curves x sqrt, once)");
        RearGripMul = Config.Bind("Handling", "RearGripMul", 1.55f, "rear grip multiplier (slightly lower than front = less understeer)");
                LogIntervalSec = Config.Bind("General", "LogIntervalSec", 20f, "是否每 N 秒打一次遥测；0=只打首次");
                Tune.Init();
                TickHost.EnsureCreated();
                Harmony.CreateAndPatchAll(typeof(TickHostPatch), Guid);
                Harmony.CreateAndPatchAll(typeof(LocalUpdatePatch), Guid);
                L.LogInfo("[r35tune] loaded: only r35_lb17 | downforce=" + DownforceKg.Value + "kg ref=" + DownforceRefKmh.Value
                    + "km/h | gear x" + GearSpeedMult.Value + " top=" + TopSpeedKmh.Value + " | brake=" + BrakeTorque.Value
                    + " | steer x" + SteerMul.Value + "/" + HighSpeedSteerMul.Value + " grip F" + FrontGripMul.Value + " R" + RearGripMul.Value);
            }
            catch (Exception e) { L.LogError("[r35tune] load: " + e); }
        }
    }

    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    internal static class TickHostPatch
    {
        static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
        {
            try
            {
                if (TickHost.IsOurs(__instance)) { TickHost.TickOnce(); return false; }
            }
            catch { }
            return true;
        }
        static void Postfix() { try { TickHost.TickOnce(); } catch { } }
    }

    /// <summary>CarLocalCustom.Update postfix：不依赖 GodConstant.playerCar，在车库/预览里也能对 r35_lb17 生效。</summary>
    [HarmonyPatch(typeof(CarLocalCustom), nameof(CarLocalCustom.Update))]
    internal static class LocalUpdatePatch
    {
        static void Postfix(CarLocalCustom __instance)
        {
            try { Tune.OnLocalUpdate(__instance); } catch { }
        }
    }

    internal static class TickHost
    {
        static GameObject _go;
        static PlanetJem.Debugging.ImguiDrawer _ui;
        static int _lastTickFrame = -1;
        static int _nextInitTryFrame = -1;
        static bool _tickLogged, _createFailLogged;

        internal static void EnsureCreated() { try { Ensure(); } catch { } }

        internal static bool IsOurs(PlanetJem.Debugging.ImguiDrawer inst)
        {
            Ensure();
            try { return inst != null && _ui != null && inst.Pointer == _ui.Pointer; }
            catch { return false; }
        }

        static bool Ensure()
        {
            if (_ui != null) return true;
            int frame = -1; try { frame = Time.frameCount; } catch { }
            if (frame >= 0 && frame < _nextInitTryFrame) return false;
            _nextInitTryFrame = frame >= 0 ? frame + 300 : 0;
            try
            {
                if (_go == null) { _go = new GameObject("RoninR35TuneTick"); UnityEngine.Object.DontDestroyOnLoad(_go); }
                var comp = _go.AddComponent(Il2CppType.Of<PlanetJem.Debugging.ImguiDrawer>());
                _ui = comp != null ? comp.TryCast<PlanetJem.Debugging.ImguiDrawer>() : null;
                if (_ui != null) { try { _ui.enabled = true; } catch { } Log("tick host ready"); }
            }
            catch (Exception e)
            {
                if (!_createFailLogged) { _createFailLogged = true; Log("tick host create failed: " + e.Message); }
            }
            return _ui != null;
        }

        internal static void TickOnce()
        {
            try
            {
                Ensure();
                int frame = Time.frameCount;
                if (frame == _lastTickFrame) return;
                _lastTickFrame = frame;
                if (!_tickLogged) { _tickLogged = true; Log("tick driven by ImguiDrawer.OnGUI"); }
                Tune.Tick();
            }
            catch { }
        }

        static void Log(string msg)
        {
            try { if (Plugin.L != null) Plugin.L.LogInfo("[r35tune] " + msg); } catch { }
        }
    }

    internal static class Tune
    {
        static bool _inited;
        static float _nextLog;

        static int _carId;
        static float[] _maxOrig, _tgtOrig;
        static float _maxOrigV, _orgOrigV, _steer0, _high0, _brake0;
        static float _kitDf = -1f;
        static bool _cached;
        static readonly HashSet<int> _gripDone = new HashSet<int>();
        static bool _loggedBaseline, _loggedGear, _loggedDf, _loggedGrip;
        static string _carTag = "";
        static int _lastApplyFrame = -1;
        static readonly HashSet<IntPtr> _diagPtrs = new HashSet<IntPtr>();

        internal static void Init() { _inited = true; }

        static string _regPath;
        static DateTime _regMtime = DateTime.MinValue;
        static readonly Dictionary<int, string> _regMap = new Dictionary<int, string>();
        static float _nextRegTry;

        static string ResolveRegPath()
        {
            if (!string.IsNullOrEmpty(_regPath)) return _regPath;
            try
            {
                string root = @"D:\NR3312";
                try
                {
                    string bp = BepInEx.Paths.BepInExRootPath;
                    if (!string.IsNullOrEmpty(bp))
                    {
                        string parent = Path.GetDirectoryName(bp.TrimEnd('\\', '/'));
                        if (!string.IsNullOrEmpty(parent)) root = parent;
                    }
                }
                catch { }
                _regPath = Path.Combine(root, "azx777-mods", "CustomCars", "owned_custom_cars.json");
            }
            catch { }
            return _regPath;
        }

        static void RefreshReg()
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now < _nextRegTry) return;
                _nextRegTry = now + 1f;
                var path = ResolveRegPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                DateTime mt = File.GetLastWriteTimeUtc(path);
                if (mt == _regMtime && _regMap.Count > 0) return;
                string text = File.ReadAllText(path);
                var map = new Dictionary<int, string>();
                foreach (Match m in Regex.Matches(text, "\"(\\d+)\"\\s*:\\s*\"([^\"]+)\""))
                {
                    int sid; if (int.TryParse(m.Groups[1].Value, out sid) && sid > 0) map[sid] = m.Groups[2].Value.Trim();
                }
                if (map.Count > 0) { _regMap.Clear(); foreach (var kv in map) _regMap[kv.Key] = kv.Value; _regMtime = mt; }
            }
            catch { }
        }

        static bool IsTarget(CarLocalCustom cl)
        {
            try
            {
                int saveID = 0;
                try { saveID = cl.carLocal_saveID; } catch { }
                if (saveID > 0)
                {
                    RefreshReg();
                    string id;
                    if (_regMap.TryGetValue(saveID, out id) && string.Equals(id, "r35_lb17", StringComparison.OrdinalIgnoreCase)) return true;
                }
                string nm = "";
                try { nm = cl.carName ?? ""; } catch { }
                if (nm.IndexOf("r35_lb17", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (nm.IndexOf("LB-WORKS TYPE 2", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            catch { }
            return false;
        }

        static float[] ReadArr(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> arr)
        {
            if (arr == null) return null;
            var a = new float[arr.Length];
            for (int i = 0; i < arr.Length; i++) a[i] = arr[i];
            return a;
        }

        static string Fmt(float[] a)
        {
            if (a == null) return "null";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < a.Length; i++) { if (i > 0) sb.Append(","); sb.Append(a[i].ToString("0")); }
            return sb.ToString();
        }

        internal static void Tick()
        {
            if (!_inited) Init();
            if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
            RCC_CarControllerV3 rcc = null;
            try { rcc = GodConstant.Instance != null ? GodConstant.Instance.playerCar : null; } catch { }
            if (rcc == null) return;
            CarLocalCustom cl = null;
            try { cl = rcc.carLocal; } catch { }
            if (cl == null) return;
            Apply(cl);
        }

        internal static void OnLocalUpdate(CarLocalCustom cl)
        {
            if (!_inited) Init();
            if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
            Apply(cl);
        }

        static void Apply(CarLocalCustom cl)
        {
            if (cl == null) return;
            if (!IsTarget(cl))
            {
                // 诊断：只对 donor=76 的非目标车打一次，确认命中条件
                try
                {
                    var o = cl.carOrigin;
                    if (o != null && o.modelType == car_carOrigin.ModelType.sannis_sykina_GTSR_1989_SINMO && _diagPtrs.Add(cl.Pointer))
                    {
                        string nm = ""; try { nm = cl.carName ?? ""; } catch { }
                        Plugin.L?.LogInfo("[r35tune] non-target donor=76: saveID=" + cl.carLocal_saveID + " carName='" + nm + "' modelYear=" + o.modelYear + " chassis=" + o.chassisType + " reg=" + _regMap.Count);
                    }
                }
                catch { }
                return;
            }
            RCC_CarControllerV3 rcc = null;
            try { rcc = cl.rcc; } catch { }
            if (rcc == null) { try { rcc = GodConstant.Instance.playerCar; } catch { } }
            if (rcc == null) return;

            int id = 0;
            try { id = rcc.GetInstanceID(); } catch { }
            if (id != _carId || !_cached)
            {
                _carId = id;
                _cached = false;
                Cache(rcc, cl);
            }
            if (!_cached) return;

            int frame = Time.frameCount;
            if (frame == _lastApplyFrame) return;
            _lastApplyFrame = frame;

            // ---------- 变速箱：每帧从原厂数组重写（长齿比 + 410 封顶） ----------
            float k = Mathf.Max(1f, Plugin.GearSpeedMult.Value);
            float cap = Mathf.Max(50f, Plugin.TopSpeedKmh.Value);
            try
            {
                var arr = rcc.maxSpeedForGear;
                if (arr != null && _maxOrig != null)
                    for (int i = 0; i < arr.Length && i < _maxOrig.Length; i++) arr[i] = Mathf.Min(cap, _maxOrig[i] * k);
            }
            catch { }
            try
            {
                var arr = rcc.targetSpeedForGear;
                if (arr != null && _tgtOrig != null)
                    for (int i = 0; i < arr.Length && i < _tgtOrig.Length; i++) arr[i] = Mathf.Min(cap, _tgtOrig[i] * k);
            }
            catch { }
            try { rcc.maxspeed = cap; } catch { }
            try { rcc.orgMaxSpeed = cap; } catch { }
            try { cl.carData.ogMaxSpeed = cap; } catch { }

            // ---------- 刹车 / 转向 ----------
            try { rcc.brakeTorque = Plugin.BrakeTorque.Value; } catch { }
            try { rcc.ABS = true; } catch { }
            if (_steer0 > 0f)
            {
                try { rcc.steerAngle = _steer0 * Plugin.SteerMul.Value; } catch { }
                try { rcc.highspeedsteerAngle = _high0 * Plugin.HighSpeedSteerMul.Value; } catch { }
            }

            // ---------- 抓地：每个车实例只乘一次 ----------
            if (id != 0 && !_gripDone.Contains(id))
            {
                try
                {
                    float mf = Mathf.Sqrt(Mathf.Max(1f, Plugin.FrontGripMul.Value));
                    float mr = Mathf.Sqrt(Mathf.Max(1f, Plugin.RearGripMul.Value));
                    var ws = rcc.allWheelColliders;
                    int done = 0, nf = 0, nr = 0;
                    if (ws != null)
                    {
                        Vector3 cp = Vector3.zero, fwd = Vector3.forward;
                        try { cp = rcc.transform.position; fwd = rcc.transform.forward; } catch { }
                        for (int i = 0; i < ws.Length; i++)
                        {
                            var w = ws[i];
                            if (w == null) continue;
                            bool isFront = true;
                            try { var rel = w.transform.position - cp; isFront = Vector3.Dot(rel, fwd) >= 0f; } catch { }
                            float m = isFront ? mf : mr;
                            if (isFront) nf++; else nr++;
                            try
                            {
                                var c = w.sidewaysFrictionCurve;
                                c.extremumValue *= m; c.asymptoteValue *= m;
                                w.sidewaysFrictionCurve = c;
                            }
                            catch { }
                            try
                            {
                                var f = w.forwardFrictionCurve;
                                f.extremumValue *= m; f.asymptoteValue *= m;
                                w.forwardFrictionCurve = f;
                            }
                            catch { }
                            done++;
                        }
                    }
                    _gripDone.Add(id);
                    if (!_loggedGrip)
                    {
                        _loggedGrip = true;
                        Plugin.L?.LogInfo("[r35tune] grip: front x" + Plugin.FrontGripMul.Value.ToString("0.00") + " (curve x" + mf.ToString("0.000") + ") / rear x"
                            + Plugin.RearGripMul.Value.ToString("0.00") + " (curve x" + mr.ToString("0.000") + ") on " + done + " wheels (" + nf + "F/" + nr + "R, once)");
                    }
                }
                catch (Exception e) { Plugin.L?.LogWarning("[r35tune] grip: " + e.Message); }
            }

            // ---------- 下压力：只对当前驾驶车施加，避免预览/其它车吃额外力 ----------
            bool isPlayer = false;
            try
            {
                var pc = GodConstant.Instance.playerCar;
                if (pc != null && pc.carLocal != null && pc.carLocal.Pointer == cl.Pointer) isPlayer = true;
            }
            catch { }
            if (isPlayer) ApplyDownforce(rcc, cl);

            // ---------- 日志 ----------
            try
            {
                float now = Time.realtimeSinceStartup;
                float iv = Plugin.LogIntervalSec != null ? Plugin.LogIntervalSec.Value : 0f;
                if (iv > 0f && now >= _nextLog)
                {
                    _nextLog = now + iv;
                    float sp = 0f; try { sp = rcc.speed; } catch { }
                    Plugin.L?.LogInfo("[r35tune] telemetry speed=" + sp.ToString("0") + " gear=" + rcc.currentGear + " rpm=" + rcc.engineRPM.ToString("0")
                        + " brake=" + rcc.brakeTorque.ToString("0") + " maxspeed=" + rcc.maxspeed.ToString("0") + " maxGear=" + Fmt(ReadArr(rcc.maxSpeedForGear)));
                }
            }
            catch { }
        }

        static void Cache(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                string tag = "";
                try { tag = cl.carName ?? ""; } catch { }
                try { tag += " | model=" + cl.carOrigin.modelType + " year=" + cl.carOrigin.modelYear; } catch { }
                _carTag = tag;
                _maxOrig = ReadArr(rcc.maxSpeedForGear);
                _tgtOrig = ReadArr(rcc.targetSpeedForGear);
                _maxOrigV = rcc.maxspeed;
                _orgOrigV = rcc.orgMaxSpeed;
                _steer0 = rcc.steerAngle;
                _high0 = rcc.highspeedsteerAngle;
                _brake0 = rcc.brakeTorque;
                _kitDf = -1f;
                _loggedGear = false; _loggedDf = false;
                _cached = _maxOrig != null;
                if (_loggedBaseline) { _loggedBaseline = false; }
                Plugin.L?.LogInfo("[r35tune] TARGET r35_lb17: " + _carTag);
                Plugin.L?.LogInfo("[r35tune] baseline: maxSpeedForGear=[" + Fmt(_maxOrig) + "] targetSpeedForGear=[" + Fmt(_tgtOrig)
                    + "] maxspeed=" + _maxOrigV.ToString("0") + " orgMaxSpeed=" + _orgOrigV.ToString("0")
                    + " brakeTorque=" + _brake0.ToString("0") + " steer=" + _steer0.ToString("0") + "/" + _high0.ToString("0"));
            }
            catch (Exception e) { Plugin.L?.LogWarning("[r35tune] cache: " + e.Message); _cached = false; }
        }

        static void ApplyDownforce(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                float target = Plugin.DownforceKg.Value;
                if (target <= 0f) return;

                if (_kitDf < 0f)
                {
                    float v = 0f;
                    try
                    {
                        var data = cl.carData;
                        if (data != null)
                        {
                            try { v = data.getCar_downforce(null, false); } catch { }
                            if (v <= 0f) { try { v = data.carDownforce; } catch { } }
                        }
                    }
                    catch { }
                    _kitDf = Mathf.Max(0f, v);
                }

                float extraKg = Mathf.Max(0f, target - _kitDf);
                if (!_loggedDf)
                {
                    _loggedDf = true;
                    Plugin.L?.LogInfo("[r35tune] downforce: kit=" + _kitDf.ToString("0") + "kg target=" + target.ToString("0")
                        + "kg => extra=" + extraKg.ToString("0") + "kg at >=" + Plugin.DownforceRefKmh.Value.ToString("0")
                        + "km/h (v^2, front " + (Plugin.DownforceFrontBias.Value * 100f).ToString("0") + "%)");
                }
                if (extraKg <= 0f) return;

                Rigidbody rb = null;
                try { rb = rcc.rigid; } catch { }
                if (rb == null) return;
                float speedKmh = 0f;
                try { speedKmh = rb.velocity.magnitude * 3.6f; } catch { return; }
                if (speedKmh < 1f) return;

                float ratio = Mathf.Clamp01(speedKmh / Mathf.Max(1f, Plugin.DownforceRefKmh.Value));
                ratio *= ratio;
                float newtons = extraKg * 9.81f * ratio;
                float dt = Time.deltaTime, fdt = Time.fixedDeltaTime;
                if (fdt <= 0f) return;
                newtons *= Mathf.Clamp(dt / fdt, 0.05f, 5f);
                if (newtons <= 0f) return;

                float front = Mathf.Clamp01(Plugin.DownforceFrontBias.Value);
                float rear = 1f - front;
                var tr = rb.transform;
                Vector3 fwd = tr.forward;
                Vector3 pos = rb.position;
                Vector3 down = Vector3.down;
                if (front > 0.001f) rb.AddForceAtPosition(down * (newtons * front), pos + fwd * 1.4f, ForceMode.Force);
                if (rear > 0.001f) rb.AddForceAtPosition(down * (newtons * rear), pos - fwd * 1.4f, ForceMode.Force);
            }
            catch { }
        }
    }
}
