using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.AutoAWD
{
    /// <summary>
    /// Super Boost AWD（2.5.0）：
    ///  · 开：每帧写 AWD + Original（原生四驱/后驱都一样）
    ///  · 关：按 OffForcesRwd 决定是否强制后驱（只改轮组，不落存档）
    ///        本来就有四驱，只改驱动形式等于没变化，必须给扭矩才有"火箭"。
    ///  · 关：恢复这台车**第一次被插件碰到之前**的驱动形式与扭矩
    /// </summary>
    [BepInPlugin(Guid, "Super Boost AWD", "2.9.6")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrjautoawd";
        public static BepInEx.Logging.ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> SetDataDrivetrain;
        internal static ConfigEntry<bool> DebugLog;
        internal static ConfigEntry<float> HybridAboveKmh;
        internal static ConfigEntry<bool> OffForcesRwd;
        internal static ConfigEntry<bool> RwdWritesData;
        internal static ConfigEntry<bool> SkipDriftCars;
        internal static ConfigEntry<bool> LaunchBoost;
        internal static ConfigEntry<int> AwdTorqueSplit;
        internal static ConfigEntry<float> BiasedTorque;
        internal static ConfigEntry<bool> OverwriteGas;
        internal static ConfigEntry<bool> RepairOnly;
        /// <summary>由菜单 7 打开：每帧压回 AWD，但不改 bias / split（保原厂偏置）</summary>
        public static bool RepairMode;
        internal static ConfigEntry<string> RwdLockedCars;

        struct Orig
        {
            public CarData.Drivetrain drive;
            public RCC_CarControllerV3.WheelType choice;
            public RCC_CarControllerV3.WheelType original;
            public bool launchBoost;
            public bool awdSplit;
            public float biased;
        }

        static readonly Dictionary<string, Orig> _orig = new Dictionary<string, Orig>();
        static readonly Dictionary<string, bool> _last = new Dictionary<string, bool>();
        static int _logs;
        static float _nextDbg;
        static float _nextDrift;
        static float _nextFx;
        // 正在驾驶的车（FixedUpdate 里要拿它重新压一遍：游戏会在我们写完之后再改写）
        static RCC_CarControllerV3 _playerRcc;
        static CarData _playerData;
        static string _playerKey = "";

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("AWD", "Enabled", false, "AWD for the current car; off restores its stock drivetrain");
            SetDataDrivetrain = Config.Bind("AWD", "SetDataDrivetrain", true, "also write CarData.drivetrain (turn off to test the old behaviour)");
            DebugLog = Config.Bind("AWD", "DebugLog", true, "log the car's drivetrain state once per second");
            HybridAboveKmh = Config.Bind("AWD", "HybridAboveKmh", 0f,
                new ConfigDescription("后驱锁车辆的自动四驱阈值 km/h：超过就临时切四驱（0 = 关闭，一直后驱）",
                    new AcceptableValueRange<float>(0f, 400f)));
            RwdLockedCars = Config.Bind("AWD", "RwdLockedCars", "",
                "被锁成后驱的车（逗号分隔车名）。游戏每帧会把 BIASED/AWD 写回，这里锁住 RWD。菜单 6 自动写入。");
            OffForcesRwd = Config.Bind("AWD", "OffForcesRwd", false,
                "关掉时强制后驱（等价 Sleeper AWD 的行为）。只改轮组、不写 CarData，所以不进存档。");
            RwdWritesData = Config.Bind("AWD", "RwdWritesData", true,
                "强制后驱时同时写 CarData.drivetrain —— 物理读的是这个字段，不写就还是四驱。游戏读档会按车型重算，不会永久保存。");
            SkipDriftCars = Config.Bind("AWD", "SkipDriftCars", true,
                "装了漂移件（焊接差速器 / DIY 加长转向节）的车整台跳过，不碰驱动形式");
            LaunchBoost = Config.Bind("AWD", "LaunchBoost", false, "开四驱时同时打开 ai_launchBoost（AI 弹射起步用的那个开关）");
            AwdTorqueSplit = Config.Bind("AWD", "AwdTorqueSplit", -1, "awdTorqueSplit：-1 = 不动，0 = false，1 = true");
            BiasedTorque = Config.Bind("AWD", "BiasedTorque", -1f, "biasedWheelTorque（0-100，越大越偏后驱）：-1 = 不动。原厂 90");
            OverwriteGas = Config.Bind("AWD", "OverwriteGas", false, "强制全油门（RCC overwriteGas）");
            RepairOnly = Config.Bind("AWD", "RepairOnly", false, "修复模式：每帧压回 AWD，但不改扭矩偏置（菜单 7 用，专治被改成后驱的 GTR）");
            RepairMode = RepairOnly.Value;
            Harmony.CreateAndPatchAll(typeof(CarPatch), Guid);
            Harmony.CreateAndPatchAll(typeof(RccFixedPatch), Guid);   // 物理步进前压 AWD/bias
            L.LogInfo("Super Boost AWD 2.9.6 loaded (sleeper mode: off=" + OffForcesRwd.Value
                + ", hybrid>" + HybridAboveKmh.Value.ToString("F0") + "km/h"
                + ", rwd locks: " + (RwdLockedCars.Value ?? "") + ")");
        }

        static bool IsPlayerCar(CarLocalCustom car)
        {
            try
            {
                var gc = GodConstant.Instance;
                var pc = gc != null ? gc.playerCar : null;
                if (pc == null) return false;
                try { if (pc.carLocal == car) return true; } catch { }
                try { if (pc.gameObject == car.gameObject) return true; } catch { }
            }
            catch { }
            return false;
        }

        static string KeyOf(CarLocalCustom car)
        {
            string key = "";
            try { key = car.carName ?? ""; } catch { }
            if (string.IsNullOrEmpty(key))
                key = car.gameObject != null ? (car.gameObject.name ?? "") : "";
            return key.Replace("(Clone)", "").Trim();
        }

        /// <summary>清掉记录：下次接触车辆时重新捕获（菜单 6 号改回后驱后调用）</summary>
        public static void ForgetAll()
        {
            try
            {
                _orig.Clear();
                _last.Clear();
                _logs = 0;
                if (L != null) L.LogInfo("[awd] origin cache cleared (re-capture next tick)");
            }
            catch { }
        }

        /// <summary>把这台车加进"后驱锁"名单（菜单 6 号调用，存 cfg，重启有效）</summary>
        public static void LockRwd(string key)
        {
            try
            {
                if (string.IsNullOrEmpty(key)) return;
                string cur = RwdLockedCars != null ? (RwdLockedCars.Value ?? "") : "";
                var parts = new System.Collections.Generic.List<string>(cur.Split(','));
                for (int i = 0; i < parts.Count; i++) parts[i] = parts[i].Trim();
                bool found = false;
                for (int i = 0; i < parts.Count; i++) if (parts[i] == key) found = true;
                if (!found)
                {
                    if (cur.Trim().Length > 0) cur += ",";
                    cur += key;
                    RwdLockedCars.Value = cur;
                }
                if (L != null) L.LogInfo("[awd] rwd lock list: " + cur);
            }
            catch { }
        }

        /// <summary>把这台车从"后驱锁"名单里去掉（菜单 7 号调用）</summary>
        public static void UnlockRwd(string key)
        {
            try
            {
                if (string.IsNullOrEmpty(key)) return;
                string cur = RwdLockedCars != null ? (RwdLockedCars.Value ?? "") : "";
                if (cur.Trim().Length == 0) return;
                var keep = new System.Collections.Generic.List<string>();
                foreach (var p in cur.Split(','))
                {
                    string s = p.Trim();
                    if (s.Length > 0 && s != key) keep.Add(s);
                }
                string next = string.Join(",", keep.ToArray());
                RwdLockedCars.Value = next;
                if (L != null) L.LogInfo("[awd] rwd lock list: " + next);
            }
            catch { }
        }

        /// <summary>菜单 7 调用：开/关修复模式（只压 AWD，不动扭矩偏置）</summary>
        public static void SetRepairMode(bool on)
        {
            RepairMode = on;
            try { if (RepairOnly != null) RepairOnly.Value = on; } catch { }
            if (L != null) L.LogInfo("[awd] repair mode = " + on);
        }

        static bool InLockList(string key)
        {
            try
            {
                string cur = RwdLockedCars != null ? (RwdLockedCars.Value ?? "") : "";
                if (cur.Length == 0) return false;
                var parts = cur.Split(',');
                for (int i = 0; i < parts.Length; i++)
                    if (parts[i].Trim() == key) return true;
            }
            catch { }
            return false;
        }

        static void Capture(string key, CarData data, RCC_CarControllerV3 rcc)
        {
            if (_orig.ContainsKey(key)) return;
            var o = new Orig();
            try { o.drive = data.drivetrain; } catch { }
            try { o.choice = rcc._wheelTypeChoise; } catch { }
            try { o.original = rcc._wheelTypeOriginal; } catch { }
            try { o.launchBoost = rcc.ai_launchBoost; } catch { }
            try { o.awdSplit = rcc.awdTorqueSplit; } catch { }
            try { o.biased = rcc.biasedWheelTorque; } catch { }
            _orig[key] = o;
            if (_logs++ < 20)
                L.LogInfo("[awd] captured stock for " + key + ": " + o.drive + " / " + o.original
                    + " lb=" + o.launchBoost + " split=" + o.awdSplit + " bias=" + o.biased.ToString("F2"));
        }

        static void ApplyAwd(string key, CarData data, RCC_CarControllerV3 rcc)
        {
            try { if (SetDataDrivetrain.Value) data.drivetrain = CarData.Drivetrain.AWD; } catch { }
            try { rcc._wheelTypeChoise = RCC_CarControllerV3.WheelType.AWD; } catch { }
            try { rcc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.AWD; } catch { }

            // 弹射：AI 车用同一个开关起步，玩家车开这个就是"火箭"
            try { if (LaunchBoost.Value) rcc.ai_launchBoost = true; } catch { }
            // 前轴扭矩占比（0-100，越大越偏后驱）
            try
            {
                float bt = BiasedTorque != null ? BiasedTorque.Value : -1f;
                if (bt >= 0f) rcc.biasedWheelTorque = bt;
            }
            catch { }
            try { if (OverwriteGas.Value) rcc.overwriteGas = true; } catch { }

            // 扭矩分配：-1 不动 / 0 关 / 1 开
            try
            {
                int s = AwdTorqueSplit.Value;
                if (s == 0) rcc.awdTorqueSplit = false;
                else if (s == 1) rcc.awdTorqueSplit = true;
            }
            catch { }
        }

        /// <summary>只切四驱，不加扭矩/重量（混合模式高速段用）</summary>
        static void ApplyAwdPlain(CarData data, RCC_CarControllerV3 rcc)
        {
            try { if (SetDataDrivetrain.Value) data.drivetrain = CarData.Drivetrain.AWD; } catch { }
            try { rcc._wheelTypeChoise = RCC_CarControllerV3.WheelType.AWD; } catch { }
            try { rcc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.AWD; } catch { }
        }

        /// <summary>强制后驱：物理读的是 CarData.drivetrain，必须一起写，只改轮组没用</summary>
        static void ApplyRwdNoSave(CarData data, RCC_CarControllerV3 rcc)
        {
            try { if (RwdWritesData.Value && data != null) data.drivetrain = CarData.Drivetrain.RWD; } catch { }
            try { rcc._wheelTypeChoise = RCC_CarControllerV3.WheelType.RWD; } catch { }
            try { rcc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.RWD; } catch { }
        }

        static readonly HashSet<string> _driftProbed = new HashSet<string>();

        /// <summary>焊接差速器(>=3) / DIY 加长转向节(>=2) 视为漂移车，整台跳过</summary>
        static bool HasDriftParts(CarData data, string key)
        {
            if (data == null) return false;
            int diff = -1, knuckle = -1;
            try { diff = data.DifferentialLevel; } catch { }
            try { knuckle = data.SteeringKnuckleLevel; } catch { }
            string tag = key + "|" + diff + "|" + knuckle;
            if (_driftProbed.Count < 40 && _driftProbed.Add(tag))
                L?.LogInfo("[awd] probe " + tag);
            return diff >= 3 || knuckle >= 2;
        }

        /// <summary>后驱锁：游戏每帧会把轮组写回 BIASED/AWD，这里每帧压回 RWD</summary>
        static void ApplyRwd(CarData data, RCC_CarControllerV3 rcc)
        {
            try { if (RwdWritesData.Value) data.drivetrain = CarData.Drivetrain.RWD; } catch { }
            try { rcc._wheelTypeChoise = RCC_CarControllerV3.WheelType.RWD; } catch { }
            try { rcc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.RWD; } catch { }
        }

        /// <summary>当前状态是否已被游戏改写、偏离捕获的原厂值</summary>
        static bool Drifted(string key, CarData data, RCC_CarControllerV3 rcc)
        {
            Orig o;
            if (!_orig.TryGetValue(key, out o)) return false;
            try { if (data != null && data.drivetrain != o.drive) return true; } catch { }
            try { if (rcc._wheelTypeChoise != o.choice) return true; } catch { }
            try { if (rcc._wheelTypeOriginal != o.original) return true; } catch { }
            return false;
        }

        static void Restore(string key, CarData data, RCC_CarControllerV3 rcc)
        {
            Orig o;
            if (_orig.TryGetValue(key, out o))
            {
                try { data.drivetrain = o.drive; } catch { }
                try { rcc._wheelTypeChoise = o.choice; } catch { }
                try { rcc._wheelTypeOriginal = o.original; } catch { }
                try { rcc.ai_launchBoost = o.launchBoost; } catch { }
                try { rcc.awdTorqueSplit = o.awdSplit; } catch { }
                if (o.biased > 0f) { try { rcc.biasedWheelTorque = o.biased; } catch { } }
                if (_logs++ < 40)
                    L.LogInfo("[awd] restored stock for " + key + ": " + o.drive);
            }
            else
            {
                // 没记录过（插件后装）：按 data.drivetrain 复原
                var w = RCC_CarControllerV3.WheelType.RWD;
                try { if (data.drivetrain == CarData.Drivetrain.AWD) w = RCC_CarControllerV3.WheelType.AWD; } catch { }
                try { rcc._wheelTypeChoise = w; } catch { }
                try { rcc._wheelTypeOriginal = w; } catch { }
            }
        }

        [HarmonyPatch(typeof(RCC_CarControllerV3), "FixedUpdate")]
        internal static class RccFixedPatch
        {
            /// <summary>
            /// 物理步进之前压一遍：RCC 在自己的 FixedUpdate 里读取 _wheelTypeChoise
            /// 和 biasedWheelTorque 来分配扭矩，所以必须写成 Prefix（前置）。
            /// 写成 Postfix 没用——那时力已经施加完了，随后的 Update 还会把值改回 90。
            /// </summary>
            static void Prefix(RCC_CarControllerV3 __instance)
            {
                try
                {
                    if (__instance == null) return;
                    if (!Enabled.Value) return;
                    if (_playerRcc == null || __instance != _playerRcc) return;
                    if (SkipDriftCars.Value && HasDriftParts(_playerData, _playerKey)) return;

                    __instance._wheelTypeChoise = RCC_CarControllerV3.WheelType.AWD;
                    __instance._wheelTypeOriginal = RCC_CarControllerV3.WheelType.AWD;

                    float bt = BiasedTorque != null ? BiasedTorque.Value : -1f;
                    if (bt >= 0f) __instance.biasedWheelTorque = bt;

                    int s = AwdTorqueSplit.Value;
                    if (s == 0) __instance.awdTorqueSplit = false;
                    else if (s == 1) __instance.awdTorqueSplit = true;

                    // 诊断：每 2 秒打一次，证明写到物理这一步的值是多少
                    if (DebugLog.Value && Time.unscaledTime >= _nextFx)
                    {
                        _nextFx = Time.unscaledTime + 2f;
                        L.LogInfo("[awd] fx wheels=" + __instance._wheelTypeChoise
                            + " bias=" + __instance.biasedWheelTorque.ToString("F2")
                            + " split=" + __instance.awdTorqueSplit
                            + " kmh=" + __instance.speed.ToString("F0"));
                    }
                }
                catch { }
            }
        }

        [HarmonyPatch(typeof(CarLocalCustom), "LateUpdate")]
        internal static class CarPatch
        {
            static void Postfix(CarLocalCustom __instance)
            {
                try
                {
                    if (__instance == null) return;
                    if (!IsPlayerCar(__instance)) return;

                    string key = KeyOf(__instance);
                    if (string.IsNullOrEmpty(key)) return;

                    CarData data = null;
                    try { data = __instance.carData; } catch { }
                    if (data == null) return;
                    var rcc = data.rcc;
                    if (rcc == null) return;

                    _playerRcc = rcc;
                    _playerData = data;
                    _playerKey = key;

                    bool want = Enabled.Value;

                    // 每秒打印一次"进函数时"的真实状态：如果 choice 一直在 AWD，
                    // 说明写入生效；如果每帧又变回 RWD，说明游戏把它覆盖了。
                    if (DebugLog.Value && Time.unscaledTime >= _nextDbg)
                    {
                        _nextDbg = Time.unscaledTime + 1f;
                        string ds = "?", ws = "?";
                        float kmh = -1f;
                        try { ds = data.drivetrain.ToString(); } catch { }
                        try { ws = rcc._wheelTypeChoise.ToString() + "/" + rcc._wheelTypeOriginal.ToString(); } catch { }
                        try { kmh = rcc.speed; } catch { }
                        string extra = "";
                        try { extra = " lb=" + rcc.ai_launchBoost + " split=" + rcc.awdTorqueSplit + " bias=" + rcc.biasedWheelTorque.ToString("F2") + " tq=" + rcc.engineTorqueMax.ToString("0"); } catch { }
                        L.LogInfo("[awd] dbg " + key + " enabled=" + want + " data=" + ds + " wheels=" + ws + extra + " kmh=" + kmh.ToString("F0"));
                    }

                    // 第一次接触这台车之前先记下原厂状态
                    Capture(key, data, rcc);

                    // 漂移车整台跳过：改装件会把驱动形式算回去，硬掰只会打架
                    if (SkipDriftCars.Value && HasDriftParts(data, key)) return;

                    bool last;
                    bool had = _last.TryGetValue(key, out last);
                    _last[key] = want;

                    if (want)
                    {
                        if (RepairMode) ApplyAwdPlain(data, rcc); else ApplyAwd(key, data, rcc);     // 每帧 → 火箭
                    }
                    else if (OffForcesRwd.Value)
                    {
                        // 卧铺模式：关着也每帧压成后驱，但只动轮组、不写 CarData（不进存档）
                        ApplyRwdNoSave(data, rcc);
                    }
                    else
                    {
                        // 关掉时始终停在原厂状态：从开→关立刻恢复，之后每 0.5s 查一次，
                        // 被游戏改写就再恢复（原厂四驱的车回到原厂四驱，原厂后驱的车回到后驱）
                        if (!RepairMode && (!had || last)) Restore(key, data, rcc);
                        else if (Time.unscaledTime >= _nextDrift)
                        {
                            _nextDrift = Time.unscaledTime + 0.5f;
                            if (Drifted(key, data, rcc)) Restore(key, data, rcc);
                        }
                        if (InLockList(key))
                        {
                            // 混合：超过阈值切四驱（保住高速推力），以下锁后驱（能甩尾）
                            float kmh = -1f;
                            try { kmh = rcc.speed; } catch { }
                            float th = HybridAboveKmh != null ? HybridAboveKmh.Value : 0f;
                            if (th > 1f && kmh >= th) ApplyAwdPlain(data, rcc);
                            else ApplyRwd(data, rcc);
                        }
                    }
                }
                catch { }
            }
        }
    }
}
