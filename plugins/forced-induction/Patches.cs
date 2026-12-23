using System;
using PlanetJem.Customization;

namespace Ronin.ForcedInductionUnlock;

/// <summary>商店/零件过滤与锁定放行（只针对强制进气相关 PartType）。</summary>
internal static class ShopPatches
{
    public static bool PassesInductionFiltersPrefix(CarLocalCustom car, CarPart.PartType partType, ref bool __result)
    {
        if (!Plugin.UnlockForcedInductionShop.Value) return true;
        if (!Induction.IsInductionRelatedPartType(partType)) return true;

        bool allow;
        string detail;
        if (Plugin.WideShopFilter.Value)
        {
            allow = true;
            detail = "WideShopFilter=true";
        }
        else
        {
            CarData.InductionType[] allowed;
            bool known;
            string source;
            allow = Induction.IsPartTypeAllowed(car, partType, out allowed, out known, out source);
            detail = $"engineAllowed={Induction.AllowedLabel(allowed)}{(known ? "" : " (fallback)")}, source={source}, twinPartsForTurbo={Plugin.ShopAllowTwinPartsForTurboEngine.Value}";
        }

        __result = allow;
        Log.Once("passes_" + partType + "_" + allow,
            $"[fi] PassesInductionFilters({partType}) -> {allow} ({detail})");
        if (Plugin.DebugLog.Value)
            Log.Debug($"[fi] PassesInductionFilters({partType}) -> {allow} ({detail})");
        return false;
    }

    public static bool IsShopPartLockedPrefix(CarPart part, ref bool __result)
    {
        if (!Plugin.UnlockForcedInductionShop.Value) return true;
        try
        {
            if (part != null && part.Pointer != IntPtr.Zero && Induction.IsInductionRelatedPartType(part.partType))
            {
                __result = false;
                Log.Once("lock_" + part.partType, $"[fi] IsShopPartLocked({part.partType}) -> false (forced-induction override)");
                if (Plugin.DebugLog.Value)
                    Log.Debug($"[fi] IsShopPartLocked({part.partType}) -> false");
                return false;
            }
        }
        catch (Exception e)
        {
            Log.Once("shopLock", "[fi] IsShopPartLocked patch failed: " + e.Message);
        }
        return true;
    }

    public static bool GodConstantIsPartLockedPrefix(CarPart.PartType targetPart, CarPart.PartQuality targetPart_quality, ref bool __result)
    {
        if (!Plugin.UnlockForcedInductionShop.Value) return true;
        if (Induction.IsInductionRelatedPartType(targetPart))
        {
            __result = false;
            Log.Once("gclock_" + targetPart, $"[fi] GodConstant.isPartLocked({targetPart}) -> false (forced-induction override)");
            if (Plugin.DebugLog.Value)
                Log.Debug($"[fi] GodConstant.isPartLocked({targetPart}, {targetPart_quality}) -> false");
            return false;
        }
        return true;
    }
}

/// <summary>读档时不要因为原厂 NA 把已保存的涡轮/机增零件剥掉。</summary>
internal static class StripPatches
{
    public static bool RemoveForcedInductionPartsWhenNAPrefix(car_overwrite car, ref bool __result)
    {
        if (!Plugin.KeepSavedInductionParts.Value) return true;
        try
        {
            bool keep = Plugin.AlwaysKeepForcedInductionParts.Value;
            if (!keep && car != null && car.Pointer != IntPtr.Zero)
            {
                var t = car.inductionType;
                keep = t != CarData.InductionType.NA;
            }
            if (keep)
            {
                if (Plugin.DebugLog.Value)
                {
                    string t = "?";
                    try { t = car != null && car.Pointer != IntPtr.Zero ? car.inductionType.ToString() : "null"; } catch { }
                    Log.Debug($"[fi] removeForcedInductionPartsWhenNA skipped (saved inductionType={t}).");
                }
                __result = false;
                return false;
            }
        }
        catch (Exception e)
        {
            Log.Once("strip", "[fi] removeForcedInductionPartsWhenNA patch failed: " + e.Message);
        }
        return true;
    }
}

/// <summary>
/// 数值兜底持久化：CarData.setCar_power 每次重算前，若当前是强制进气模式且对应等级仍为 0
/// （例如 F131 prefab 没有涡轮零件，读档后等级会被重算回 0），按 FallbackLevel 补齐。
/// 这样即使不重新进 Conversions 菜单，读档/其它重算路径也能保持兜底动力。
/// </summary>
internal static class PowerFallbackPatches
{
    public static void SetCarPowerPrefix(CarData __instance)
    {
        try
        {
            if (!Plugin.FallbackOnSetCarPower.Value) return;
            ApplyFallback(__instance, "setCar_power prefix");
        }
        catch
        {
            // 绝不因兜底失败影响游戏自己的 setCar_power。
        }
    }

    // v3：getCar_engineGetParts 原方法跑完后（它可能把 TurboLevel/SuperChargeLevel 归 0），
    // 再按 FallbackLevel 补回来；setCar_power 随后读取到的就不是 0 了。
    public static void GetCarEngineGetPartsPostfix(CarData __instance)
    {
        try
        {
            if (!Plugin.FallbackOnEngineGetParts.Value) return;
            ApplyFallback(__instance, "getCar_engineGetParts postfix");
        }
        catch
        {
            // 绝不因兜底失败影响游戏自己的 getCar_engineGetParts。
        }
    }

    public static void SetCarPowerPostfix(CarData __instance)
    {
        try
        {
            if (__instance == null) return;
            if (TwinEmulation.IsMarked(__instance))
            {
                if (Plugin.EmulateTwinTurbo.Value && __instance.inductionType == CarData.InductionType.TURBO)
                    TwinEmulation.Scale(__instance);
                else if (__instance.inductionType != CarData.InductionType.TURBO)
                    TwinEmulation.Set(__instance, false);
            }
        }
        catch
        {
            // 模拟倍率失败不影响游戏自己的 setCar_power。
        }
    }

    static void ApplyFallback(CarData data, string source)
    {
        if (data == null) return;
        var mode = data.inductionType;
        bool changed = false;

        // v3 实验键：SINGLE TURBO 的 FIOut 若仍不涨，可用 FallbackForcedInductionModifier 写入引擎修正值。
        try
        {
            float mod = Plugin.FallbackForcedInductionModifier.Value;
            if (mod > 0f && (mode == CarData.InductionType.TURBO || mode == CarData.InductionType.TURBO_TWIN || mode == CarData.InductionType.SUPERCHARGE))
            {
                var eng = data.carEngine;
                if (eng != null && Math.Abs(eng.forcedInductionModifier - mod) > 0.001f)
                {
                    eng.forcedInductionModifier = mod;
                    changed = true;
                }
            }
        }
        catch { }

        int fb = Plugin.FallbackLevel.Value;
        int lvl = Math.Max(1, Math.Min(5, fb));

        if (fb > 0 && (mode == CarData.InductionType.TURBO || mode == CarData.InductionType.TURBO_TWIN))
        {
            if (data.TurboLevel <= 0) { data.TurboLevel = lvl; changed = true; }
            if (data.SuperChargeLevel != 0) { data.SuperChargeLevel = 0; changed = true; }
        }
        else if (fb > 0 && mode == CarData.InductionType.SUPERCHARGE)
        {
            if (data.SuperChargeLevel <= 0) { data.SuperChargeLevel = lvl; changed = true; }
            if (data.TurboLevel != 0) { data.TurboLevel = 0; changed = true; }
        }

        if (changed)
            Log.Once("fallback_" + source + "_" + mode,
                $"[fi] {source} fallback applied for {mode}: TurboLevel={data.TurboLevel}, SuperChargeLevel={data.SuperChargeLevel}, FIMod={TryReadFiMod(data)} (FallbackLevel={fb}).");
    }

    static string TryReadFiMod(CarData data)
    {
        try { var e = data != null ? data.carEngine : null; return e != null ? e.forcedInductionModifier.ToString("0.###") : "?"; }
        catch { return "?"; }
    }
}

/// <summary>ModsShopEdit（Conversions 菜单）入口接管。</summary>
internal static class ConversionsMenuPatches
{
    public static bool TryConfirmCurrentPrefix(ModsShopEdit __instance)
    {
        try
        {
            // 诊断：记录 Conversions 菜单里被确认的槽位类型（每种只记一次）
            customization_storageUI_element slot = null;
            try { slot = __instance.CurrentSlot(); } catch { }
            string cat = slot != null ? slot.element_categoryType.ToString() : "null";
            Log.Once("confirm_cat_" + cat, $"[fi] ModsShopEdit.TryConfirmCurrent slot category={cat}");

            if (!Plugin.TakeOverForcedInductionSlot.Value) return true;
            if (ConversionsMenu.Open(__instance)) return false; // 已接管，跳过原版 COMING SOON
            return true;
        }
        catch (Exception e)
        {
            Log.Once("confirmErr", "[fi] TryConfirmCurrent patch error: " + e);
            return true;
        }
    }

    public static bool TickPrefix(ModsShopEdit __instance)
    {
        try
        {
            if (ConversionsMenu.Tick(__instance)) return false; // 自建菜单打开中，接管输入
            return true;
        }
        catch (Exception e)
        {
            Log.Once("tickErr", "[fi] ModsShopEdit.Tick patch error: " + e);
            return true;
        }
    }

    public static void ForceClosePrefix(ModsShopEdit __instance)
    {
        try { ConversionsMenu.Close(__instance); }
        catch (Exception e) { Log.Once("forceCloseErr", "[fi] ForceClose patch error: " + e.Message); }
    }
}

/// <summary>诊断：原版 COMING SOON 到底由哪个类弹出（只记录，不改变行为）。</summary>
internal static class DiagPatches
{
    public static bool ModsShopShowDemoWarnPrefix(ModsShopEdit __instance)
    {
        Log.Once("modsDemoWarn",
            "[fi] ModsShopEdit.ShowDemoUnavailableWarn() was called (COMING SOON). " +
            "If our selector did not open for FORCED INDUCTION TYPE, TryConfirmCurrent was bypassed for that slot.");
        return true;
    }

    public static bool EngineSwapShowDemoWarnPrefix(EngineSwapBrowse __instance)
    {
        Log.Once("engineSwapDemoWarn",
            "[fi] EngineSwapBrowse.ShowDemoUnavailableWarn() was called (COMING SOON in the engine-swap browser). " +
            "This build only handles the Conversions menu (ModsShopEdit) FORCED INDUCTION TYPE entry; this second entry is not hooked yet.");
        return true;
    }
}

/// <summary>
/// 诊断：CUSTOMIZE 引擎零件列表的收集/过滤链路。
/// 只读返回值/PartType/返回的列表内容（**绝不 Add/Clear/修改 native List**），用来判断“商店没变”到底是：
///   - 商店没调用到我们的过滤 hook；
///   - TryAddPartTypeIfCatalogHasEntries 认为该 PartType 没有零件；
///   - TryCollectPartTypes 没把 turbo/twin/supercharger/intercooler 放进列表；
///   - TryCollectParts 对 turbo 等返回 false（F131 prefab 可能真的没有涡轮零件）。
/// </summary>
internal static class ShopDiagPatches
{
    // 仅用于确认 CUSTOMIZE 是否走 PartsShop / 当前分类；只读标量字段，不读 native List。
    public static void PartsShopEnterPartTypesPrefix(PartsShop __instance, bool resetPartTypeIndex)
    {
        try
        {
            string cat = "?";
            try { cat = __instance.currentCategory_.ToString(); } catch { }
            int idx = -1;
            try { idx = __instance.partTypeIndex_; } catch { }
            Log.Once("enterPartTypes_" + cat + "_" + idx + "_" + resetPartTypeIndex,
                $"[fi] shop PartsShop.EnterPartTypes(reset={resetPartTypeIndex}) category={cat} partTypeIndex={idx}");
        }
        catch { }
    }

    public static void PartsShopEnterPartsPrefix(PartsShop __instance)
    {
        try
        {
            string cat = "?";
            try { cat = __instance.currentCategory_.ToString(); } catch { }
            Log.Once("enterParts_" + cat, $"[fi] shop PartsShop.EnterParts() category={cat}");
        }
        catch { }
    }

    public static void TryCollectPartTypesPostfix(
        CarLocalCustom car,
        PartsShopCategory category,
        Il2CppSystem.Collections.Generic.List<CarPart.PartType> into,
        bool __result)
    {
        try
        {
            string carInfo = "?";
            try { carInfo = car != null ? (car.carName ?? "?") + "/" + car.carLocal_saveID : "null"; } catch { }

            int count = -1;
            string types = "";
            if (Plugin.DebugLog.Value || category == PartsShopCategory.Engine)
            {
                try
                {
                    if (into != null)
                    {
                        count = into.Count;
                        var sb = new System.Text.StringBuilder();
                        int n = Math.Min(count, 40);
                        for (int i = 0; i < n; i++)
                        {
                            if (i > 0) sb.Append(',');
                            sb.Append(into[i].ToString());
                        }
                        types = sb.ToString();
                    }
                }
                catch (Exception e) { types = "ERR(" + e.GetType().Name + ")"; }
            }

            Log.Once("collectTypes_" + category + "_" + __result + "_" + count,
                $"[fi] shop TryCollectPartTypes category={category} result={__result} count={count} car={carInfo} types=[{types}]");
        }
        catch { }
    }

    public static void TryCollectPartsPostfix(
        CarPart.PartType partType,
        Il2CppSystem.Collections.Generic.List<CarPart> into,
        bool __result)
    {
        try
        {
            bool related = Induction.IsInductionRelatedPartType(partType);
            if (!related && !Plugin.DebugLog.Value) return;

            int count = -1;
            string parts = "";
            try
            {
                if (into != null)
                {
                    count = into.Count;
                    var sb = new System.Text.StringBuilder();
                    int n = Math.Min(count, 12);
                    for (int i = 0; i < n; i++)
                    {
                        if (i > 0) sb.Append(';');
                        try
                        {
                            var p = into[i];
                            if (p == null) { sb.Append("null"); continue; }
                            sb.Append(p.partType).Append('/').Append(p.partName).Append('/').Append(p.partQuality);
                            try { sb.Append("/shop=").Append(p.isShopPart); } catch { }
                            try { sb.Append("/avail=").Append(p.availableToSpawn); } catch { }
                        }
                        catch (Exception e) { sb.Append("ERR(").Append(e.GetType().Name).Append(')'); }
                    }
                    parts = sb.ToString();
                }
            }
            catch (Exception e) { parts = "ERR(" + e.GetType().Name + ")"; }

            Log.Once("collectParts_" + partType + "_" + __result + "_" + count,
                $"[fi] shop TryCollectParts partType={partType} result={__result} count={count} parts=[{parts}]");
        }
        catch { }
    }

    public static void TryAddPartTypePostfix(CarPart.PartType partType, bool __result)
    {
        try
        {
            if (Induction.IsInductionRelatedPartType(partType) || Plugin.DebugLog.Value)
                Log.Once("addType_" + partType + "_" + __result,
                    $"[fi] shop TryAddPartTypeIfCatalogHasEntries({partType}) -> {__result}");
        }
        catch { }
    }

    public static void PassesCarFiltersPostfix(CarLocalCustom car, CarPart.PartType partType, ref bool __result)
    {
        try
        {
            if (!Induction.IsInductionRelatedPartType(partType)) return;
            bool orig = __result;
            CarData.InductionType[] allowed;
            bool known;
            string source;
            bool engineAllows = Induction.IsPartTypeAllowed(car, partType, out allowed, out known, out source);
            if (!Plugin.WideShopFilter.Value && known && !engineAllows) __result = false;
            Log.Once("carFilter_" + partType + "_" + orig + "_" + __result,
                $"[fi] shop PassesCarFilters({partType}) -> {orig} => {__result} (engineAllows={engineAllows}, engineAllowed={Induction.AllowedLabel(allowed)}{(known ? "" : " (fallback)")}, source={source}, twinPartsForTurbo={Plugin.ShopAllowTwinPartsForTurboEngine.Value})");
        }
        catch { }
    }

    public static void PassesEngineLayoutFiltersPostfix(CarLocalCustom car, CarPart.PartType partType, ref bool __result)
    {
        try
        {
            if (!Induction.IsInductionRelatedPartType(partType)) return;
            bool orig = __result;
            CarData.InductionType[] allowed;
            bool known;
            string source;
            bool engineAllows = Induction.IsPartTypeAllowed(car, partType, out allowed, out known, out source);
            if (!Plugin.WideShopFilter.Value && known && !engineAllows) __result = false;
            Log.Once("layoutFilter_" + partType + "_" + orig + "_" + __result,
                $"[fi] shop PassesEngineLayoutFilters({partType}) -> {orig} => {__result} (engineAllows={engineAllows}, engineAllowed={Induction.AllowedLabel(allowed)}{(known ? "" : " (fallback)")}, source={source}, twinPartsForTurbo={Plugin.ShopAllowTwinPartsForTurboEngine.Value})");
        }
        catch { }
    }
}
