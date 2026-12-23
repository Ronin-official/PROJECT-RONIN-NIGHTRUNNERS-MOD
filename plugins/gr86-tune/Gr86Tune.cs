using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Ronin.GR86Tune
{
    /// <summary>
    /// GR86 Varis Arising-I (gr86_varis_arising) only:
    ///  - total aero downforce target 650kg at RefKmh (v^2 growing, clamped above RefKmh)
    ///  - UI downforce stat shows the same target.
    /// Does not touch the shared car origin or other cars.
    /// </summary>
    [BepInPlugin(Guid, "NR GR86 Varis Tune", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.gr86tune";
        public static ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> DownforceKg;
        internal static ConfigEntry<float> RefKmh;
        internal static ConfigEntry<float> FrontBias;
        internal static ConfigEntry<float> LogIntervalSec;
        internal static ConfigEntry<bool> PatchUiStats;
        internal static ConfigEntry<int> GearCount;
        internal static ConfigEntry<string> GearRatios;
        internal static ConfigEntry<float> TopSpeedKmh;
        internal static ConfigEntry<float> MaxSpeedKmh;
        internal static ConfigEntry<float> TorqueNm;
        internal static ConfigEntry<int> WeightKg;
        internal static ConfigEntry<float> FinalDrive;
        internal static ConfigEntry<float> TireRadiusM;
        internal static ConfigEntry<float> GearMaxRpm;
        internal static ConfigEntry<bool> AwdEnabled;
        internal static ConfigEntry<float> AwdFrontShare;
        internal static ConfigEntry<float> AwdLaunchFrontShare;
        internal static ConfigEntry<float> AwdRampEndKmh;
        internal static ConfigEntry<float> TorqueFlat;

        public override void Load()
        {
            L = Log;
            try
            {
                Enabled = Config.Bind("General", "Enabled", true, "GR86 Varis tune enabled (gr86_varis_arising only)");
                DownforceKg = Config.Bind("Aero", "DownforceKg", 650f, "Target total downforce (kg). extra = target - installed kit downforce; 0 = disabled");
                RefKmh = Config.Bind("Aero", "RefKmh", 200f, "Speed at which target downforce is fully reached (v^2, clamped above)");
                FrontBias = Config.Bind("Aero", "FrontBias", 0.45f, "Front aero share 0..1");
                LogIntervalSec = Config.Bind("General", "LogIntervalSec", 20f, "Diagnostic telemetry interval; 0 = only first");
                PatchUiStats = Config.Bind("UI", "PatchUiStats", true, "Show DownforceKg on the customization stat panels for GR86");
                GearCount = Config.Bind("Drivetrain", "GearCount", 6, "GR86 forward gear count (donor AE86 has 5)");
                GearRatios = Config.Bind("Drivetrain", "GearRatios", "3.626,2.188,1.541,1.213,1.000,0.767", "GR86 6MT gear ratios (source drivetrain.ini)");
                TopSpeedKmh = Config.Bind("Drivetrain", "TopSpeedKmh", 230f, "GR86 source top speed shown on UI stats");
                MaxSpeedKmh = Config.Bind("Drivetrain", "MaxSpeedKmh", 410f, "Tuned top speed (km/h): rescales all 6 gear speeds so 6th max = this, and raises RCC/carData maxspeed cap");
                TorqueNm = Config.Bind("Drivetrain", "TorqueNm", 412f, "GR86 source stock peak torque shown on UI stats");
                WeightKg = Config.Bind("Drivetrain", "WeightKg", 1300, "GR86 source weight shown on UI stats");
                FinalDrive = Config.Bind("Drivetrain", "FinalDrive", 4.10f, "GR86 source final drive (drivetrain.ini FINAL)");
                TireRadiusM = Config.Bind("Drivetrain", "TireRadiusM", 0.31f, "GR86 source tyre radius (tyres.ini RADIUS)");
                GearMaxRpm = Config.Bind("Drivetrain", "GearMaxRpm", 8000f, "GR86 source engine limiter used to derive per-gear max speeds");
                AwdEnabled = Config.Bind("Drivetrain", "AwdEnabled", true, "Give GR86 a rear-biased AWD (torque split via RCC BIASED wheel type)");
                AwdFrontShare = Config.Bind("Drivetrain", "AwdFrontShare", 0.30f, "High-speed front axle torque share (0.30 = 30 front : 70 rear, rear-biased; 0.5 = 50:50)");
                AwdLaunchFrontShare = Config.Bind("Drivetrain", "AwdLaunchFrontShare", 0.35f, "Low-speed front axle torque share (kept modest to avoid a rocket launch)");
                AwdRampEndKmh = Config.Bind("Drivetrain", "AwdRampEndKmh", 120f, "Above this speed use AwdFrontShare");
                TorqueFlat = Config.Bind("Drivetrain", "TorqueFlat", 1.10f, "Flatten per-gear torque curves to this value (1.0=max/constant torque; 0=keep RCC's original rising shape). Fixes weak mid-rpm / 250 km/h wall.");

                Tune.Init();
                TickHost.EnsureCreated();
                Harmony.CreateAndPatchAll(typeof(TickHostPatch), Guid);
                Harmony.CreateAndPatchAll(typeof(LocalUpdatePatch), Guid);
                Harmony.CreateAndPatchAll(typeof(RccFixedPatch), Guid);
                if (PatchUiStats.Value)
                {
                    Harmony.CreateAndPatchAll(typeof(UiStatsOriginalPatch), Guid);
                    Harmony.CreateAndPatchAll(typeof(UiStatsChoosePartPatch), Guid);
                    Harmony.CreateAndPatchAll(typeof(UiStatsShoppingCartPatch), Guid);
                }
                L.LogInfo("[gr86tune] loaded: only gr86_varis_arising | downforce=" + DownforceKg.Value + "kg ref=" + RefKmh.Value
                    + "km/h front=" + (FrontBias.Value * 100f).ToString("0") + "% | UI=" + PatchUiStats.Value
                    + " | gears=" + GearCount.Value + " ratios=" + GearRatios.Value + " torque=" + TorqueNm.Value + "Nm");
            }
            catch (Exception e) { L.LogError("[gr86tune] load: " + e); }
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

    [HarmonyPatch(typeof(CarLocalCustom), nameof(CarLocalCustom.Update))]
    internal static class LocalUpdatePatch
    {
        static void Postfix(CarLocalCustom __instance)
        {
            try { Tune.OnLocalUpdate(__instance); } catch { }
        }
    }

    [HarmonyPatch(typeof(RCC_CarControllerV3), "FixedUpdate")]
    internal static class RccFixedPatch
    {
        static void Prefix(RCC_CarControllerV3 __instance)
        {
            try { Tune.EnforceFixedCaps(__instance); } catch { }
        }
    }

    [HarmonyPatch(typeof(customization_storageUI), "get_player_originalStats")]
    internal static class UiStatsOriginalPatch
    {
        static void Postfix(ref customization_storageUI.CAR_UI_STATS __result)
        {
            try { Tune.OverrideUiStats(__result); } catch { }
        }
    }

    [HarmonyPatch(typeof(customization_storageUI), "get_player_choosePartStats")]
    internal static class UiStatsChoosePartPatch
    {
        static void Postfix(ref customization_storageUI.CAR_UI_STATS __result)
        {
            try { Tune.OverrideUiStats(__result); } catch { }
        }
    }

    [HarmonyPatch(typeof(customization_storageUI), "get_player_shoppingCartStats")]
    internal static class UiStatsShoppingCartPatch
    {
        static void Postfix(ref customization_storageUI.CAR_UI_STATS __result)
        {
            try { Tune.OverrideUiStats(__result); } catch { }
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
                if (_go == null) { _go = new GameObject("RoninGR86TuneTick"); UnityEngine.Object.DontDestroyOnLoad(_go); }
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
            try { if (Plugin.L != null) Plugin.L.LogInfo("[gr86tune] " + msg); } catch { }
        }
    }

    internal static class Tune
    {
        static bool _inited;
        static int _carId;
        static bool _loggedDf;
        static float _nextLog;
        static string _carTag = "";
        static readonly HashSet<IntPtr> _diagPtrs = new HashSet<IntPtr>();
        static Type _tmpType;
        static PropertyInfo _tmpTextProp;
        static int _hudNameFrame = -999;
        static bool _diagDumped;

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

        internal static bool IsTarget(CarLocalCustom cl)
        {
            try
            {
                int saveID = 0;
                try { saveID = cl.carLocal_saveID; } catch { }
                if (saveID > 0)
                {
                    RefreshReg();
                    string id;
                    if (_regMap.TryGetValue(saveID, out id) && string.Equals(id, "gr86_varis_arising", StringComparison.OrdinalIgnoreCase)) return true;
                }
                string nm = "";
                try { nm = cl.carName ?? ""; } catch { }
                if (nm.IndexOf("gr86_varis_arising", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (nm.IndexOf("GR86 Varis", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            catch { }
            return false;
        }

        static bool PlayerDrivingGr86()
        {
            try
            {
                var cars = Resources.FindObjectsOfTypeAll<CarLocalCustom>();
                if (cars == null) return false;
                for (int i = 0; i < cars.Length; i++)
                {
                    var cl = cars[i];
                    if (cl == null) continue;
                    if (IsTarget(cl)) return true;
                }
            }
            catch { }
            return false;
        }

        static CarLocalCustom FindGr86Cl()
        {
            try
            {
                var cars = Resources.FindObjectsOfTypeAll<CarLocalCustom>();
                if (cars == null) return null;
                for (int i = 0; i < cars.Length; i++)
                {
                    var cl = cars[i];
                    if (cl != null && IsTarget(cl)) return cl;
                }
            }
            catch { }
            return null;
        }

        static float _uiT;
        static bool _uiCtx;

        internal static void OverrideUiStats(customization_storageUI.CAR_UI_STATS st)
        {
            try
            {
                if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
                _uiT += Time.deltaTime;
                if (_uiT > 2f) { _uiT = 0f; _uiCtx = PlayerDrivingGr86(); }
                if (!_uiCtx && !PlayerDrivingGr86()) return;
                float target = Plugin.DownforceKg != null ? Plugin.DownforceKg.Value : 650f;
                if (target > 0f) st.downforce = (int)Mathf.Round(target);
                var gcl = FindGr86Cl();
                if (gcl == null) return;
                CarData gd = null;
                try { gd = gcl.carData; } catch { }
                if (gd == null) return;
                float hp = 0f;
                try { hp = gd.carHP; } catch { }
                if (hp > 50f)
                {
                    st.power_hp = (int)Math.Round(hp);
                    float stockHp = 368f;
                    float tq = (Plugin.TorqueNm != null ? Plugin.TorqueNm.Value : 412f) * (hp / stockHp);
                    st.tq = (int)Math.Round(tq);
                }
                st.topSpeed = (int)Math.Round(Plugin.MaxSpeedKmh != null ? Plugin.MaxSpeedKmh.Value : (Plugin.TopSpeedKmh != null ? Plugin.TopSpeedKmh.Value : 230f));
                st.weight = Plugin.WeightKg != null ? Plugin.WeightKg.Value : 1300;
            }
            catch { }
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
            if (!IsTarget(cl)) return;

            bool isPlayer = false;
            try
            {
                var pc = GodConstant.Instance.playerCar;
                if (pc != null && pc.carLocal != null && pc.carLocal.Pointer == cl.Pointer) isPlayer = true;
            }
            catch { }
            if (!isPlayer) return;

            RCC_CarControllerV3 rcc = null;
            try { rcc = cl.rcc; } catch { }
            if (rcc == null) { try { rcc = GodConstant.Instance.playerCar; } catch { } }
            if (rcc == null) return;

            int id = 0;
            try { id = rcc.GetInstanceID(); } catch { }
            if (id != _carId)
            {
                _carId = id;
                _loggedDf = false;
                _nextLog = 0f;
                try
                {
                    string nm = ""; try { nm = cl.carName ?? ""; } catch { }
                    _carTag = nm + " | saveID=" + cl.carLocal_saveID;
                    Plugin.L?.LogInfo("[gr86tune] TARGET: " + _carTag);
                }
                catch { }
            }

            ApplyDownforce(rcc, cl);
            ApplyGearbox(rcc, cl);
            ApplyAwd(rcc, cl);
            if (!_diagDumped) { _diagDumped = true; DumpDrivetrain(rcc, cl); }
            try
            {
                float now = Time.realtimeSinceStartup;
                float iv = Plugin.LogIntervalSec != null ? Plugin.LogIntervalSec.Value : 0f;
                if (iv > 0f && now >= _nextLog)
                {
                    _nextLog = now + iv;
                    float sp = 0f; try { sp = rcc.speed; } catch { }
                    Plugin.L?.LogInfo("[gr86tune] telemetry speed=" + sp.ToString("0") + " gear=" + rcc.currentGear + " rpm=" + rcc.engineRPM.ToString("0")
                        + " engTq=" + SafeFloat(() => rcc.engineTorque).ToString("0") + " engTqMax=" + SafeFloat(() => rcc.engineTorqueMax).ToString("0")
                        + " curHP=" + (SafeFloat(() => rcc.engineTorque) * rcc.engineRPM / 9549f).ToString("0")
                        + " totalGears=" + rcc.totalGears + " maxSpeedCap=" + SafeFloat(() => rcc.maxspeed).ToString("0")
                        + " orgCap=" + SafeFloat(() => rcc.orgMaxSpeed).ToString("0")
                        + " ogMaxSpeed=" + SafeFloat(() => cl.carData.ogMaxSpeed).ToString("0")
                        + " maxGearSpeed=[" + FmtFloats(rcc.maxSpeedForGear) + "]");
                }
            }
            catch { }
        }

        static string _gearSig = "";
        static string _torqueCurveSig = "";
        static float[] _origMaxGear;
        static string _ratioRaw;
        static float[] _ratioCache;
        static bool _stateLogged;
        static bool _awdLogged;
        static bool _awdWarned;
        static RCC_CarControllerV3 _fixedTarget;
        static bool _fixedCapLogged;

        /// <summary>
        /// Last-write-wins top-speed enforcement. CarLocalCustom.Update postfix writes 410, but RCC's own
        /// Update/FixedUpdate can restore the 269 cap afterwards; enforce again right before physics.
        /// </summary>
        internal static void EnforceFixedCaps(RCC_CarControllerV3 rcc)
        {
            if (rcc == null || _fixedTarget == null || rcc != _fixedTarget) return;
            float top = Plugin.MaxSpeedKmh != null ? Plugin.MaxSpeedKmh.Value : 410f;
            if (top <= 20f) return;
            float before = 0f;
            try { before = rcc.maxspeed; } catch { }
            if (!_fixedCapLogged)
            {
                _fixedCapLogged = true;
                try { Plugin.L?.LogInfo("[gr86tune] FixedUpdate cap before=" + before.ToString("0") + " -> " + top.ToString("0") + " (org=" + rcc.orgMaxSpeed.ToString("0") + ")"); } catch { }
            }
            try { if (Math.Abs(rcc.maxspeed - top) > 0.2f) rcc.maxspeed = top; } catch { }
            try { if (Math.Abs(rcc.orgMaxSpeed - top) > 0.2f) rcc.orgMaxSpeed = top; } catch { }
            try
            {
                var cl = rcc.carLocal;
                if (cl != null && cl.carData != null && Math.Abs(cl.carData.ogMaxSpeed - top) > 0.2f) cl.carData.ogMaxSpeed = top;
            }
            catch { }
        }

        /// <summary>
        /// Rear-biased AWD for GR86 only: RCC WheelType.BIASED + biasedWheelTorque = front torque share.
        /// 0.35 front below 60 km/h ramping to 0.30 above 120 km/h -> 65-70% rear, not a 50:50 rocket.
        /// Writes CarData.drivetrain=AWD and both wheel-type fields so the game cannot fall back to RWD.
        /// </summary>
        static void ApplyAwd(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                if (Plugin.AwdEnabled == null || !Plugin.AwdEnabled.Value) return;
                float hi = Plugin.AwdFrontShare != null ? Plugin.AwdFrontShare.Value : 0.30f;
                float lo = Plugin.AwdLaunchFrontShare != null ? Plugin.AwdLaunchFrontShare.Value : 0.35f;
                float ramp = Plugin.AwdRampEndKmh != null ? Plugin.AwdRampEndKmh.Value : 120f;
                float kmh = 0f;
                try { kmh = rcc.speed; } catch { }
                float t = ramp > 1f ? Mathf.Clamp01(kmh / ramp) : 1f;
                float share = Mathf.Clamp(Mathf.Lerp(lo, hi, t), 0.05f, 0.5f);
                // RCC biasedWheelTorque is the REAR axle torque share in percent (0=all front, 100=all rear;
                // default 90). Writing 0.30 there was ~0.3% rear => nearly FWD, which is why it felt gutless.
                float rearPct = Mathf.Clamp01(1f - share) * 100f;
                CarData data = null;
                try { data = cl != null ? cl.carData : null; } catch { }
                if (data != null)
                {
                    try { if (data.drivetrain != CarData.Drivetrain.AWD) data.drivetrain = CarData.Drivetrain.AWD; } catch { }
                }
                var wt = RCC_CarControllerV3.WheelType.BIASED;
                try { if (rcc._wheelTypeChoise != wt) rcc._wheelTypeChoise = wt; } catch { }
                try { if (rcc._wheelTypeOriginal != wt) rcc._wheelTypeOriginal = wt; } catch { }
                try { if (Math.Abs(rcc.biasedWheelTorque - rearPct) > 0.2f) rcc.biasedWheelTorque = rearPct; } catch { }
                if (!_awdLogged)
                {
                    _awdLogged = true;
                    string drv = "?", wc = "?", wo = "?";
                    try { drv = data != null ? data.drivetrain.ToString() : "null"; } catch { }
                    try { wc = rcc._wheelTypeChoise.ToString(); } catch { }
                    try { wo = rcc._wheelTypeOriginal.ToString(); } catch { }
                    Plugin.L?.LogInfo("[gr86tune] AWD rear-biased applied: frontShare=" + lo.ToString("0.00") + "@0 -> " + hi.ToString("0.00") + "@>" + ramp.ToString("0") + "km/h; biasedWheelTorque(rear%)=" + ((1f - lo) * 100f).ToString("0") + "->" + ((1f - hi) * 100f).ToString("0") + "; drivetrain=" + drv + " wheelType=" + wc + "/" + wo);
                }
            }
            catch (Exception e)
            {
                if (!_awdWarned) { _awdWarned = true; Plugin.L?.LogWarning("[gr86tune] ApplyAwd: " + e.Message); }
            }
        }
        static void ApplyGearbox(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                int n = Plugin.GearCount != null ? Plugin.GearCount.Value : 6;
                string raw = Plugin.GearRatios != null ? (Plugin.GearRatios.Value ?? "") : "";
                float[] r;
                if (_ratioCache == null || !string.Equals(_ratioRaw, raw, StringComparison.Ordinal))
                {
                    var parts = raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    r = new float[parts.Length];
                    for (int i = 0; i < parts.Length; i++)
                    {
                        float.TryParse(parts[i].Trim(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out r[i]);
                    }
                    _ratioCache = r; _ratioRaw = raw;
                }
                r = _ratioCache;
                if (n < 2) return;
                if (n > r.Length) n = r.Length;
                for (int i = 0; i < n; i++) if (r[i] <= 0.02f) return;
                float maxRpm = Plugin.GearMaxRpm != null ? Plugin.GearMaxRpm.Value : 8000f;
                try { if (Math.Abs(rcc.maxEngineRPM - maxRpm) > 1f) rcc.maxEngineRPM = maxRpm; } catch { }
                try { if (Math.Abs(rcc.ogMaxRPM - maxRpm) > 1f) rcc.ogMaxRPM = maxRpm; } catch { }
                float finalDrive = Plugin.FinalDrive != null ? Plugin.FinalDrive.Value : 4.10f;
                float tireRadius = Plugin.TireRadiusM != null ? Plugin.TireRadiusM.Value : 0.31f;
                float kSpeed = maxRpm * (2f * Mathf.PI * tireRadius) / Mathf.Max(0.5f, finalDrive) * 0.06f;
                var maxs = new float[n];
                var tgts = new float[n];
                float topTarget = Plugin.MaxSpeedKmh != null ? Plugin.MaxSpeedKmh.Value : 410f;
                _fixedTarget = rcc;
                // Tuned gearbox: keep the source ratio spread, scale the whole set so 6th gear max = topTarget.
                if (topTarget > 20f && r[n - 1] > 0.02f)
                {
                    float stockTop = kSpeed / r[n - 1];
                    kSpeed *= topTarget / Mathf.Max(1f, stockTop);
                }
                for (int i = 0; i < n; i++)
                {
                    maxs[i] = kSpeed / r[i];
                    tgts[i] = maxs[i] * 0.95f;
                }
                // Cache the donor's original speed table before we replace it. It is the reference
                // for the per-gear torque-curve time axes (RCC builds one AnimationCurve per gear).
                try
                {
                    var curMax = rcc.maxSpeedForGear;
                    if (curMax != null && curMax.Length != n)
                    {
                        _origMaxGear = new float[curMax.Length];
                        for (int i = 0; i < curMax.Length; i++) _origMaxGear[i] = curMax[i];
                    }
                }
                catch { }
                bool changed = false;
                try { if (rcc.totalGears != n) { rcc.totalGears = n; changed = true; } } catch { }
                changed |= WriteGearArray(rcc.maxSpeedForGear, maxs, a => rcc.maxSpeedForGear = a);
                changed |= WriteGearArray(rcc.targetSpeedForGear, tgts, a => rcc.targetSpeedForGear = a);
                // Raise the RCC / CarData top-speed caps (they were 269 km/h, which capped the car below its gearing).
                if (topTarget > 20f)
                {
                    try { if (Math.Abs(rcc.maxspeed - topTarget) > 0.5f) { rcc.maxspeed = topTarget; changed = true; } } catch { }
                    try { if (Math.Abs(rcc.orgMaxSpeed - topTarget) > 0.5f) { rcc.orgMaxSpeed = topTarget; changed = true; } } catch { }
                    try { if (cl != null && cl.carData != null && Math.Abs(cl.carData.ogMaxSpeed - topTarget) > 0.5f) { cl.carData.ogMaxSpeed = topTarget; changed = true; } } catch { }
                }
                // RCC keeps one torque curve per gear. Donor 35 has 5 curves; after adding a 6th gear
                // the 6th curve was missing and the other curves were still built for the old 5 gear speeds.
                int curveLen = -1;
                try { curveLen = rcc.engineTorqueCurve != null ? rcc.engineTorqueCurve.Length : -1; } catch { }
                if (curveLen != n || changed)
                {
                    try
                    {
                        RebuildGearTorqueCurves(rcc, n, maxs, curveLen);
                    }
                    catch (Exception ec) { Plugin.L?.LogWarning("[gr86tune] rebuild curves: " + ec.Message); }
                }
                if (changed || !_stateLogged)
                {
                    _stateLogged = true;
                    string sig = "n=" + rcc.totalGears + " max=" + FmtFloats(rcc.maxSpeedForGear) + " tgt=" + FmtFloats(rcc.targetSpeedForGear);
                    _gearSig = sig;
                    Plugin.L?.LogInfo("[gr86tune] gearbox set: " + sig + " ratios=[" + string.Join(",", Array.ConvertAll(r, x => x.ToString("0.###"))) + "]");
                    Plugin.L?.LogInfo("[gr86tune] gearbox state: totalGears=" + rcc.totalGears + " curveLen=" + curveLen
                        + " NGear=" + SafeBool(() => rcc.NGear) + " currentGear=" + rcc.currentGear
                        + " automaticGear=" + SafeBool(() => rcc.automaticGear)
                        + " shiftThreshold=" + SafeFloat(() => rcc.gearShiftingThreshold)
                        + " autoGenCurves=" + SafeBool(() => rcc.autoGenerateGearCurves)
                        + " autoGenTargets=" + SafeBool(() => rcc.autoGenerateTargetSpeedsForChangingGear));
                }
            }
            catch (Exception e) { Plugin.L?.LogWarning("[gr86tune] gearbox: " + e.Message); }
        }

        static bool WriteGearArray(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> cur, float[] want,
            Action<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>> assign)
        {
            bool changed = false;
            if (cur == null || cur.Length != want.Length)
            {
                var na = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>(want.Length);
                for (int i = 0; i < want.Length; i++) na[i] = want[i];
                assign(na);
                return true;
            }
            for (int i = 0; i < want.Length; i++)
                if (Math.Abs(cur[i] - want[i]) > 0.005f) { cur[i] = want[i]; changed = true; }
            return changed;
        }

        static string FmtFloats(float[] a)
        {
            if (a == null) return "null";
            var s = new System.Text.StringBuilder();
            for (int i = 0; i < a.Length; i++) { if (i > 0) s.Append(','); s.Append(a[i].ToString("0.###")); }
            return s.ToString();
        }

        static int SafeInt(Func<int> f) { try { return f(); } catch { return -999; } }
        static float SafeFloat(Func<float> f) { try { return f(); } catch { return -999f; } }
        static bool SafeBool(Func<bool> f) { try { return f(); } catch { return false; } }

        /// <summary>
        /// RCC uses one AnimationCurve per forward gear (evaluated against speed in km/h).
        /// Donor 35 only has 5 curves. We extend to n curves and scale each curve's time axis
        /// from the donor max-speed reference to our new max speeds, so every gear (incl. 6th)
        /// has a proper torque curve instead of an out-of-range/missing one.
        /// </summary>
        static bool RebuildGearTorqueCurves(RCC_CarControllerV3 rcc, int n, float[] newMax, int oldLen)
        {
            try
            {
                var cs = rcc.engineTorqueCurve;
                if (cs == null || cs.Length == 0) return false;
                oldLen = cs.Length;
                var orig = _origMaxGear;
                var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<AnimationCurve>(n);
                for (int i = 0; i < n; i++)
                {
                    int src = Math.Min(i, oldLen - 1);
                    var baseCurve = cs[src];
                    if (baseCurve == null) { arr[i] = baseCurve; continue; }
                    try
                    {
                        var baseKeys = baseCurve.keys;
                        var keys = new AnimationCurve(baseKeys).keys;
                        // The donor curves peak at ~1.1063 x that gear's max speed (peak power near/after
                        // the shift point). Preserve that relationship for the new, longer gears; the
                        // old version scaled by max/orig which put peaks at 0.95 x max -> torque fell
                        // before redline (the "250 km/h gets weak" feel).
                        float tPeak = 0f, vPeak = -1f;
                        for (int k = 0; k < keys.Length; k++)
                            if (keys[k].value > vPeak) { vPeak = keys[k].value; tPeak = keys[k].time; }
                        float targetPeak = 1.1063f * newMax[i];
                        float scale = (i > 0 && tPeak > 0.1f && targetPeak > 0f) ? targetPeak / tPeak : 1f;
                        for (int k = 0; k < keys.Length; k++)
                        {
                            var kf = keys[k];
                            kf.time *= scale;
                            kf.inTangent /= scale;
                            kf.outTangent /= scale;
                            keys[k] = kf;
                        }
                        // RCC's donor curves are low at low/mid speed (v0~0.25..0.58, peak only near redline).
                        // At 240 km/h in 5th that gave only ~1.5k Nm / ~1.0k hp -> wall around 250. Flatten
                        // the curve to TorqueFlat so the engine actually delivers its torque across the range.
                        float flat = Plugin.TorqueFlat != null ? Plugin.TorqueFlat.Value : 1.10f;
                        if (flat > 0.01f)
                        {
                            for (int k = 0; k < keys.Length; k++)
                            {
                                var kf = keys[k];
                                kf.value = flat;
                                kf.inTangent = 0f;
                                kf.outTangent = 0f;
                                keys[k] = kf;
                            }
                        }
                        arr[i] = new AnimationCurve(keys);
                    }
                    catch { arr[i] = baseCurve; }
                }
                rcc.engineTorqueCurve = arr;
                int newLen = rcc.engineTorqueCurve != null ? rcc.engineTorqueCurve.Length : -1;
                Plugin.L?.LogInfo("[gr86tune] per-gear torque curves rebuilt: " + oldLen + "->" + newLen + " (6th uses scaled copy of last curve)");
                return newLen == n;
            }
            catch (Exception e)
            {
                Plugin.L?.LogWarning("[gr86tune] RebuildGearTorqueCurves: " + e.Message);
                return false;
            }
        }

        static void DumpDrivetrain(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                var d = cl.carData;
                string hp = "?", statTq = "?", ogTq = "?", low = "?", weight = "?", tqGet = "?";
                try { hp = d.carHP.ToString("0.###"); } catch { }
                try { statTq = d.engineCustomizationStaticTorque.ToString("0.###"); } catch { }
                try { ogTq = d.ogEngineTQ.ToString("0.###"); } catch { }
                try { low = d.carHPlow.ToString("0.###"); } catch { }
                try { weight = d.carWeight.ToString("0.###"); } catch { }
                try { tqGet = d.getCar_TQ(d.carHP).ToString(); } catch { }
                string engInfo = "?";
                try
                {
                    var e = d.carEngine;
                    if (e != null)
                    {
                        string mhp = "?", mtq = "?", shp = "?", tqm = "?", ck = "?";
                        try { mhp = e.maxPower_HP.ToString("0.###"); } catch { }
                        try { mtq = e.maxPower_engineTQ.ToString("0.###"); } catch { }
                        try { shp = e.stockHP.ToString("0.###"); } catch { }
                        try { tqm = e.tqModifier.ToString("0.###"); } catch { }
                        try { ck = e.engineTqCurve != null ? e.engineTqCurve.keys.Length.ToString() : "null"; } catch { }
                        engInfo = "maxHP=" + mhp + " maxTQ=" + mtq + " stockHP=" + shp + " tqMod=" + tqm + " curveLen=" + ck;
                    }
                }
                catch { }
                Plugin.L?.LogInfo("[gr86tune] DIAG carHP=" + hp + " statTQ=" + statTq + " ogTQ=" + ogTq + " lowHP=" + low
                    + " weight=" + weight + " getCar_TQ=" + tqGet + " | " + engInfo);
                string g = "?", tg = "?", top = "?", org = "?", total = "?", minR = "?", maxR = "?";
                try { g = FmtFloats(rcc.maxSpeedForGear); } catch { }
                try { tg = FmtFloats(rcc.targetSpeedForGear); } catch { }
                try { top = rcc.maxspeed.ToString("0.###"); } catch { }
                try { org = rcc.orgMaxSpeed.ToString("0.###"); } catch { }
                try { total = rcc.totalGears.ToString(); } catch { }
                try { minR = rcc.minEngineRPM.ToString("0"); } catch { }
                try { maxR = rcc.maxEngineRPM.ToString("0"); } catch { }
                Plugin.L?.LogInfo("[gr86tune] DIAG gears total=" + total + " maxGearSpeed=[" + g + "] targetGearSpeed=[" + tg
                    + "] maxspeed=" + top + " orgMaxSpeed=" + org + " rpm=" + minR + ".." + maxR);
                string tqCurve = "?";
                try
                {
                    var cs = rcc.engineTorqueCurve;
                    if (cs != null)
                    {
                        tqCurve = "curves=" + cs.Length;
                        try
                        {
                            var s = new System.Text.StringBuilder();
                            for (int i = 0; i < cs.Length && i < 8; i++)
                            {
                                var c = cs[i];
                                float maxV = 0f, maxT = 0f;
                                float firstV = 0f, lastV = 0f;
                                if (c != null && c.keys != null)
                                {
                                    if (c.keys.Length > 0) { firstV = c.keys[0].value; lastV = c.keys[c.keys.Length - 1].value; }
                                    for (int k = 0; k < c.keys.Length; k++)
                                    {
                                        var kf = c.keys[k];
                                        if (kf.value > maxV) { maxV = kf.value; maxT = kf.time; }
                                    }
                                }
                                s.Append(" [").Append(i).Append(":keys=").Append(c != null && c.keys != null ? c.keys.Length : 0)
                                 .Append(",peak=").Append(maxV.ToString("0")).Append("@").Append(maxT.ToString("0.###"))
                                 .Append(",v0=").Append(firstV.ToString("0.###")).Append(",vend=").Append(lastV.ToString("0.###")).Append("]");
                            }
                            tqCurve += s.ToString();
                        }
                        catch { }
                    }
                }
                catch { }
                Plugin.L?.LogInfo("[gr86tune] DIAG rcc.engineTorqueCurve=" + tqCurve + " engineTorqueMax=" + (rcc.engineTorqueMax.ToString("0.###"))
                    + " engineTorque=" + (rcc.engineTorque.ToString("0.###")));
            }
            catch (Exception e) { Plugin.L?.LogWarning("[gr86tune] DIAG fail: " + e.Message); }
        }

        /// <summary>Garage HUD still shows the donor (Sprinter Trueno); rewrite only the name text while GR86 is active.</summary>
        static void FixHudName()
        {
            try
            {
                if (Time.frameCount - _hudNameFrame < 30) return;
                _hudNameFrame = Time.frameCount;
                if (_tmpType == null)
                {
                    _tmpType = AccessTools.TypeByName("TMPro.TextMeshProUGUI");
                    if (_tmpType == null) _tmpType = AccessTools.TypeByName("TMPro.TMP_Text");
                    if (_tmpType != null) _tmpTextProp = _tmpType.GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
                }
                if (_tmpType == null || _tmpTextProp == null) return;
                var arr = Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.From(_tmpType));
                foreach (var o in arr)
                {
                    if (o == null) continue;
                    string txt = null;
                    try { txt = _tmpTextProp.GetValue(o, null) as string; } catch { }
                    if (string.IsNullOrEmpty(txt)) continue;
                    if (txt.IndexOf("TRUENO", StringComparison.OrdinalIgnoreCase) < 0
                        && txt.IndexOf("AE86", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string rep = Regex.Replace(txt, @"(?im)^.*(?:SPRINTER\s+TRUENO|TRUENO|AE86).*$", "Toyota GR86 Varis Arising-I (2021)");
                    if (string.Equals(rep, txt, StringComparison.Ordinal)) rep = "Toyota GR86 Varis Arising-I (2021)";
                    try { _tmpTextProp.SetValue(o, rep, null); } catch { }
                }
            }
            catch { }
        }

        static void ApplyDownforce(RCC_CarControllerV3 rcc, CarLocalCustom cl)
        {
            try
            {
                float target = Plugin.DownforceKg.Value;
                if (target <= 0f) return;

                float kitDf = 0f;
                try
                {
                    var data = cl.carData;
                    if (data != null)
                    {
                        try { kitDf = data.getCar_downforce(null, false); } catch { }
                        if (kitDf <= 0f) { try { kitDf = data.carDownforce; } catch { } }
                    }
                }
                catch { }
                if (kitDf < 0f) kitDf = 0f;

                float extraKg = Mathf.Max(0f, target - kitDf);
                if (!_loggedDf)
                {
                    _loggedDf = true;
                    Plugin.L?.LogInfo("[gr86tune] downforce: kit=" + kitDf.ToString("0") + "kg target=" + target.ToString("0")
                        + "kg => extra=" + extraKg.ToString("0") + "kg at >=" + Plugin.RefKmh.Value.ToString("0")
                        + "km/h (v^2, front " + (Plugin.FrontBias.Value * 100f).ToString("0") + "%)");
                }
                if (extraKg <= 0f) return;

                Rigidbody rb = null;
                try { rb = rcc.rigid; } catch { }
                if (rb == null) return;
                float speedKmh = 0f;
                try { speedKmh = rb.velocity.magnitude * 3.6f; } catch { return; }
                if (speedKmh < 1f) return;

                float ratio = Mathf.Clamp01(speedKmh / Mathf.Max(1f, Plugin.RefKmh.Value));
                ratio *= ratio;
                float newtons = extraKg * 9.81f * ratio;
                float dt = Time.deltaTime, fdt = Time.fixedDeltaTime;
                if (fdt <= 0f) return;
                newtons *= Mathf.Clamp(dt / fdt, 0.05f, 5f);
                if (newtons <= 0f) return;

                float front = Mathf.Clamp01(Plugin.FrontBias.Value);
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
