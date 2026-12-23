using System;
using System.Collections.Generic;

namespace Ronin.ForcedInductionUnlock;

/// <summary>
/// 强制进气核心：模式表 + 应用/保存。
///
/// v1.1 重要变更：移除了所有“读取/改写 EngineDefinition/CarEngine 的 native
/// List&lt;InductionType&gt;”逻辑（v1 的 List.Add 在启动阶段触发 AccessViolation）。
/// 这里只保留纯字段赋值 + 调用游戏已有方法，所有操作都包在 try/catch 中。
/// </summary>
internal static class Induction
{
    // 菜单顺序对齐 REDUX：NA / 单涡轮 / 双涡轮 / 机械增压。
    // 注意 enum 原生顺序是 NA=0, SUPERCHARGE=1, TURBO=2, TURBO_TWIN=3，不能直接按枚举序展示。
    public static readonly CarData.InductionType[] Modes =
    {
        CarData.InductionType.NA,
        CarData.InductionType.TURBO,
        CarData.InductionType.TURBO_TWIN,
        CarData.InductionType.SUPERCHARGE,
    };

    public static readonly string[] Labels =
    {
        "NATURALLY ASPIRATED",
        "SINGLE TURBO",
        "TWIN TURBO",
        "SUPERCHARGER",
    };

    // REDUX 原版价格（仅 FreeInstall=false 时使用）
    public static readonly int[] Prices =
    {
        150000, // NA
        290000, // single turbo
        400000, // twin turbo
        340000, // supercharger
    };

    public static int IndexOf(CarData.InductionType mode)
    {
        for (int i = 0; i < Modes.Length; i++)
            if (Modes[i] == mode) return i;
        return 0;
    }

    public static int PriceOf(CarData.InductionType mode) => Prices[IndexOf(mode)];

    public static bool IsForcedInductionPartType(CarPart.PartType pt)
    {
        return pt == CarPart.PartType.eng_turbo
            || pt == CarPart.PartType.eng_twinTurbo
            || pt == CarPart.PartType.eng_supercharger;
    }

    public static bool IsInductionRelatedPartType(CarPart.PartType pt)
    {
        return IsForcedInductionPartType(pt)
            || pt == CarPart.PartType.eng_intercooler;
    }

    // ------------------------------------------------------------------
    // 引擎允许的强制进气类型（只读；v1 的崩溃来自改写 List，读取是安全的）
    // ------------------------------------------------------------------

    /// <summary>
    /// 只读读取 car.carData.carEngine.definition.inductionTypes_，返回允许的模式。
    /// 读取失败/为空时 known=false 并回退到全部 4 种（保持旧行为，避免因读取异常把玩家锁死）。
    /// </summary>
    public static CarData.InductionType[] GetAllowedModes(CarLocalCustom car, out bool known, out string source)
    {
        known = false;
        source = "unknown";
        try
        {
            if (car == null) { source = "car=null"; return Modes; }
            CarData data = null;
            try { data = car.carData; } catch { }
            if (data == null) { source = "carData=null"; return Modes; }
            CarEngine eng = null;
            try { eng = data.carEngine; } catch { }
            if (eng == null) { source = "engine=null"; return Modes; }
            var def = eng.definition;
            if (def == null) { source = "definition=null"; return Modes; }

            var list = def.inductionTypes_;
            if (list == null) { source = "list=null"; return Modes; }
            int n = list.Count;
            if (n <= 0) { source = "list=empty"; return Modes; }

            var tmp = new List<CarData.InductionType>(n);
            for (int i = 0; i < n; i++)
            {
                var t = list[i];
                if (!tmp.Contains(t)) tmp.Add(t);
            }
            if (tmp.Count == 0) { source = "list=empty"; return Modes; }

            known = true;
            source = "engine";
            return tmp.ToArray();
        }
        catch (Exception e)
        {
            source = "err:" + e.GetType().Name;
            Log.Once("allowedModesRead", "[fi] read engine allowed inductionTypes failed: " + e.Message);
            return Modes;
        }
    }

    public static bool ContainsMode(CarData.InductionType[] allowed, CarData.InductionType mode)
    {
        if (allowed == null) return false;
        for (int i = 0; i < allowed.Length; i++)
            if (allowed[i] == mode) return true;
        return false;
    }

    public static string AllowedLabel(CarData.InductionType[] allowed)
    {
        if (allowed == null || allowed.Length == 0) return "[]";
        var sb = new System.Text.StringBuilder();
        sb.Append('[');
        for (int i = 0; i < allowed.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(allowed[i].ToString());
        }
        sb.Append(']');
        return sb.ToString();
    }

    /// <summary>
    /// 商店过滤用：放行引擎允许的强制进气相关 PartType。
    /// v3.1：引擎不允许 TURBO_TWIN 但允许 TURBO 时（如 F131 [NA,TURBO]），
    /// 若 ShopAllowTwinPartsForTurboEngine=true，则放行 eng_twinTurbo 实体套件（F131 的 4 档涡轮零件），
    /// 但选择器仍只允许 NA / SINGLE TURBO；eng_supercharger 仍严格按引擎支持拦截。
    /// </summary>
    public static bool IsPartTypeAllowed(CarLocalCustom car, CarPart.PartType pt, out CarData.InductionType[] allowed, out bool known, out string source)
    {
        allowed = GetAllowedModes(car, out known, out source);
        if (!known) return true; // 读不到允许列表时保留旧行为，避免误伤

        bool hasTurbo = ContainsMode(allowed, CarData.InductionType.TURBO);
        bool hasTwin = ContainsMode(allowed, CarData.InductionType.TURBO_TWIN);
        bool hasSuper = ContainsMode(allowed, CarData.InductionType.SUPERCHARGE);
        switch (pt)
        {
            case CarPart.PartType.eng_turbo: return hasTurbo;
            case CarPart.PartType.eng_twinTurbo:
                // 引擎原生支持 TURBO_TWIN，或（v3.1）引擎支持 TURBO 且允许在单涡轮模式下展示 twinTurbo 实体套件。
                return hasTwin || (Plugin.ShopAllowTwinPartsForTurboEngine.Value && hasTurbo);
            case CarPart.PartType.eng_supercharger: return hasSuper;
            case CarPart.PartType.eng_intercooler: return hasTurbo || hasTwin || hasSuper;
            default: return true;
        }
    }

    /// <summary>
    /// v2 apply 序列（对齐 REDUX + 3.3.12 补充步骤）：
    ///   set inductionType
    ///   → (可选) 写/恢复 CarEngine.stock_inductionType
    ///   → car.engParts_setVarient(false, true, null)     // REDUX 的 engParts 变体切换
    ///   → carData.getCar_engineGetParts(null, false)     // 从零件重算等级
    ///   → (可选) 纯数值兜底 TurboLevel/SuperChargeLevel
    ///   → carData.TurboSuper()                           // 重算 ForcedInductionOutput/_MAX
    ///   → carData.setCar_power()
    ///   → carData.debugRefresh_carStats()
    ///   → saveCarEngine + saveGame
    /// 每一步都单独 try/catch，且整段再包一层；**本方法不会向调用方抛异常**。
    /// </summary>
    public static string Apply(CarLocalCustom car, CarData.InductionType mode, bool refreshOnly = false, bool emulateTwin = false)
    {
        try
        {
            if (car == null) return "no car selected";

            CarData data;
            try { data = car.carData; }
            catch (Exception e) { return "carData read failed: " + e.Message; }
            if (data == null) return "car has no CarData";

            CarData.InductionType old = mode;
            try { old = data.inductionType; }
            catch (Exception e) { return "inductionType read failed: " + e.Message; }

            // 模拟双涡轮标记：必须在任何 setCar_power 之前设置，供 setCar_power postfix 放大。
            // 普通模式会清除标记（从“模拟双涡轮”切回 SINGLE TURBO/NA 时取消放大）。
            try
            {
                bool mark = emulateTwin && mode == CarData.InductionType.TURBO;
                TwinEmulation.Set(data, mark);
                if (mark)
                    Log.Info($"[fi] apply emulated twin: actual inductionType={mode} (old={old}), multiplier=x{Plugin.EmulateTwinMultiplier.Value:0.##}.");
            }
            catch (Exception e)
            {
                Log.Once("emulMark", "[fi] twin emulation marker failed: " + e.Message);
            }

            bool diag = Plugin.ApplyDiagnostics.Value;
            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply BEFORE"));

            // 为单涡轮/双涡轮对比保留一份简洁的前后摘要。
            int sHP0 = -1, sTL0 = 0, sSL0 = 0;
            float sOgTQ0 = 0, sStatTQ0 = 0, sFI0 = 0, sFIM0 = 0;
            try
            {
                sHP0 = data.carHP;
                sTL0 = data.TurboLevel;
                sSL0 = data.SuperChargeLevel;
                sOgTQ0 = data.ogEngineTQ;
                sStatTQ0 = data.engineCustomizationStaticTorque;
                sFI0 = data.ForcedInductionOutput;
                sFIM0 = data.ForcedInductionOutput_MAX;
            }
            catch { }

            // 1) 当前强制进气类型
            try
            {
                data.inductionType = mode;
            }
            catch (Exception e)
            {
                return "set inductionType failed: " + e.Message;
            }

            // 2) 引擎原厂 stock_inductionType：默认恢复为 definition 原厂值（对齐 REDUX），
            //    只有 WriteEngineStockInduction=true 时才写入新模式（AllChassis 做法）。
            try
            {
                var eng = data.carEngine;
                if (eng != null)
                {
                    if (Plugin.WriteEngineStockInduction.Value)
                    {
                        eng.stock_inductionType = mode;
                        Log.Info($"[fi] carEngine.stock_inductionType <- {mode} (WriteEngineStockInduction=true).");
                    }
                    else
                    {
                        var def = eng.definition;
                        if (def != null)
                        {
                            var stock = def.StockInduction;
                            if (eng.stock_inductionType != stock)
                            {
                                eng.stock_inductionType = stock;
                                Log.Info($"[fi] carEngine.stock_inductionType restored -> {stock} (definition stock).");
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Once("stockInd", "[fi] stock_inductionType handling failed: " + e.Message);
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterSetType", false));

            // 3) REDUX 的 engParts_setVarient（3.2.8 的 4 参签名在 3.3.12 是 3 参）
            if (Plugin.EngPartsVariantRefresh.Value)
            {
                try
                {
                    bool ok = car.engParts_setVarient(false, true, null);
                    Log.Info($"[fi] engParts_setVarient(false, true, null) -> {ok}");
                }
                catch (Exception e)
                {
                    Log.Once("engPartsSet", "[fi] engParts_setVarient failed: " + e.Message);
                }
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterEngPartsVariant", true));

            // 4) 从当前引擎零件重新收集等级（TurboLevel/SuperChargeLevel/...）
            if (Plugin.EngineGetPartsRefresh.Value)
            {
                try
                {
                    bool ok = data.getCar_engineGetParts(null, false);
                    Log.Info($"[fi] getCar_engineGetParts(null, false) -> {ok}");
                }
                catch (Exception e)
                {
                    Log.Once("engineGetParts", "[fi] getCar_engineGetParts failed: " + e.Message);
                }
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterEngineGetParts", false));

            // 5) 纯数值兜底：若引擎 prefab/零件没有提供 TurboLevel/SuperChargeLevel（仍为 0），
            //    写入配置的 FallbackLevel（0=关闭，1..5），并清掉另一套增压等级。
            int fb = Plugin.FallbackLevel.Value;
            if (fb > 0)
            {
                try
                {
                    int lvl = Math.Max(1, Math.Min(5, fb));
                    bool changed = false;
                    if (mode == CarData.InductionType.TURBO || mode == CarData.InductionType.TURBO_TWIN)
                    {
                        if (data.TurboLevel <= 0) { data.TurboLevel = lvl; changed = true; }
                        if (data.SuperChargeLevel != 0) { data.SuperChargeLevel = 0; changed = true; }
                    }
                    else if (mode == CarData.InductionType.SUPERCHARGE)
                    {
                        if (data.SuperChargeLevel <= 0) { data.SuperChargeLevel = lvl; changed = true; }
                        if (data.TurboLevel != 0) { data.TurboLevel = 0; changed = true; }
                    }
                    else // NA
                    {
                        if (data.TurboLevel != 0) { data.TurboLevel = 0; changed = true; }
                        if (data.SuperChargeLevel != 0) { data.SuperChargeLevel = 0; changed = true; }
                    }

                    if (changed)
                        Log.Info($"[fi] fallback levels applied for {mode} (FallbackLevel={lvl}): TurboLevel={data.TurboLevel}, SuperChargeLevel={data.SuperChargeLevel}");
                    else
                        Log.Debug($"[fi] fallback levels not needed for {mode}: TurboLevel={data.TurboLevel}, SuperChargeLevel={data.SuperChargeLevel}");
                }
                catch (Exception e)
                {
                    Log.Once("fallbackLevels", "[fi] fallback level handling failed: " + e.Message);
                }
            }

            // 5b) 实验键：若单涡轮 FIOut 仍不涨，可在 TurboSuper 前写入引擎 forcedInductionModifier。
            try
            {
                float mod = Plugin.FallbackForcedInductionModifier.Value;
                if (mod > 0f && mode != CarData.InductionType.NA)
                {
                    var engMod = data.carEngine;
                    if (engMod != null)
                    {
                        engMod.forcedInductionModifier = mod;
                        Log.Info($"[fi] carEngine.forcedInductionModifier <- {mod} (FallbackForcedInductionModifier).");
                    }
                }
            }
            catch (Exception e)
            {
                Log.Once("fallbackFiMod", "[fi] forcedInductionModifier fallback failed: " + e.Message);
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterFallback", false));

            // 6) 重算 ForcedInductionOutput / ForcedInductionOutput_MAX
            if (Plugin.CallTurboSuper.Value)
            {
                try { data.TurboSuper(); }
                catch (Exception e) { Log.Once("turboSuper", "[fi] TurboSuper failed: " + e.Message); }
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterTurboSuper", false));

            // 7) 功率重算
            try { data.setCar_power(); }
            catch (Exception e) { Log.Once("setCar_power", "[fi] setCar_power failed: " + e.Message); }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterSetCarPower", true));

            // 8) 刷新统计缓存
            try { data.debugRefresh_carStats(); }
            catch (Exception e) { Log.Once("debugRefresh", "[fi] debugRefresh_carStats failed: " + e.Message); }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply afterDebugRefresh", false));

            // 9) 存盘：走游戏自己的 saveCarEngine（3.3.12 用 CarConfigRepository.KEY_INDUCTION_TYPE）与 saveGame。
            try
            {
                var gc = GodConstant.Instance;
                if (gc != null)
                {
                    gc.saveCarEngine(car);
                    gc.saveGame();
                }
                else
                {
                    Log.Once("gcNull", "[fi] GodConstant.Instance is null; induction not saved.");
                }
            }
            catch (Exception e)
            {
                // 内存里已经应用成功，只是存盘失败；保留已应用状态，日志里明确记录，便于实测时排查。
                Log.Once("save", "[fi] saveCarEngine/saveGame failed (induction is applied in memory only): " + e.Message);
            }

            if (diag) Log.Info("[fi] " + ApplyDiag.Snapshot(car, "apply AFTER_SAVE", true));

            try
            {
                Log.Info($"[fi] apply summary: actualMode={mode}{(emulateTwin ? " (emulated twin)" : "")}, HP {sHP0}->{data.carHP}, ogTQ {sOgTQ0:0.##}->{data.ogEngineTQ:0.##}, statTQ {sStatTQ0:0.##}->{data.engineCustomizationStaticTorque:0.##}, FIOut {sFI0:0.###}->{data.ForcedInductionOutput:0.###}, FIMax {sFIM0:0.##}->{data.ForcedInductionOutput_MAX:0.##}, TurboLevel {sTL0}->{data.TurboLevel}, SuperLevel {sSL0}->{data.SuperChargeLevel}.");
            }
            catch { }

            return null;
        }
        catch (Exception e)
        {
            // 兜底：Apply 绝不把异常抛回游戏/UI 线程。
            Log.Once("applyFatal", "[fi] Apply aborted by exception: " + e);
            return "apply failed: " + e.Message;
        }
    }
}
