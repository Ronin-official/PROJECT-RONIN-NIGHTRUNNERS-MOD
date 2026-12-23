using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PlanetJem.Customization;

namespace Ronin.CarSpecCalibrate;

/// <summary>
/// Night-Runners 3.3.12 custom-car stock-HP calibration + tuning growth (v2).
///
/// 原厂状态（未改装）：车 HP = 现实原厂马力表（[Spec]）。
/// 改装状态：HP 按 [MaxHP]（每车满改上限，按发动机潜力分档、≤MaxTunedCap=2000）与
///           改装进度 f∈[0,1] 插值：target = stock + (max - stock) * f。
///           f 由引擎内部件等级（FuelType/AirFilter/ExhManifold/Intake/SparkPlug/
///           FuelSystem/EngineBlock/Camshaft/Head/Pistons/ECU/Radiator/OilCooling/
///           Intercooler 等 Level 字段）+ 强制进气（inductionType / TurboLevel /
///           SuperChargeLevel / ForcedInductionOutput_MAX）加权算出；不依赖游戏原生
///           rawHP 的涨幅（F131 涡轮 raw 会反降）。
/// 换机头：沿用 v1 判定，不套原车表；默认按新引擎自身 StockHorsepower → MaxHorsepower
///         的潜力曲线增长（可切 Max / Computed / 关闭 SwappedEngineTuning）。
/// 实现上在 CarData.setCar_power 完成后按 target/rawHP 比例缩放扭矩曲线与功率字段，并由
/// CarLocalCustom.Update / CarData.Update 持续纠正框架 Perf sync（powerScale 1.07x）
/// 等外部覆盖；同时还原 UI 的 CAR_UI_STATS.power_hp/tq。v2 不再改 carHPlow（v1 实测
/// 它会被游戏每帧重置，越改越乱）。
/// </summary>
[BepInPlugin(Guid, "Ronin Car Spec Calibrate", Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "ronin.carspeccalibrate";
    public const string Version = "2.2.0";

    internal static ManualLogSource L;

    // [General]
    internal static ConfigEntry<bool> Enabled;
    internal static ConfigEntry<bool> DebugLog;
    internal static ConfigEntry<string> OwnedCarsJson;
    internal static ConfigEntry<int> MinRawHp;
    internal static ConfigEntry<int> RecalibrateCooldownMs;
    internal static ConfigEntry<string> ExcludedCars;

    // [EngineSwap]
    internal static ConfigEntry<string> SwapDetection;
    internal static ConfigEntry<string> SwappedPowerSource;

    // [Apply]
    internal static ConfigEntry<bool> ScaleTorqueCurve;
    internal static ConfigEntry<bool> ScaleStaticTorque;
    internal static ConfigEntry<bool> ScaleOgTorque;
    internal static ConfigEntry<bool> ScaleRccEngineTorqueMax;
    internal static ConfigEntry<float> MinRatio;
    internal static ConfigEntry<float> MaxRatio;

    // [Tuning]
    internal static ConfigEntry<bool> EnableTuning;
    internal static ConfigEntry<bool> UsePartLevels;
    internal static ConfigEntry<bool> RefreshPartsBeforeTuning;
    internal static ConfigEntry<int> MaxTunedCap;
    internal static ConfigEntry<int> PartLevelMin;
    internal static ConfigEntry<int> PartLevelMax;
    internal static ConfigEntry<int> IndLevelMin;
    internal static ConfigEntry<int> IndLevelMax;
    internal static ConfigEntry<float> FuelTypeWeight;
    internal static ConfigEntry<float> InductionWeight;
    internal static ConfigEntry<float> InductionFullRef;
    internal static ConfigEntry<float> TurboIndBase;
    internal static ConfigEntry<float> TurboIndMax;
    internal static ConfigEntry<float> SuperchargeIndBase;
    internal static ConfigEntry<float> SuperchargeIndMax;
    internal static ConfigEntry<float> TurboTwinIndBase;
    internal static ConfigEntry<float> TurboTwinIndMax;
    internal static ConfigEntry<bool> UseRawHpAssist;
    internal static ConfigEntry<float> RawHpAssistWeight;
    internal static ConfigEntry<bool> SwappedEngineTuning;
    internal static ConfigEntry<float> SwappedFallbackMaxMult;
    internal static ConfigEntry<string> TierWeights;

    // [UI]
    internal static ConfigEntry<bool> PatchUIStats;
    internal static ConfigEntry<bool> MatchDrivingSaveID;
    internal static ConfigEntry<bool> PatchPowerGetter;
    internal static ConfigEntry<bool> PatchTorqueGetter;

    // [Diagnostics]
    internal static ConfigEntry<bool> LogEnforceFix;

    /// <summary>carId → stock HP config entry (0 = this car is not calibrated).</summary>
    internal static readonly Dictionary<string, ConfigEntry<int>> SpecEntries = new Dictionary<string, ConfigEntry<int>>(StringComparer.OrdinalIgnoreCase);
    internal static readonly Dictionary<string, ConfigEntry<int>> MaxHpEntries = new Dictionary<string, ConfigEntry<int>>(StringComparer.OrdinalIgnoreCase);
    internal static readonly Dictionary<string, ConfigEntry<string>> TierEntries = new Dictionary<string, ConfigEntry<string>>(StringComparer.OrdinalIgnoreCase);

    internal static ConfigEntry<string> WeightTable;
    static Dictionary<string, int> _weightMap;
    static string _weightRaw;
    internal static ConfigEntry<string> TorqueTable;
    static Dictionary<string, float> _torqueMap;
    static string _torqueRaw;
    static readonly HashSet<string> ExcludedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static string _excludedRaw;
    static Dictionary<string, float> _tierWeights;
    static string _tierWeightsRaw;

    // id, stock HP (现实原厂), max HP (满改上限), tier (JP/FR/DE/IT)
    static readonly (string id, int stock, int max, string tier)[] DefaultTable =
    {
        ("brz_zn6", 200, 1250, "JP"),
        ("cls63_amg", 585, 1200, "DE"),
        ("countach78", 375, 1000, "IT"),
        ("eb110", 610, 1350, "FR"),
        ("f50gt", 750, 1800, "IT"),
        ("ferrari_348_tb", 300, 850, "IT"),
        ("ferrari_512_tr", 428, 1150, "IT"),
        ("ferrari_f355_berlinetta", 380, 950, "IT"),
        ("ferrari_testarossa_madlane", 425, 1050, "IT"),
        ("gr86_pandem", 235, 1300, "JP"),
        ("gr86_varis_arising", 368, 1450, "JP"),
        ("huayra", 730, 1550, "IT"),
        ("mercedes_560_sec_koenig", 460, 1050, "DE"),
        ("murci_lb", 640, 1400, "IT"),
        ("murci_lp640", 640, 1400, "IT"),
        ("porsche_911_993_rwb", 700, 1250, "DE"),
        ("porsche_9912_gt3rs", 520, 1250, "DE"),
        ("porsche_9912_gt3rs2", 520, 1250, "DE"),
        ("porsche_918_webber", 887, 1500, "DE"),
        ("r35_n24", 600, 1800, "JP"),
        ("r35_nismo_varis", 480, 1700, "JP"),
        ("r390gt1", 550, 1600, "JP"),
        ("s2000_voltex", 240, 1400, "JP"),
        ("aventador_lp700", 700, 1400, "IT"),
        ("aventador_lb14", 850, 1650, "IT"),
        ("aventador_lb11", 850, 1650, "IT"),
        ("r35_lb17", 600, 2000, "JP"),
    };

    internal static bool IsExcluded(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return false;
        try
        {
            string raw = ExcludedCars != null ? (ExcludedCars.Value ?? "") : "";
            if (!ReferenceEquals(raw, _excludedRaw) && !string.Equals(raw, _excludedRaw, StringComparison.Ordinal))
            {
                _excludedRaw = raw;
                ExcludedSet.Clear();
                foreach (var p in raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string s = p.Trim();
                    if (s.Length > 0 && !s.StartsWith("#")) ExcludedSet.Add(s);
                }
            }
            return ExcludedSet.Contains(carId);
        }
        catch { return false; }
    }

    internal static int GetWeight(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return 0;
        try
        {
            string raw = WeightTable != null ? (WeightTable.Value ?? "") : "";
            if (!string.Equals(raw, _weightRaw, StringComparison.Ordinal) || _weightMap == null)
            {
                _weightRaw = raw;
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = p.Split('=');
                    if (kv.Length != 2) continue;
                    int w;
                    if (int.TryParse(kv[1].Trim(), out w) && w > 0) map[kv[0].Trim()] = w;
                }
                _weightMap = map;
            }
            int v;
            return _weightMap.TryGetValue(carId, out v) ? v : 0;
        }
        catch { return 0; }
    }

    internal static float GetStockTorque(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return 0f;
        if (IsExcluded(carId)) return 0f;
        try
        {
            string raw = TorqueTable != null ? (TorqueTable.Value ?? "") : "";
            if (!string.Equals(raw, _torqueRaw, StringComparison.Ordinal) || _torqueMap == null)
            {
                _torqueRaw = raw;
                var map = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = p.Split('=');
                    if (kv.Length != 2) continue;
                    float tq;
                    if (float.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tq) && tq > 0f)
                        map[kv[0].Trim()] = tq;
                }
                _torqueMap = map;
            }
            float v;
            return _torqueMap.TryGetValue(carId, out v) ? v : 0f;
        }
        catch { return 0f; }
    }

    internal static int GetStockHp(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return 0;
        if (IsExcluded(carId)) return 0;
        ConfigEntry<int> e;
        if (!SpecEntries.TryGetValue(carId, out e) || e == null) return 0;
        try { return e.Value; } catch { return 0; }
    }

    internal static int GetMaxHp(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return 0;
        if (IsExcluded(carId)) return 0;
        ConfigEntry<int> e;
        if (!MaxHpEntries.TryGetValue(carId, out e) || e == null) return 0;
        try { return e.Value; } catch { return 0; }
    }

    internal static string GetTier(string carId)
    {
        if (string.IsNullOrEmpty(carId)) return "";
        ConfigEntry<string> e;
        if (!TierEntries.TryGetValue(carId, out e) || e == null) return "";
        try { return (e.Value ?? "").Trim().ToUpperInvariant(); } catch { return ""; }
    }

    internal static float GetTierWeight(string tier)
    {
        if (string.IsNullOrEmpty(tier)) return 1f;
        try
        {
            string raw = TierWeights != null ? (TierWeights.Value ?? "") : "";
            if (!string.Equals(raw, _tierWeightsRaw, StringComparison.Ordinal) || _tierWeights == null)
            {
                _tierWeightsRaw = raw;
                var map = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = p.Split('=');
                    if (kv.Length != 2) continue;
                    float w;
                    if (float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w) && w >= 0f)
                        map[kv[0].Trim()] = w;
                }
                _tierWeights = map;
            }
            float v;
            return _tierWeights.TryGetValue(tier, out v) ? v : 1f;
        }
        catch { return 1f; }
    }

    public override void Load()
    {
        L = Log;
        try
        {
            Enabled = Config.Bind("General", "Enabled", true,
                "总开关。false = 不安装任何 Harmony 补丁（重启生效）。");
            DebugLog = Config.Bind("General", "DebugLog", false,
                "true = 输出额外诊断（引擎定义/扭矩/RCC 字段等）。");
            OwnedCarsJson = Config.Bind("General", "OwnedCarsJson", "",
                "saveID→carId 映射文件路径；留空自动取 <游戏根目录>\\azx777-mods\\CustomCars\\owned_custom_cars.json。");
            MinRawHp = Config.Bind("General", "MinRawHp", 30,
                "游戏算出的 raw carHP 低于此值时认为引擎尚未初始化，跳过并稍后重试。");
            RecalibrateCooldownMs = Config.Bind("General", "RecalibrateCooldownMs", 250,
                "主动触发 setCar_power 重算的最小间隔（毫秒），避免异常时死循环。");
            ExcludedCars = Config.Bind("General", "ExcludedCars", "mercedes_190e_evo2",
                "不参与标定的车（逗号/分号分隔 carId）。默认排除 猫哥特调 190E（mercedes_190e_evo2），保留其原厂特调/物理；日志会打印 skipped/excluded。要重新纳入：清空此项并把车加进 [Spec]/[MaxHP]。");

            WeightTable = Config.Bind("Spec", "WeightTable", "aventador_lp700=1575", "UI 车重 (kg) 覆盖表: carId=kg，分号分隔；缺省=不覆盖。");
            TorqueTable = Config.Bind("Spec", "TorqueTable", "", "原厂峰值扭矩 (Nm) 覆盖表: carId=Nm，分号分隔；有值则按 HP 比例给扭矩目标并覆盖扭矩曲线/静态扭矩/ogTQ。");
            SwapDetection = Config.Bind("EngineSwap", "SwapDetection", "Auto",
                "换机头判定：Auto（HasAlreadySwapped 或 engineType!=原厂引擎 任一为真）/ OracleOnly（只信 EngineSwapBrowse.HasAlreadySwapped，失败才退回类型比较）/ TypeOnly（只比较 engineType 与 carOrigin_engines[0]）。");
            SwappedPowerSource = Config.Bind("EngineSwap", "SwappedPowerSource", "Stock",
                "换机头后马力来源：Stock = 换上引擎的 EngineDefinition.StockHorsepower（默认，引擎原厂标定）；Max = EngineDefinition.MaxHorsepower / maxPower_HP；Computed = 游戏按新引擎+当前零件算出的马力（只去掉框架 powerScale）。");

            ScaleTorqueCurve = Config.Bind("Apply", "ScaleTorqueCurve", true,
                "按目标/原始 HP 比例缩放 CarEngine.engineTqCurve（动力曲线，最影响驾驶手感），使物理与 UI 一致。");
            ScaleStaticTorque = Config.Bind("Apply", "ScaleStaticTorque", true,
                "按同一比例缩放 CarData.engineCustomizationStaticTorque（框架 Perf 日志里的 Torque，很可能直接驱动物理扭矩）。");
            ScaleOgTorque = Config.Bind("Apply", "ScaleOgTorque", false,
                "按同一比例缩放 CarData.ogEngineTQ。默认 false（还原为引擎规格峰值扭矩 maxPower_engineTQ；如发现物理没跟着变可试 true）。");
            ScaleRccEngineTorqueMax = Config.Bind("Apply", "ScaleRccEngineTorqueMax", false,
                "同时乘 rcc.engineTorqueMax（直接驱动力；默认关，若发现物理几乎没变可试 true）。");
            MinRatio = Config.Bind("Apply", "MinRatio", 0.1f,
                "目标/原始 HP 比例下限（防止引擎未就绪导致异常缩放）。");
            MaxRatio = Config.Bind("Apply", "MaxRatio", 10f,
                "目标/原始 HP 比例上限。");

            PatchUIStats = Config.Bind("UI", "PatchUIStats", true,
                "在 customization_storageUI.updateCarSpec 之后把 CAR_UI_STATS.power_hp/tq 改成标定值（车库/商店卡片显示）。");
            MatchDrivingSaveID = Config.Bind("UI", "MatchDrivingSaveID", true,
                "只在 GodConstant.player_currentDrivingCarSaveID 与标定车一致时改 UI 数值（降低误改商店/经销商预览车的风险）。");
            PatchPowerGetter = Config.Bind("UI", "PatchPowerGetter", true,
                "在 CarData.getCar_engineGetPowerOutput 返回后把标定车的 HP 改成标定值（只对 overWritePart=null 且非购物车预览、且不在 setCar_power 内部调用时生效；若零件预览/换引擎界面数值异常可设 false）。");
            PatchTorqueGetter = Config.Bind("UI", "PatchTorqueGetter", true,
                "在 CarData.getCar_TQ 返回后把标定车的扭矩改成标定值（只在传入 carHP≈标定 HP 且不在 setCar_power 内部时生效）。");

            LogEnforceFix = Config.Bind("Diagnostics", "LogEnforceFix", true,
                "框架 Perf sync / 其它插件覆盖我们的数值后，每次恢复打印日志（限频）。");

            EnableTuning = Config.Bind("Tuning", "EnableTuning", true,
                "改装成长总开关。true = 按零件等级+强制进气把 HP 从原厂值往满改上限推；false = 忽略改装，始终现实原厂值（v1 行为）。");
            UsePartLevels = Config.Bind("Tuning", "UsePartLevels", true,
                "true = 用 CarData 的引擎零件等级（FuelType/AirFilter/ExhManifold/Intake/SparkPlug/FuelSystem/EngineBlock/Camshaft/Head/Pistons/ECU/Radiator/OilCooling/Intercooler/Rotary*）+ 强制进气算 f；false = 只用游戏 rawHP 相对引擎 StockHorsepower→MaxHorsepower 的比例算 f（F131 涡轮 raw 会反降，慎用）。");
            RefreshPartsBeforeTuning = Config.Bind("Tuning", "RefreshPartsBeforeTuning", false,
                "实验：在算 f 前调一次 carData.getCar_engineGetParts(null,false) 以刷新 *Level 字段。若日志 levels 全是 0/1 但 rawHP 明显高于引擎原厂，设 true 再试。");
            MaxTunedCap = Config.Bind("Tuning", "MaxTunedCap", 2000,
                "任何车（含换机头）最终 HP 的硬上限，默认 1800。");
            // v2.1: real v2 logs show engine-part *Level fields are 0..3 (0=stock/not installed,
            // 1/2/3 = upgrade tiers; full tune = 3 on every part except FuelType which stays 0).
            PartLevelMin = Config.Bind("Tuning", "PartLevelMin", 0,
                "v2.1：视为“原厂/无改装”的引擎内部件等级（≤ 此等级 = 0 进度）。实测等级 0..3：0=原厂/未装，1/2/3=升级档。");
            PartLevelMax = Config.Bind("Tuning", "PartLevelMax", 3,
                "v2.1：视为“满级”的引擎内部件等级（≥ 此等级 = 1.0 进度）。实测满改件=3（FuelType 恒 0，已默认不计权重）。");
            IndLevelMin = Config.Bind("Tuning", "IndLevelMin", 1,
                "v2.1：涡轮/机增等级（TurboLevel/SuperChargeLevel）里视为“原厂”的值。实测原厂涡轮车 TurboLevel=1（0 也当原厂）；升级到 2/3。");
            IndLevelMax = Config.Bind("Tuning", "IndLevelMax", 3,
                "v2.1：涡轮/机增等级里视为“满级”的值（实测 3）。");
            FuelTypeWeight = Config.Bind("Tuning", "FuelTypeWeight", 0.0f,
                "FuelTypeLevel 的权重。实测所有车满改时 FuelType 仍为 0（非可升级件），所以默认 0=不计入分母/进度，保证满改能到 max；若你的车能升 FuelType 可设 0.8。");
            InductionWeight = Config.Bind("Tuning", "InductionWeight", 4.0f,
                "强制进气在 f 里的权重（相对引擎内部件权重 1.0）。默认 4.0；F131/R35 分母 = 10.6 + 4.0 = 14.6。");
            InductionFullRef = Config.Bind("Tuning", "InductionFullRef", 250f,
                "ForcedInductionOutput_MAX 达到此值视为涡轮/机增满进度（F131 实测 TL3≈229.5、TL1≈129.8）。");
            TurboIndBase = Config.Bind("Tuning", "TurboIndBase", 0.35f,
                "v2.1 单涡轮（TURBO）进度下限：装了就至少按此值计入 f（p=0 时）。");
            TurboIndMax = Config.Bind("Tuning", "TurboIndMax", 0.55f,
                "v2.1 单涡轮进度上限（涡轮等级/FI 值满时）。默认 0.55。");
            SuperchargeIndBase = Config.Bind("Tuning", "SuperchargeIndBase", 0.68f,
                "v2.1 机械增压（SUPERCHARGE）进度下限：介于单涡轮上限 0.55 与双涡轮 1.0 之间。");
            SuperchargeIndMax = Config.Bind("Tuning", "SuperchargeIndMax", 0.85f,
                "v2.1 机械增压进度上限（满级时）。");
            TurboTwinIndBase = Config.Bind("Tuning", "TurboTwinIndBase", 1.0f,
                "v2.1 双涡轮（TURBO_TWIN）进度下限：默认 1.0 = 只要装上双涡轮就按满感应进度计入，保证满改+TWIN 能顶到该车 max（FI 写 TURBO_TWIN 后原生 TurboLevel/FIMax 可能不可靠）。");
            TurboTwinIndMax = Config.Bind("Tuning", "TurboTwinIndMax", 1.0f,
                "v2.1 双涡轮进度上限（默认 1.0）。");
            UseRawHpAssist = Config.Bind("Tuning", "UseRawHpAssist", false,
                "实验：用 rawHP 相对引擎 StockHorsepower→MaxHorsepower 的涨幅辅助抬 f（取 f=max(f, rawF*RawHpAssistWeight)）。默认关；F131 涡轮 raw 反降，所以默认不靠它。");
            RawHpAssistWeight = Config.Bind("Tuning", "RawHpAssistWeight", 0.6f,
                "UseRawHpAssist=true 时 rawF 的权重。");
            SwappedEngineTuning = Config.Bind("Tuning", "SwappedEngineTuning", true,
                "换机头后是否也让新引擎按自身潜力成长：true = 新引擎 StockHorsepower + (MaxHorsepower-StockHorsepower)*f（不套原车表，并 clamp MaxTunedCap）；false = 换机头固定新引擎 StockHorsepower（v1 行为）。");
            SwappedFallbackMaxMult = Config.Bind("Tuning", "SwappedFallbackMaxMult", 1.6f,
                "换上的引擎读不到有效 MaxHorsepower/stockHP 时，用 StockHorsepower×此倍率作为其上限。");
            TierWeights = Config.Bind("Tuning", "TierWeights", "JP=1.0,FR=1.0,DE=1.0,IT=1.0",
                "按 [Tier] 分档的成长倍率（f × 该档权重，clamp 0..1）；默认 1.0。潜力差异主要写在 [MaxHP] 表（日系>法系>德系；意系单列）。");

            foreach (var (id, stock, max, tier) in DefaultTable)
            {
                var e = Config.Bind("Spec", id, stock, "现实原厂马力 (HP)。0 = 该车不参与标定。");
                SpecEntries[id] = e;
                var m = Config.Bind("MaxHP", id, max, "满改目标上限 (HP)；会 clamp 到 [Tuning] MaxTunedCap=2000。若 < 原厂值按原厂值处理。");
                MaxHpEntries[id] = m;
                var t = Config.Bind("Tier", id, tier, "潜力分档标签：JP/FR/DE/IT（仅用于 [Tuning] TierWeights 与日志展示；上限看 [MaxHP]）。");
                TierEntries[id] = t;
            }

            if (!Enabled.Value)
            {
                L.LogWarning("[spec] disabled by config (Enabled=false); no patches installed.");
                return;
            }

            Calibrator.Init();

            var harmony = new Harmony(Guid);
            int ok = 0, fail = 0;
            PatchMethod(harmony, typeof(CarData), "setCar_power", null, typeof(PowerPatches), nameof(PowerPatches.SetCarPowerPrefix), null, ref ok, ref fail);
            PatchMethod(harmony, typeof(CarData), "setCar_power", null, typeof(PowerPatches), null, nameof(PowerPatches.SetCarPowerPostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(CarLocalCustom), "Update", null, typeof(PowerPatches), nameof(PowerPatches.CarLocalUpdatePostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(CarData), "Update", null, typeof(PowerPatches), nameof(PowerPatches.CarDataUpdatePostfix), ref ok, ref fail);
            if (PatchUIStats.Value)
                PatchPostfix(harmony, typeof(customization_storageUI), "updateCarSpec", new[] { typeof(bool) }, typeof(PowerPatches), nameof(PowerPatches.UpdateCarSpecPostfix), ref ok, ref fail);
            if (PatchPowerGetter.Value)
                PatchPostfix(harmony, typeof(CarData), "getCar_engineGetPowerOutput", null, typeof(PowerPatches), nameof(PowerPatches.PowerOutputPostfix), ref ok, ref fail);
            if (PatchTorqueGetter.Value)
                PatchPostfix(harmony, typeof(CarData), "getCar_TQ", null, typeof(PowerPatches), nameof(PowerPatches.TorquePostfix), ref ok, ref fail);

            L.LogInfo($"[spec] Ronin.CarSpecCalibrate {Version} loaded: patches ok={ok}, failed={fail}.");
            L.LogInfo($"[spec] config: table={SpecEntries.Count}, excluded=[{ExcludedCars.Value}], SwapDetection={SwapDetection.Value}, SwappedPowerSource={SwappedPowerSource.Value}, SwappedTuning={SwappedEngineTuning.Value}, Tuning={EnableTuning.Value}(levels={UsePartLevels.Value}, refreshParts={RefreshPartsBeforeTuning.Value}, partLvl={PartLevelMin.Value}..{PartLevelMax.Value}, indLvl={IndLevelMin.Value}..{IndLevelMax.Value}, fuelTypeW={FuelTypeWeight.Value}, indW={InductionWeight.Value}, indRef={InductionFullRef.Value}, cap={MaxTunedCap.Value}, rawAssist={UseRawHpAssist.Value}), mode: turbo={TurboIndBase.Value}..{TurboIndMax.Value} sc={SuperchargeIndBase.Value}..{SuperchargeIndMax.Value} twin={TurboTwinIndBase.Value}..{TurboTwinIndMax.Value}, ScaleCurve={ScaleTorqueCurve.Value}, ScaleStatTQ={ScaleStaticTorque.Value}, ScaleOgTQ={ScaleOgTorque.Value}, ScaleRccTQ={ScaleRccEngineTorqueMax.Value}, UIStats={PatchUIStats.Value}(matchSaveID={MatchDrivingSaveID.Value}), PowerGetter={PatchPowerGetter.Value}, TorqueGetter={PatchTorqueGetter.Value}, EnforceLog={LogEnforceFix.Value}");
            L.LogInfo($"[spec] maxHP table: " + BuildMaxTableLog());
        }
        catch (Exception e)
        {
            L.LogError("[spec] load failed: " + e);
        }
    }

    static string BuildMaxTableLog()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            foreach (var (id, stock, max, tier) in DefaultTable)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(id).Append('[').Append(tier).Append("]=").Append(GetStockHp(id)).Append("->").Append(GetMaxHp(id));
            }
        }
        catch { }
        return sb.ToString();
    }

    static void PatchMethod(Harmony h, Type type, string methodName, Type[] argTypes, Type patchType, string prefixName, string postfixName, ref int ok, ref int fail)
    {
        MethodBase target = null;
        try { target = argTypes == null ? AccessTools.Method(type, methodName) : AccessTools.Method(type, methodName, argTypes); }
        catch (Exception e) { L.LogError($"[spec] resolve {type.FullName}.{methodName} failed: {e.Message}"); }
        if (target == null)
        {
            fail++;
            L.LogError($"[spec] patch FAILED (not found): {type.FullName}.{methodName}");
            return;
        }
        string sig = Sig(target);
        try
        {
            var prefix = prefixName != null ? new HarmonyMethod(patchType, prefixName) : null;
            var postfix = postfixName != null ? new HarmonyMethod(patchType, postfixName) : null;
            h.Patch(target, prefix: prefix, postfix: postfix);
            var info = Harmony.GetPatchInfo(target);
            int pc = info?.Prefixes != null ? info.Prefixes.Count : 0;
            int qc = info?.Postfixes != null ? info.Postfixes.Count : 0;
            if (pc + qc == 0)
            {
                fail++;
                L.LogError($"[spec] patch FAILED (no Harmony info): {sig}");
                return;
            }
            ok++;
            L.LogInfo($"[spec] patched {sig} [prefixes={pc}, postfixes={qc}]");
        }
        catch (Exception e)
        {
            fail++;
            L.LogError($"[spec] patch FAILED: {sig}: {e.GetType().Name}: {e.Message}");
        }
    }

    static void PatchPostfix(Harmony h, Type type, string methodName, Type[] argTypes, Type patchType, string postfixName, ref int ok, ref int fail)
    {
        PatchMethod(h, type, methodName, argTypes, patchType, null, postfixName, ref ok, ref fail);
    }

    static string Sig(MethodBase m)
    {
        try
        {
            var ps = m.GetParameters();
            var parts = new string[ps.Length];
            for (int i = 0; i < ps.Length; i++) parts[i] = ps[i].ParameterType.Name + " " + ps[i].Name;
            return $"{m.DeclaringType?.FullName}.{m.Name}({string.Join(", ", parts)})";
        }
        catch { return m.DeclaringType?.FullName + "." + m.Name; }
    }
}
