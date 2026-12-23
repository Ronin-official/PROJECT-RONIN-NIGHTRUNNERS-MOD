using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PlanetJem.Customization;
using UnityEngine;

namespace Ronin.ForcedInductionUnlock;

/// <summary>
/// Night-Runners 3.3.12 强制进气解锁。
///
/// 3.3.12 的 "Conversions" 菜单（ModsShopEdit）里已经有 FORCED INDUCTION TYPE 这一项，
/// 但确认后只走 ShowDemoUnavailableWarn() -> Locale.warn_unavailable_demo ("COMING SOON")。
/// 本插件的核心是在 ModsShopEdit.TryConfirmCurrent 上接管这一项，弹出 4 个选项
/// (NA / 单涡轮 / 双涡轮 / 机械增压)，直接把选择写入 CarData.inductionType，
/// 重算功率并走游戏自己的 saveCarEngine + saveGame 保存。
///
/// 另外还挂钩：
///   - PartsShopCatalog.PassesInductionFilters -> 强制进气相关零件放行
///   - PartsShopCatalog.IsShopPartLocked / GodConstant.isPartLocked -> 强制进气零件不锁
///   - CarParent.removeForcedInductionPartsWhenNA -> 存档 inductionType 非 NA 时不剥离零件
///
/// v1.1：移除了 v1 的 CarEngine.inductionTypes / EngineDefinition.InductionTypes getter hook
/// 及其改写 native List<InductionType> 的逻辑（启动阶段 List.Add 触发 AccessViolation）。
/// 现在不再以任何方式触碰引擎允许列表；UnlockEngineLists 仅作为已废弃配置保留并被忽略。
///
/// v2：补齐 REDUX 的 apply 步骤（engParts_setVarient → getCar_engineGetParts → TurboSuper →
/// setCar_power → debugRefresh_carStats），增加安装前后诊断日志、数字等级兜底，以及
/// CUSTOMIZE 零件收集链路的只读诊断 hook（不修改 native List）。
///
/// v3：选择器按引擎允许列表（EngineDefinition.inductionTypes_）出选项，不支持显示 UNAVAILABLE；
/// getCar_engineGetParts postfix 修复 setCar_power 重置 TurboLevel；商店只放行引擎支持的强制类型；
/// 可选 EmulateTwinTurbo（不支持双涡轮的引擎用 TURBO + 功率倍率模拟，默认关闭）。
///
/// v3.1：引擎不允许 TURBO_TWIN 但允许 TURBO 时（如 F131 [NA,TURBO]），商店重新放行 eng_twinTurbo
/// 实体零件（F131 的实体涡轮套件就是 twinTurbo 4 档），由 ShopAllowTwinPartsForTurboEngine 控制（默认 true）；
/// 选择器仍只允许 NA/SINGLE TURBO，且 eng_supercharger 仍按引擎支持拦截。
///
/// v3.2：新增 AllowAllInductionModes（默认 true）：选择器里 NA / SINGLE TURBO / TWIN TURBO / SUPERCHARGER
/// 全部可选可安装，引擎允许列表仅用于日志/提示；F131 选 TWIN 实际写 TURBO_TWIN、选 SUPERCHARGER 实际写 SUPERCHARGE。
/// 设为 false 可回到 v3.1 的“按允许列表拦截 + EmulateTwinTurbo 模拟”行为。
/// </summary>
[BepInPlugin(Guid, "Ronin Forced Induction Unlock", "3.2.0")]
// AllChassis（nrtune.dll）也接管 ModsShopEdit.TryConfirmCurrent/Tick/ForceClose，同时启用会互相抢菜单。
[BepInIncompatibility("amphisbena.nightrunners.allchassis.advanceddebug")]
[BepInIncompatibility("amphisbena.nightrunners.allchassis")]
public class Plugin : BasePlugin
{
    public const string Guid = "ronin.forcedinductionunlock";
    public const string Version = "3.2.0";

    internal static ManualLogSource L;
    internal static Harmony _h;
    internal static int _ok, _fail;
    internal static float _loadRealtime;
    internal static bool _modsHooksDone;
    internal static ConfigEntry<float> ModsShopHookDelaySec;

    // [General]
    public static ConfigEntry<bool> Enabled;
    public static ConfigEntry<bool> DebugLog;

    // [Induction]
    public static ConfigEntry<bool> UnlockEngineLists;
    public static ConfigEntry<bool> WriteEngineStockInduction;
    public static ConfigEntry<bool> KeepSavedInductionParts;
    public static ConfigEntry<bool> AlwaysKeepForcedInductionParts;
    public static ConfigEntry<bool> EngPartsVariantRefresh;
    public static ConfigEntry<bool> EngineGetPartsRefresh;
    public static ConfigEntry<bool> CallTurboSuper;
    public static ConfigEntry<int> FallbackLevel;
    public static ConfigEntry<bool> FallbackOnSetCarPower;
    public static ConfigEntry<bool> FallbackOnEngineGetParts;
    public static ConfigEntry<float> FallbackForcedInductionModifier;
    public static ConfigEntry<bool> AllowAllInductionModes;
    public static ConfigEntry<bool> EmulateTwinTurbo;
    public static ConfigEntry<float> EmulateTwinMultiplier;
    public static ConfigEntry<bool> ApplyDiagnostics;

    // [ConversionsMenu]
    public static ConfigEntry<bool> TakeOverForcedInductionSlot;
    public static ConfigEntry<bool> InterceptConfirmInTick;
    public static ConfigEntry<bool> FreeInstall;
    public static ConfigEntry<bool> ClearComingSoonWarning;
    public static ConfigEntry<bool> MenuHints;
    public static ConfigEntry<bool> MenuStatsRefresh;

    // [Shop]
    public static ConfigEntry<bool> UnlockForcedInductionShop;
    public static ConfigEntry<bool> WideShopFilter;
    public static ConfigEntry<bool> ShopAllowTwinPartsForTurboEngine;

    public override void Load()
    {
        L = Log;
        try
        {
            Enabled = Config.Bind("General", "Enabled", true,
                "总开关。false = 不安装任何 Harmony 补丁（需要重启游戏生效）。");
            DebugLog = Config.Bind("General", "DebugLog", false,
                "true = 输出更多诊断日志（菜单输入、尝试确认的槽位等）。");

            UnlockEngineLists = Config.Bind("Induction", "UnlockEngineLists", false,
                "【v1.1 已停用/忽略】v1 的引擎 inductionTypes 列表改写会在启动阶段崩溃，v1.1 已彻底移除该 hook；此键仅保留用于兼容旧配置，设 true 也不会生效。");
            WriteEngineStockInduction = Config.Bind("Induction", "WriteEngineStockInduction", false,
                "v2 新键（旧 SyncEngineStockInduction 已忽略）：false = 保持/恢复引擎原厂 stock_inductionType（对齐 REDUX，默认）；true = 写入新模式（AllChassis 做法，v1.1 默认，实测可能让扭矩下降）。");
            KeepSavedInductionParts = Config.Bind("Induction", "KeepSavedInductionParts", true,
                "读档时若存档 inductionType 不是 NA，则不执行 removeForcedInductionPartsWhenNA 的零件剥离。");
            AlwaysKeepForcedInductionParts = Config.Bind("Induction", "AlwaysKeepForcedInductionParts", false,
                "高级选项：无论存档 inductionType 是什么都不剥离强制进气零件（NA 车可能残留涡轮件，一般不要开）。");
            EngPartsVariantRefresh = Config.Bind("Induction", "EngPartsVariantRefresh", true,
                "v2 补齐 REDUX 的 apply 步骤：设置 inductionType 后调用 car.engParts_setVarient(false, true, null)，尝试按新模式启用/切换引擎零件变体。");
            EngineGetPartsRefresh = Config.Bind("Induction", "EngineGetPartsRefresh", true,
                "v2 额外保险：调用 car.carData.getCar_engineGetParts(null, false)，从当前引擎零件重新计算等级（TurboLevel/SuperChargeLevel 等）。");
            CallTurboSuper = Config.Bind("Induction", "CallTurboSuper", true,
                "v2：在 setCar_power 之前调用 car.carData.TurboSuper()，让 ForcedInductionOutput/_MAX 按新模式重算。");
            FallbackLevel = Config.Bind("Induction", "FallbackLevel", 1,
                "v2 纯数值兜底：0 = 关闭；1..5 = 若当前模式对应的 TurboLevel/SuperChargeLevel 仍为 0（例如引擎 prefab 没有涡轮零件），写入该等级后再 TurboSuper + setCar_power。默认 1（stock 级）；可试 2/3。");
            FallbackOnSetCarPower = Config.Bind("Induction", "FallbackOnSetCarPower", true,
                "v2：在 CarData.setCar_power 前再次检查/补齐 FallbackLevel（让数值兜底在读档重算/其它重算路径也生效，避免重进游戏后动力掉回 NA）。");
            FallbackOnEngineGetParts = Config.Bind("Induction", "FallbackOnEngineGetParts", true,
                "v3：hook CarData.getCar_engineGetParts 的 postfix，在原方法把等级覆盖掉之后再次补齐 FallbackLevel（修复 setCar_power 把 TurboLevel 重置为 0）。");
            FallbackForcedInductionModifier = Config.Bind("Induction", "FallbackForcedInductionModifier", 0f,
                "v3 实验键（默认 0=不改）：若 SINGLE TURBO 的 FIOut 仍为 0/不涨，可试 1.0，写入 CarEngine.forcedInductionModifier（在 TurboSuper/setCar_power 前）。");
            AllowAllInductionModes = Config.Bind("Induction", "AllowAllInductionModes", true,
                "v3.2：true=选择器里 NA / SINGLE TURBO / TWIN TURBO / SUPERCHARGER 全部可选可安装，引擎允许列表仅用于日志/提示；F131 选 TWIN 实际写 TURBO_TWIN、选 SUPERCHARGER 实际写 SUPERCHARGE（不再映射 TURBO）。false=回到 v3.1 按允许列表拦截 + EmulateTwinTurbo 旧行为。");
            EmulateTwinTurbo = Config.Bind("Induction", "EmulateTwinTurbo", false,
                "v3：仅当 AllowAllInductionModes=false 时生效：引擎不支持 TURBO_TWIN 但支持 TURBO 时，允许选择“TWIN TURBO (EMULATED)”：实际写 TURBO（走引擎支持路径），再按 EmulateTwinMultiplier 提升功率。默认 false。");
            EmulateTwinMultiplier = Config.Bind("Induction", "EmulateTwinMultiplier", 1.25f,
                "v3：模拟双涡轮的功率倍率（相对单涡轮），建议 1.2~1.35，默认 1.25；只对 AllowAllInductionModes=false 且 EmulateTwinTurbo=true 时生效。");
            ApplyDiagnostics = Config.Bind("Induction", "ApplyDiagnostics", true,
                "v2：安装强制进气时始终打印安装前后关键字段/零件存在性/引擎允许列表等诊断日志（[fi] apply diag ...）。");

            TakeOverForcedInductionSlot = Config.Bind("ConversionsMenu", "TakeOverForcedInductionSlot", true,
                "接管 Conversions 菜单里的 FORCED INDUCTION TYPE 槽位（替换原版 COMING SOON 占位）。");
            InterceptConfirmInTick = Config.Bind("ConversionsMenu", "InterceptConfirmInTick", true,
                "在 ModsShopEdit.Tick 层兜底拦截 FORCED INDUCTION TYPE 的确认键（即使原版确认没走 TryConfirmCurrent 也能打开选择器）。");
            FreeInstall = Config.Bind("ConversionsMenu", "FreeInstall", true,
                "true = 强制进气切换免费（v1.1 默认，方便测试与解锁）；false = 按 REDUX 价格收费：NA 150,000 / 单涡轮 290,000 / 双涡轮 400,000 / 机械增压 340,000。");
            ClearComingSoonWarning = Config.Bind("ConversionsMenu", "ClearComingSoonWarning", true,
                "打开自建选择器时清掉原版留下的 COMING SOON 大字提示。");
            MenuHints = Config.Bind("ConversionsMenu", "MenuHints", true,
                "在选择器里用 UIHintAction 重写底部按键提示；若打开菜单时异常，可设为 false 保留原版提示。");
            MenuStatsRefresh = Config.Bind("ConversionsMenu", "MenuStatsRefresh", true,
                "打开/切换选择器时调用 getPlayer_originalLevels / getPlayer_shoppingCartLevels / updateCarSpec 刷新界面；若异常可设为 false。");
            ModsShopHookDelaySec = Config.Bind("ConversionsMenu", "ModsShopHookDelaySec", 20f,
                "把 ModsShopEdit 相关补丁延后 N 秒再装（等 CustomCars 的原生 variants hook 先装好，避免互相抢入口字节导致 FRONT-END SWAPS 打不开）。0=立刻装（旧行为，会与 CustomCars 冲突）。");

            UnlockForcedInductionShop = Config.Bind("Shop", "UnlockForcedInductionShop", true,
                "放行强制进气相关零件：PassesInductionFilters 放行、IsShopPartLocked / GodConstant.isPartLocked 对涡轮/双涡轮/机械增压/中冷返回不锁。");
            WideShopFilter = Config.Bind("Shop", "WideShopFilter", false,
                "高级选项：PassesInductionFilters 对所有 PartType 都返回 true（默认只对强制进气相关 PartType 生效）。");
            ShopAllowTwinPartsForTurboEngine = Config.Bind("Shop", "ShopAllowTwinPartsForTurboEngine", true,
                "v3.1：引擎不允许 TURBO_TWIN 但允许 TURBO 时（如 F131 [NA,TURBO]），商店仍放行 eng_twinTurbo 零件（F131 的实体涡轮套件就是 twinTurbo 4 档；选 SINGLE TURBO 时也显示/可安装，装上会写 TurboLevel）。默认 true；eng_supercharger 仍按引擎支持拦截。");

            if (!Enabled.Value)
            {
                L.LogWarning("[fi] disabled by config (Enabled=false); no patches installed.");
                return;
            }

            var harmony = new Harmony(Guid);
            int ok = 0, fail = 0;
            _h = harmony; _ok = ok; _fail = fail; _loadRealtime = Time.realtimeSinceStartup;
            _modsHooksDone = false;

            // --- 商店/过滤/锁定放行 ---
            PatchMethod(harmony, typeof(PartsShopCatalog), "PassesInductionFilters", null, typeof(ShopPatches), nameof(ShopPatches.PassesInductionFiltersPrefix), ref ok, ref fail);
            PatchMethod(harmony, typeof(PartsShopCatalog), "IsShopPartLocked", null, typeof(ShopPatches), nameof(ShopPatches.IsShopPartLockedPrefix), ref ok, ref fail);
            PatchMethod(harmony, typeof(GodConstant), "isPartLocked", new[] { typeof(CarPart.PartType), typeof(CarPart.PartQuality) }, typeof(ShopPatches), nameof(ShopPatches.GodConstantIsPartLockedPrefix), ref ok, ref fail);

            // --- 读档不剥离 ---
            PatchMethod(harmony, typeof(CarParent), "removeForcedInductionPartsWhenNA", null, typeof(StripPatches), nameof(StripPatches.RemoveForcedInductionPartsWhenNAPrefix), ref ok, ref fail);

            // --- 数值兜底持久化：任何 setCar_power 重算前补齐 FallbackLevel（读档/其它重算路径） ---
            PatchMethod(harmony, typeof(CarData), "setCar_power", null, typeof(PowerFallbackPatches), nameof(PowerFallbackPatches.SetCarPowerPrefix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(CarData), "setCar_power", null, typeof(PowerFallbackPatches), nameof(PowerFallbackPatches.SetCarPowerPostfix), ref ok, ref fail);
            // --- v3：getCar_engineGetParts 跑完（可能把等级覆盖成 0）之后再补 FallbackLevel ---
            PatchPostfix(harmony, typeof(CarData), "getCar_engineGetParts", null, typeof(PowerFallbackPatches), nameof(PowerFallbackPatches.GetCarEngineGetPartsPostfix), ref ok, ref fail);

            // --- Conversions 菜单：FORCED INDUCTION TYPE 槽位接管 ---
            // 延后安装：CustomCars 的 variants 用原生 detour 钩同一批方法；先让它装好，我们再Harmony补丁。
            if (ModsShopHookDelaySec.Value <= 0f)
            {
                InstallModsShopHooks();
                ok = _ok; fail = _fail;
            }
            else
            {
                PatchPostfix(harmony, typeof(GodConstant), "Update", null, typeof(DeferredHooks), nameof(DeferredHooks.UpdatePostfix), ref ok, ref fail);
            }

            // --- 诊断：CUSTOMIZE 引擎零件列表是怎么收集/过滤的（只记录，不修改 native List） ---
            PatchMethod(harmony, typeof(PartsShop), "EnterPartTypes", new[] { typeof(bool) }, typeof(ShopDiagPatches), nameof(ShopDiagPatches.PartsShopEnterPartTypesPrefix), ref ok, ref fail);
            PatchMethod(harmony, typeof(PartsShop), "EnterParts", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.PartsShopEnterPartsPrefix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(PartsShopCatalog), "TryCollectPartTypes", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.TryCollectPartTypesPostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(PartsShopCatalog), "TryCollectParts", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.TryCollectPartsPostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(PartsShopCatalog), "TryAddPartTypeIfCatalogHasEntries", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.TryAddPartTypePostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(PartsShopCatalog), "PassesCarFilters", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.PassesCarFiltersPostfix), ref ok, ref fail);
            PatchPostfix(harmony, typeof(PartsShopCatalog), "PassesEngineLayoutFilters", null, typeof(ShopDiagPatches), nameof(ShopDiagPatches.PassesEngineLayoutFiltersPostfix), ref ok, ref fail);

            L.LogInfo($"[fi] Ronin.ForcedInductionUnlock {Version} loaded: patches ok={ok}, failed={fail}.");
            if (ModsShopHookDelaySec.Value > 0f)
                L.LogInfo($"[fi] ModsShopEdit hooks deferred by {ModsShopHookDelaySec.Value:0.#}s (CustomCars coexistence).");
            L.LogInfo($"[fi] config: WriteStockInduction={WriteEngineStockInduction.Value}, KeepSavedParts={KeepSavedInductionParts.Value}, EngPartsVariant={EngPartsVariantRefresh.Value}, EngineGetParts={EngineGetPartsRefresh.Value}, TurboSuper={CallTurboSuper.Value}, FallbackLevel={FallbackLevel.Value}, FallbackOnSetPower={FallbackOnSetCarPower.Value}, FallbackOnGetParts={FallbackOnEngineGetParts.Value}, FallbackFIMod={FallbackForcedInductionModifier.Value}, AllowAllModes={AllowAllInductionModes.Value}, EmulateTwin={EmulateTwinTurbo.Value} x{EmulateTwinMultiplier.Value}, ApplyDiag={ApplyDiagnostics.Value}, MenuTakeover={TakeOverForcedInductionSlot.Value}, TickFallback={InterceptConfirmInTick.Value}, FreeInstall={FreeInstall.Value}, Hints={MenuHints.Value}, StatsRefresh={MenuStatsRefresh.Value}, ShopUnlock={UnlockForcedInductionShop.Value}, AllowTwinPartsForTurbo={ShopAllowTwinPartsForTurboEngine.Value}");
            L.LogInfo("[fi] EngineDefinition inductionTypes is read-only (engine allowed list) in v3; no native list mutation/construction, no getter hooks.");
            if (UnlockEngineLists.Value)
                L.LogWarning("[fi] legacy config UnlockEngineLists=true is ignored in v1.1+.");
        }
        catch (Exception e)
        {
            L.LogError("[fi] load failed: " + e);
        }
    }

    // ------------------------------------------------------------------
    // CustomCars 的 variants 用原生 detour 钩 ModsShopEdit.TryConfirmCurrent / Tick / ForceClose；
    // 如果本插件在 BepInEx Load 阶段就用 Harmony 补丁这些方法，会破坏它的入口字节，导致它全部 hook 失败
    // （variants/conversions 商店就打不开了）。所以把 ModsShopEdit 相关补丁延后到 CustomCars 安装完钩子之后再装。
    internal static void InstallModsShopHooks()
    {
        if (_modsHooksDone || _h == null) return;
        _modsHooksDone = true;
        L.LogInfo("[fi] installing deferred ModsShopEdit hooks (after CustomCars)...");
        PatchMethod(_h, typeof(ModsShopEdit), "TryConfirmCurrent", null, typeof(ConversionsMenuPatches), nameof(ConversionsMenuPatches.TryConfirmCurrentPrefix), ref _ok, ref _fail);
        PatchMethod(_h, typeof(ModsShopEdit), "Tick", null, typeof(ConversionsMenuPatches), nameof(ConversionsMenuPatches.TickPrefix), ref _ok, ref _fail);
        PatchMethod(_h, typeof(ModsShopEdit), "ForceClose", null, typeof(ConversionsMenuPatches), nameof(ConversionsMenuPatches.ForceClosePrefix), ref _ok, ref _fail);
        PatchMethod(_h, typeof(ModsShopEdit), "ShowDemoUnavailableWarn", null, typeof(DiagPatches), nameof(DiagPatches.ModsShopShowDemoWarnPrefix), ref _ok, ref _fail);
        PatchMethod(_h, typeof(EngineSwapBrowse), "ShowDemoUnavailableWarn", null, typeof(DiagPatches), nameof(DiagPatches.EngineSwapShowDemoWarnPrefix), ref _ok, ref _fail);
        L.LogInfo($"[fi] deferred ModsShopEdit hooks installed: total ok={_ok}, failed={_fail}.");
    }

    // ------------------------------------------------------------------
    // Patch 安装辅助（每个目标单独 try/catch，启动时打印目标签名）
    // ------------------------------------------------------------------

    static void PatchMethod(Harmony h, Type type, string methodName, Type[] argTypes, Type patchType, string prefixName, ref int ok, ref int fail)
    {
        MethodBase target = null;
        try { target = argTypes == null ? AccessTools.Method(type, methodName) : AccessTools.Method(type, methodName, argTypes); }
        catch (Exception e) { L.LogError($"[fi] resolve method {type.FullName}.{methodName} failed: {e.Message}"); }
        if (target == null)
        {
            fail++;
            L.LogError($"[fi] patch FAILED (not found): {type.FullName}.{methodName}");
            return;
        }
        Apply(h, target, patchType, prefixName, null, ref ok, ref fail);
    }

    static void PatchPostfix(Harmony h, Type type, string methodName, Type[] argTypes, Type patchType, string postfixName, ref int ok, ref int fail)
    {
        MethodBase target = null;
        try { target = argTypes == null ? AccessTools.Method(type, methodName) : AccessTools.Method(type, methodName, argTypes); }
        catch (Exception e) { L.LogError($"[fi] resolve method {type.FullName}.{methodName} failed: {e.Message}"); }
        if (target == null)
        {
            fail++;
            L.LogError($"[fi] patch FAILED (not found): {type.FullName}.{methodName}");
            return;
        }
        Apply(h, target, patchType, null, postfixName, ref ok, ref fail);
    }

    static void Apply(Harmony h, MethodBase target, Type patchType, string prefixName, string postfixName, ref int ok, ref int fail)
    {
        string sig = Sig(target);
        try
        {
            var prefix = prefixName != null ? new HarmonyMethod(patchType, prefixName) : null;
            var postfix = postfixName != null ? new HarmonyMethod(patchType, postfixName) : null;
            h.Patch(target, prefix, postfix);
            var info = Harmony.GetPatchInfo(target);
            int pc = info?.Prefixes != null ? info.Prefixes.Count : 0;
            int qc = info?.Postfixes != null ? info.Postfixes.Count : 0;
            if (pc + qc == 0)
            {
                fail++;
                L.LogError($"[fi] patch FAILED (no Harmony info): {sig}");
                return;
            }
            ok++;
            L.LogInfo($"[fi] patched {sig}  [prefixes={pc}, postfixes={qc}]");
        }
        catch (Exception e)
        {
            fail++;
            L.LogError($"[fi] patch FAILED: {sig}: {e.GetType().Name}: {e.Message}");
        }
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

/// <summary>延后安装 ModsShopEdit 补丁：等 CustomCars 的原生 variants hook 先装好。</summary>
internal static class DeferredHooks
{
    public static void UpdatePostfix()
    {
        try
        {
            if (Plugin._modsHooksDone || Plugin._h == null) return;
            float delay = Plugin.ModsShopHookDelaySec != null ? Plugin.ModsShopHookDelaySec.Value : 20f;
            if (Time.realtimeSinceStartup - Plugin._loadRealtime < delay) return;
            Plugin.InstallModsShopHooks();
        }
        catch (Exception e)
        {
            Plugin.L?.LogError("[fi] deferred hook install error: " + e.Message);
            Plugin._modsHooksDone = true;
        }
    }
}
