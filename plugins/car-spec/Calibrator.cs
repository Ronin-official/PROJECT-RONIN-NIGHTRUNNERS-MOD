using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using PlanetJem.Customization;
using UnityEngine;

namespace Ronin.CarSpecCalibrate;

internal sealed class SpecState
{
    public IntPtr DataPtr;
    public string CarId = "";
    public int SaveID;
    public string Sig = "";
    public string LastAttemptSig = "";
    public string EngineType = "";
    public string DefType = "";
    public string Origin0 = "";
    public string OriginEngines = "";
    public bool OracleOk, Oracle, TypeDiff, Swapped;
    public string Source = "";
    public int TargetHP;
    public int TargetWeight;
    public int StockHP;
    public int MaxHP;
    public float F;
    public string Tier = "";
    public string LevelsLog = "";
    public string TuningLog = "";
    // v2.1: per-engine original torque-curve cache, so repeated calibration never compounds
    // the curve scaling (v2 real logs: R35 curve peak grew 1.07 -> 3.7 -> ... -> 636).
    public long CurveEngPtr;
    public AnimationCurve CurveOrig;
    public float CurveOrigPeak;
    public float CurveApplied;
    public float TargetLow, TargetStatTQ, TargetOgTQ;
    public float Ratio = 1f;
    public int RawHP;
    public float RawLow, RawStatTQ, RawOgTQ;
    public float RawCurvePeak, TargetCurvePeak;
    public int RawCurveKeys;
    public long LastSeenMs, LastCalibMs, LastAttemptMs, LastEnforceLogMs, FirstSeenMs;
    public int Attempts, EnforceCount, EnforceLogs;
    public bool UiLogged;
    public string LastSkip = "";
    public string LastLogKey = "";
    public long LastLogMs;
}

internal sealed class TuningResult
{
    public float F;
    public float EnginePartsProgress;
    public float InductionProgress;
    public float RawProgress;
    public bool InductionCapable;
    public bool UsedRawAssist;
    public float TierWeight = 1f;
    public float CoreScore, CoreDen;
    public float IndWeight;
    public float FIMax;
    public string StockInd = "";
    public bool IndAftermarket;
    public string IndMode = "NA";
    public float IndP;
    public float IndBase, IndMax;
    public float IndContribution;
    public string Levels = "";
    public string IndTypes = "";
}

internal sealed class SwapProbe
{
    public string CurType = "";
    public string DefType = "";
    public string Origin0 = "";
    public string OriginEngines = "";
    public string OriginErr = "";
    public string OracleErr = "";
    public bool OracleOk, Oracle, TypeDiff, Swapped;
    public string Decision = "";
}

/// <summary>
/// Core calibration logic.
///
/// Pipeline:
///   1. CarData.setCar_power postfix: the game just recomputed HP/torque from the current
///      engine + installed parts. Read "raw" values, resolve target HP:
///        - stock engine (custom car's own donor engine): [Spec] real-world stock HP
///        - swapped engine: configured source (default EngineDefinition.StockHorsepower)
///      ratio = target / rawHP; scale torque curve + power fields by ratio and write
///      absolute target values into CarData. Store expected values.
///   2. CarLocalCustom.Update / CarData.Update: enforce the stored target values. This
///      undoes CustomCarsCore's one-shot [Perf] powerScale (1.07x) applied at mount, and
///      any other plugin overwriting carHP. If the engine/state signature changes
///      (engine swap, induction change), call setCar_power once so step 1 recalibrates.
///   3. customization_storageUI.updateCarSpec postfix: force CAR_UI_STATS.power_hp/tq.
///
/// Everything is wrapped in try/catch. All writes are absolute (never multiplicative
/// against a previously calibrated value) and idempotent.
/// </summary>
internal static class Calibrator
{
    static readonly Dictionary<IntPtr, SpecState> States = new Dictionary<IntPtr, SpecState>();
    static SpecState _lastActive;
    static bool _inApply;
    static CarLocalCustom _hintCar;
    static int _setPowerDepth;
    static long _setPowerStampMs;
    static readonly Dictionary<int, string> SaveToCar = new Dictionary<int, string>();
    static DateTime _regMtime = DateTime.MinValue;
    static string _regPath = "";
    static long _lastRegCheckMs;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly HashSet<string> Warned = new HashSet<string>();

    static long Now => Environment.TickCount64;
    static string Fmt(float v) => v.ToString("0.###", Inv);

    // ---------------------------------------------------------------- small safe helpers

    static float F(Func<float> f, float d = 0f) { try { return f(); } catch { return d; } }
    static int I(Func<int> f, int d = 0) { try { return f(); } catch { return d; } }
    static bool B(Func<bool> f, bool d = false) { try { return f(); } catch { return d; } }
    static string S(Func<string> f, string d = "") { try { return f() ?? d; } catch { return d; } }

    static void WarnOnce(string key, string message)
    {
        bool first;
        lock (Warned) { first = Warned.Add(key ?? message); }
        if (first) Log.Warn(message);
    }

    // ---------------------------------------------------------------- registry (saveID -> carId)

    internal static void Init()
    {
        _regPath = "";
        _lastRegCheckMs = 0;
        RefreshRegistry(true);
        Log.Info($"[spec] init: registry entries={SaveToCar.Count}, spec table entries={Plugin.SpecEntries.Count}");
    }

    static string ResolveRegistryPath()
    {
        try
        {
            string cfg = Plugin.OwnedCarsJson != null ? (Plugin.OwnedCarsJson.Value ?? "").Trim() : "";
            if (cfg.Length > 0) return cfg;
            string root = "D:\\NR3312";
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
            return Path.Combine(root, "azx777-mods", "CustomCars", "owned_custom_cars.json");
        }
        catch { return ""; }
    }

    static void RefreshRegistry(bool force = false)
    {
        try
        {
            long now = Now;
            if (!force && now - _lastRegCheckMs < 1000) return;
            _lastRegCheckMs = now;
            if (string.IsNullOrEmpty(_regPath)) _regPath = ResolveRegistryPath();
            if (string.IsNullOrEmpty(_regPath) || !File.Exists(_regPath)) return;
            DateTime mt = File.GetLastWriteTimeUtc(_regPath);
            if (!force && mt == _regMtime && SaveToCar.Count > 0) return;
            string text = File.ReadAllText(_regPath);
            var map = new Dictionary<int, string>();
            foreach (Match m in Regex.Matches(text, "\"(\\d+)\"\\s*:\\s*\"([^\"]+)\""))
            {
                int sid;
                if (int.TryParse(m.Groups[1].Value, out sid) && sid > 0)
                {
                    string id = m.Groups[2].Value.Trim();
                    if (id.Length > 0) map[sid] = id;
                }
            }
            if (map.Count > 0 || force)
            {
                SaveToCar.Clear();
                foreach (var kv in map) SaveToCar[kv.Key] = kv.Value;
                _regMtime = mt;
                Log.Info($"[spec] registry: {SaveToCar.Count} saveID->carId from {_regPath}");
            }
        }
        catch (Exception e)
        {
            Log.Once("regErr", "[spec] registry load failed: " + e.Message);
        }
    }

    static string LookupCarId(int saveID)
    {
        if (saveID <= 0) return null;
        RefreshRegistry();
        string id;
        return SaveToCar.TryGetValue(saveID, out id) ? id : null;
    }

    // ---------------------------------------------------------------- curve helpers

    static AnimationCurve GetCurve(CarEngine eng)
    {
        try { return eng != null ? eng.engineTqCurve : null; } catch { return null; }
    }

    static float CurvePeak(AnimationCurve c)
    {
        if (c == null) return 0f;
        float m = 0f;
        try
        {
            var k = c.keys;
            if (k != null) for (int i = 0; i < k.Length; i++) if (k[i].value > m) m = k[i].value;
        }
        catch { }
        return m;
    }

    static int CurveKeyCount(AnimationCurve c)
    {
        try { var k = c != null ? c.keys : null; return k != null ? k.Length : 0; } catch { return 0; }
    }

    static AnimationCurve CopyCurve(AnimationCurve c)
    {
        try
        {
            var keys = c != null ? c.keys : null;
            if (keys == null || keys.Length == 0) return null;
            return new AnimationCurve(keys);
        }
        catch { return null; }
    }

    /// <summary>Does c look like orig × factor (key-by-key: times equal, values/tangents scaled)?
    /// Used to detect whether the current curve is our previous write (chain), the game's reset
    /// curve (factor=1), or an external reshape (adopt as new base).</summary>
    static bool CurveMatches(AnimationCurve c, AnimationCurve orig, float factor, float absTol)
    {
        try
        {
            if (c == null || orig == null) return false;
            var a = c.keys;
            var b = orig.keys;
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (Math.Abs(a[i].time - b[i].time) > 0.001f) return false;
                if (Math.Abs(a[i].value - b[i].value * factor) > Math.Max(absTol, Math.Abs(b[i].value * factor) * 0.12f)) return false;
                if (Math.Abs(a[i].inTangent - b[i].inTangent * factor) > Math.Max(absTol, Math.Abs(b[i].inTangent * factor) * 0.15f)) return false;
                if (Math.Abs(a[i].outTangent - b[i].outTangent * factor) > Math.Max(absTol, Math.Abs(b[i].outTangent * factor) * 0.15f)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    static bool CurveShapeSame(AnimationCurve c, AnimationCurve orig)
    {
        try
        {
            if (c == null || orig == null) return false;
            var a = c.keys;
            var b = orig.keys;
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i].time - b[i].time) > 0.001f) return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>v2.1: write engineTqCurve = baseCurve × factor (baseCurve is the cached
    /// original curve, never the already-scaled one). This prevents compounding when the game
    /// does not reset the curve between setCar_power calls (observed on R35/RB26DETT_Z2).</summary>
    static bool WriteScaledCurve(CarEngine eng, AnimationCurve baseCurve, float basePeak, float factor, out float newPeak)
    {
        newPeak = basePeak * factor;
        try
        {
            if (baseCurve == null) return false;
            var baseKeys = baseCurve.keys;
            if (baseKeys == null || baseKeys.Length == 0) return false;
            var keys = new AnimationCurve(baseKeys).keys;
            if (keys == null || keys.Length == 0) return false;
            for (int i = 0; i < keys.Length; i++)
            {
                var k = keys[i];
                k.value *= factor;
                k.inTangent *= factor;
                k.outTangent *= factor;
                keys[i] = k;
            }
            eng.engineTqCurve = new AnimationCurve(keys);
            newPeak = CurvePeak(eng.engineTqCurve);
            return true;
        }
        catch (Exception e)
        {
            Log.Once("curveScale", "[spec] torque curve scale failed: " + e.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- engine swap detection

    static SwapProbe DetectSwap(CarLocalCustom car, CarEngine eng)
    {
        var p = new SwapProbe();
        p.CurType = S(() => eng.engineType.ToString(), "?");
        p.DefType = S(() => { var d = eng.definition; return d != null ? d.engineType_.ToString() : "null"; }, "null");
        try
        {
            var o = car.carOrigin;
            if (o != null)
            {
                var es = o.carOrigin_engines;
                if (es != null && es.Count > 0)
                {
                    var sb = new StringBuilder();
                    int n = Math.Min(es.Count, 8);
                    for (int i = 0; i < n; i++)
                    {
                        var e = es[i];
                        if (e == null) continue;
                        if (sb.Length > 0) sb.Append(',');
                        sb.Append(S(() => e.engineType.ToString(), "?"));
                    }
                    p.OriginEngines = sb.ToString();
                    p.Origin0 = S(() => es[0].engineType.ToString(), "");
                }
            }
        }
        catch (Exception e) { p.OriginErr = e.GetType().Name; }

        try
        {
            p.Oracle = EngineSwapBrowse.HasAlreadySwapped(car);
            p.OracleOk = true;
        }
        catch (Exception e) { p.OracleErr = e.GetType().Name + ":" + e.Message; }

        p.TypeDiff = p.Origin0.Length > 0 && !string.Equals(p.CurType, p.Origin0, StringComparison.Ordinal);

        string mode = S(() => Plugin.SwapDetection.Value, "Auto").Trim();
        if (string.Equals(mode, "TypeOnly", StringComparison.OrdinalIgnoreCase))
        {
            p.Swapped = p.TypeDiff;
            p.Decision = "TypeOnly";
        }
        else if (string.Equals(mode, "OracleOnly", StringComparison.OrdinalIgnoreCase))
        {
            p.Swapped = p.OracleOk ? p.Oracle : p.TypeDiff;
            p.Decision = p.OracleOk ? "OracleOnly(oracle)" : "OracleOnly(fallback-type)";
        }
        else
        {
            p.Swapped = (p.OracleOk && p.Oracle) || p.TypeDiff;
            p.Decision = "Auto";
        }
        return p;
    }

    static string MakeSig(string carId, int saveID, CarEngine eng, CarData data)
    {
        var sb = new StringBuilder(128);
        sb.Append(carId).Append('|').Append(saveID).Append('|');
        try { sb.Append(eng.Pointer.ToInt64()); } catch { sb.Append('?'); }
        sb.Append('|').Append(S(() => eng.engineType.ToString(), "?"));
        sb.Append('|').Append(S(() => { var d = eng.definition; return d != null ? d.engineType_.ToString() : "null"; }, "null"));
        sb.Append("|ind=").Append(S(() => data.inductionType.ToString(), "?"));
        sb.Append("|tl=").Append(I(() => data.TurboLevel));
        sb.Append("|sl=").Append(I(() => data.SuperChargeLevel));
        sb.Append("|lv=").Append(LevelSig(data));
        return sb.ToString();
    }

    static string LevelSig(CarData d)
    {
        var sb = new StringBuilder(64);
        sb.Append(I(() => d.FuelTypeLevel)).Append(',')
          .Append(I(() => d.AirFilterLevel)).Append(',')
          .Append(I(() => d.ExhManifoldLevel)).Append(',')
          .Append(I(() => d.IntakeLevel)).Append(',')
          .Append(I(() => d.SparkPlugLevel)).Append(',')
          .Append(I(() => d.FuelSystemLevel)).Append(',')
          .Append(I(() => d.EngineBlockLevel)).Append(',')
          .Append(I(() => d.CamshaftLevel)).Append(',')
          .Append(I(() => d.HeadLevel)).Append(',')
          .Append(I(() => d.PistonsLevel)).Append(',')
          .Append(I(() => d.ECULevel)).Append(',')
          .Append(I(() => d.RadiatorLevel)).Append(',')
          .Append(I(() => d.OilCoolingLevel)).Append(',')
          .Append(I(() => d.IntercoolerLevel)).Append(',')
          .Append(I(() => d.RotaryIntakePortLevel)).Append(',')
          .Append(I(() => d.RotaryRotorsLevel));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- entry points

    internal static void OnSetCarPower(CarData data)
    {
        try
        {
            if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
            if (data == null || _inApply) return;
            _inApply = true;
            try { ApplyCore(data, "setCarPower"); }
            catch (Exception e) { Log.Once("applyErr", "[spec] apply error: " + e); }
            finally { _inApply = false; }
        }
        finally
        {
            if (_setPowerDepth > 0) _setPowerDepth--;
        }
    }

    internal static void OnSetCarPowerPrefix()
    {
        try
        {
            _setPowerDepth++;
            _setPowerStampMs = Now;
            if (_setPowerDepth > 8) _setPowerDepth = 1;
        }
        catch { }
    }

    static bool InSetCarPower()
    {
        if (_setPowerDepth <= 0) return false;
        if (Now - _setPowerStampMs > 3000) { _setPowerDepth = 0; return false; }
        return true;
    }

    internal static void OnPowerOutputGetter(CarData data, CarPart overWritePart, bool useShoppingCartParts, ref int result)
    {
        try
        {
            if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
            if (Plugin.PatchPowerGetter == null || !Plugin.PatchPowerGetter.Value) return;
            if (InSetCarPower()) return;
            if (overWritePart != null || useShoppingCartParts) return; // keep part-preview / shopping-cart numbers native
            var st = _lastActive;
            if (st == null || st.TargetHP <= 0) return;
            if (data == null || data.Pointer != st.DataPtr) return;
            if (Now - st.LastSeenMs > 15000) return;
            if (result != st.TargetHP)
            {
                if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                    Log.Once("powGet_" + st.CarId + "_" + result, $"[spec] getCar_engineGetPowerOutput {result}->{st.TargetHP} (car={st.CarId})");
                result = st.TargetHP;
            }
        }
        catch { }
    }

    internal static void OnTorqueGetter(CarData data, float carHP, ref int result)
    {
        try
        {
            if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
            if (Plugin.PatchTorqueGetter == null || !Plugin.PatchTorqueGetter.Value) return;
            if (InSetCarPower()) return;
            var st = _lastActive;
            if (st == null || st.TargetHP <= 0 || st.TargetStatTQ <= 0f) return;
            if (data == null || data.Pointer != st.DataPtr) return;
            if (Now - st.LastSeenMs > 15000) return;
            if (Math.Abs(carHP - st.TargetHP) > Math.Max(2f, st.TargetHP * 0.15f)) return;
            int tq = (int)Math.Round(st.TargetStatTQ);
            if (tq > 0 && result != tq)
            {
                if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                    Log.Once("tqGet_" + st.CarId + "_" + result, $"[spec] getCar_TQ({carHP}) {result}->{tq} (car={st.CarId})");
                result = tq;
            }
        }
        catch { }
    }

    internal static void OnCarUpdate(CarLocalCustom car)
    {
        if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
        if (car == null) return;
        try { UpdateCore(car); }
        catch (Exception e) { Log.Once("updErr", "[spec] update hook error: " + e); }
    }

    internal static void OnUpdateCarSpec(customization_storageUI ui)
    {
        if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
        if (Plugin.PatchUIStats == null || !Plugin.PatchUIStats.Value) return;
        if (ui == null) return;
        try
        {
            var st = _lastActive;
            if (st == null || st.TargetHP <= 0) return;
            if (Now - st.LastSeenMs > 15000) return;
            if (Plugin.MatchDrivingSaveID != null && Plugin.MatchDrivingSaveID.Value)
            {
                int cur = -1;
                try { cur = GodConstant.Instance.player_currentDrivingCarSaveID; } catch { }
                if (cur > 0 && cur != st.SaveID) return;
            }
            PatchStats(ui.player_originalStats, st, "original");
            try { PatchStats(ui.player_shoppingCartStats, st, "cart"); } catch { }
        }
        catch (Exception e) { Log.Once("uiErr", "[spec] UI stats patch error: " + e.Message); }
    }

    static bool PlausibleUiHp(int oldHp, SpecState st)
    {
        if (oldHp <= 0) return false;
        // Target itself, raw engine HP, or raw*1.07 (CustomCars mount powerScale) are the
        // only plausible values for *this* car. Anything else is probably another preview car.
        if (Math.Abs(oldHp - st.TargetHP) <= Math.Max(1, st.TargetHP * 0.08)) return true;
        if (st.RawHP > 0 && Math.Abs(oldHp - st.RawHP) <= Math.Max(2, st.RawHP * 0.15)) return true;
        if (st.RawHP > 0 && Math.Abs(oldHp - st.RawHP * 1.07f) <= Math.Max(2, st.RawHP * 0.10)) return true;
        return false;
    }

    static void PatchStats(customization_storageUI.CAR_UI_STATS s, SpecState st, string tag)
    {
        if (s == null) return;
        int oldHp = I(() => s.power_hp);
        int oldTq = I(() => s.tq);
        if (!PlausibleUiHp(oldHp, st))
        {
            if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                Log.Debug($"[spec] UI {tag} skipped: old power_hp={oldHp} not near target={st.TargetHP}/raw={st.RawHP} (probably a different preview car)");
            return;
        }
        if (oldHp != st.TargetHP) { try { s.power_hp = st.TargetHP; } catch { } }
        int tq = (int)Math.Round(st.TargetStatTQ);
        if (tq > 0 && oldTq != tq) { try { s.tq = tq; } catch { } }
        int oldW = 0; bool hasW = false;
        if (st.TargetWeight > 0) { try { oldW = s.weight; hasW = true; if (oldW != st.TargetWeight) s.weight = st.TargetWeight; } catch { } }
        if (!st.UiLogged && tag == "original")
        {
            st.UiLogged = true;
            Log.Info($"[spec] UI stats override car={st.CarId}: power_hp {oldHp}->{st.TargetHP}, tq {oldTq}->{tq}" + (hasW ? $", weight {oldW}->{st.TargetWeight}" : ""));
        }
    }

    // ---------------------------------------------------------------- per-frame enforcement

    // Aventador LP700-4 runs AWD with a rear-biased 30:70 torque split. The donor
    // (Ferrari 360) car origin has no meaningful bias, so when we turn the AWD
    // drivetrain flag on it behaves like an aggressive 50:50 system. Force the
    // base + dynamic bias to 0.70 (70 % rear) every frame.
    static string _awdSig = "";
    static void EnforceAwdBias(CarLocalCustom car, CarData data)
    {
        try
        {
            var o = car.carOrigin;
            if (o == null) return;
            float oldO = o.awdRearBias;
            float oldD = data.dynamicAwdRearBias;
            bool oldA = data.dynamicAwdSplitActive;
            float oldN = o.dynamicAwd_noSlipRearBias;
            float oldM = o.dynamicAwd_maxSlipRearBias;
            if (Math.Abs(oldO - 70.0f) > 0.05f) o.awdRearBias = 70.0f;
            if (Math.Abs(oldD - 70.0f) > 0.05f) data.dynamicAwdRearBias = 70.0f;
            if (Math.Abs(oldN - 70.0f) > 0.05f) o.dynamicAwd_noSlipRearBias = 70.0f;
            if (Math.Abs(oldM - 70.0f) > 0.05f) o.dynamicAwd_maxSlipRearBias = 70.0f;
            string sig = oldO.ToString("F2") + "/" + oldD.ToString("F2") + "/" + oldA + "/" + oldN.ToString("F2") + "/" + oldM.ToString("F2");
            if (!string.Equals(sig, _awdSig, StringComparison.Ordinal))
            {
                _awdSig = sig;
                Log.Info($"[spec] AWD bias car=aventador_lp700: awdRearBias {oldO:F2}->70.0, dynamicAwdRearBias {oldD:F2}->70.0, splitActive={oldA}, noSlipRearBias {oldN:F2}->70.0, maxSlipRearBias {oldM:F2}->70.0");
            }
        }
        catch (Exception e) { Log.Once("awdBiasErr", "[spec] AWD bias err: " + e.Message); }
    }

    static void UpdateCore(CarLocalCustom car)
    {
        CarData data = null;
        try { data = car.carData; } catch { }
        if (data == null) return;
        int saveID = I(() => car.carLocal_saveID);
        string carId = LookupCarId(saveID);
        if (carId == null) return;
        if (Plugin.IsExcluded(carId))
        {
            Log.Once("excluded_" + carId + "_" + saveID,
                $"[spec] skip (excluded) car={carId} saveID={saveID}: excluded by [General] ExcludedCars — original tuning/physics untouched.");
            return;
        }
        if (Plugin.GetStockHp(carId) <= 0) return;
        if (string.Equals(carId, "aventador_lp700", StringComparison.OrdinalIgnoreCase))
            EnforceAwdBias(car, data);
        CarEngine eng = null;
        try { eng = data.carEngine; } catch { }
        if (eng == null) return;

        long now = Now;
        SpecState st;
        if (!States.TryGetValue(data.Pointer, out st) || st == null)
        {
            st = new SpecState { DataPtr = data.Pointer, FirstSeenMs = now };
            States[data.Pointer] = st;
        }
        if (!string.Equals(st.CarId, carId, StringComparison.OrdinalIgnoreCase) || st.SaveID != saveID)
        {
            st.CarId = carId;
            st.SaveID = saveID;
            st.TargetHP = 0;
            st.Sig = "";
            st.LastAttemptSig = "";
            st.EnforceLogs = 0;
            st.UiLogged = false;
            st.LastSkip = "";
        }

        string sig = MakeSig(carId, saveID, eng, data);
        bool need = st.TargetHP <= 0 || !string.Equals(st.Sig, sig, StringComparison.Ordinal);
        if (need)
        {
            int cd = Plugin.RecalibrateCooldownMs != null ? Math.Max(50, Plugin.RecalibrateCooldownMs.Value) : 250;
            if (!string.Equals(st.LastAttemptSig, sig, StringComparison.Ordinal) || now - st.LastAttemptMs >= cd)
            {
                st.LastAttemptSig = sig;
                st.LastAttemptMs = now;
                st.Attempts++;
                _hintCar = car;
                try { data.setCar_power(); }
                catch (Exception e) { Log.Once("recalcErr_" + carId, "[spec] recalibrate setCar_power failed: " + e.Message); }
                finally { _hintCar = null; }
            }
            if (st.TargetHP <= 0 || !string.Equals(st.Sig, sig, StringComparison.Ordinal))
            {
                if (st.Attempts == 40)
                    Log.Warn($"[spec] {carId} (saveID={saveID}): calibration still pending after {st.Attempts} attempts (engine not ready? rawHP < MinRawHp?).");
                return;
            }
        }
        Enforce(data, eng, st, now);
    }

    static void Enforce(CarData data, CarEngine eng, SpecState st, long now)
    {
        if (st == null || st.TargetHP <= 0) return;
        st.LastSeenMs = now;
        _lastActive = st;

        bool changed = false;
        var sb = new StringBuilder();
        int hp = I(() => data.carHP, int.MinValue);
        if (hp != int.MinValue && hp != st.TargetHP)
        {
            try { data.carHP = st.TargetHP; } catch { }
            changed = true;
            sb.Append("carHP ").Append(hp).Append("->").Append(st.TargetHP).Append(' ');
        }
        // NOTE v2: carHPlow is deliberately NOT written/enforced. v1 real-game logs showed the
        // game re-sets it every frame (e.g. 640 HP -> 40) and our scaled target (33.066) fought
        // it forever. It is a derived/display value; leave it to the game.
        if (st.TargetStatTQ > 0f)
        {
            float v = F(() => data.engineCustomizationStaticTorque);
            if (Math.Abs(v - st.TargetStatTQ) > 0.05f)
            {
                try { data.engineCustomizationStaticTorque = st.TargetStatTQ; } catch { }
                changed = true;
                sb.Append("statTQ ").Append(Fmt(v)).Append("->").Append(Fmt(st.TargetStatTQ)).Append(' ');
            }
        }
        if (st.TargetOgTQ > 0f)
        {
            float v = F(() => data.ogEngineTQ);
            if (Math.Abs(v - st.TargetOgTQ) > 0.5f)
            {
                try { data.ogEngineTQ = st.TargetOgTQ; } catch { }
                changed = true;
                sb.Append("ogTQ ").Append(Fmt(v)).Append("->").Append(Fmt(st.TargetOgTQ)).Append(' ');
            }
        }
        if (changed)
        {
            st.EnforceCount++;
            bool log = Plugin.LogEnforceFix != null && Plugin.LogEnforceFix.Value;
            if (log && (st.EnforceLogs < 3 || now - st.LastEnforceLogMs > 15000))
            {
                st.EnforceLogs++;
                st.LastEnforceLogMs = now;
                Log.Info($"[spec] enforce {st.CarId} (saveID={st.SaveID}, engine={st.EngineType}, swapped={st.Swapped}, target={st.TargetHP}): restored {sb.ToString().Trim()}");
            }
        }

        // If something external changed the torque curve (e.g. game reset it from definition
        // or another plugin scaled it), ask the game to recompute so the postfix recalibrates.
        if (Plugin.ScaleTorqueCurve != null && Plugin.ScaleTorqueCurve.Value && st.TargetCurvePeak > 0f)
        {
            float peak = CurvePeak(GetCurve(eng));
            if (peak > 0f && Math.Abs(peak - st.TargetCurvePeak) > Math.Max(1f, st.TargetCurvePeak * 0.04f))
            {
                int cd = Plugin.RecalibrateCooldownMs != null ? Math.Max(150, Plugin.RecalibrateCooldownMs.Value) : 250;
                if (now - st.LastAttemptMs >= cd)
                {
                    st.LastAttemptMs = now;
                    st.Attempts++;
                    Log.Once("drift_" + st.CarId,
                        $"[spec] {st.CarId}: torque curve peak {Fmt(st.TargetCurvePeak)} -> {Fmt(peak)} (external change); recalculating via setCar_power.");
                    CarLocalCustom hint = null;
                    try { hint = data.carLocal; } catch { }
                    _hintCar = hint;
                    try { data.setCar_power(); }
                    catch (Exception e) { Log.Once("driftErr_" + st.CarId, "[spec] drift recalibrate failed: " + e.Message); }
                    finally { _hintCar = null; }
                }
            }
        }
    }

    // ---------------------------------------------------------------- tuning growth model (v2)

    static float NormLevel(int lvl, int stock, int full)
    {
        if (full <= stock) full = stock + 1;
        if (lvl <= stock) return 0f;
        if (lvl >= full) return 1f;
        return (float)(lvl - stock) / (full - stock);
    }

    static bool IsInductionCapable(CarEngine eng, CarData data, out string types)
    {
        types = "";
        bool capable = false;
        try
        {
            var def = eng.definition;
            if (def != null)
            {
                var list = def.inductionTypes_;
                if (list != null && list.Count > 0)
                {
                    var sb = new StringBuilder();
                    int n = Math.Min(list.Count, 8);
                    for (int i = 0; i < n; i++)
                    {
                        var t = list[i];
                        if (i > 0) sb.Append(',');
                        sb.Append(t.ToString());
                        if (t != CarData.InductionType.NA) capable = true;
                    }
                    types = sb.ToString();
                }
            }
        }
        catch { }
        if (types.Length == 0)
        {
            types = S(() => data.inductionType.ToString(), "?");
        }
        try { if (data.inductionType != CarData.InductionType.NA) capable = true; } catch { }
        return capable;
    }

    /// <summary>
    /// Tuning progress f ∈ [0,1] from installed engine-part levels + forced induction.
    /// targetHP = stockHP + (maxHP - stockHP) * f.
    ///
    /// - Part progress = (level - StockLevel) / (FullLevel - StockLevel), clamped 0..1.
    /// - Weighted average over available power parts + forced induction (weight InductionWeight,
    ///   only when the engine supports forced induction).
    /// - Engine-part levels are 0/1 when stock, so a stock car gives f=0 and target=stockHP.
    /// - F131's native rawHP is buggy with TURBO (998 -> 729), so rawHP is NOT used by default;
    ///   only as optional assist (UseRawHpAssist).
    /// </summary>
    static TuningResult ComputeTuning(CarData data, CarEngine eng, int rawHP, bool swapped, string carId,
        float engineRawStock, float engineRawMax)
    {
        var tr = new TuningResult();
        int partMin = Plugin.PartLevelMin != null ? Plugin.PartLevelMin.Value : 0;
        int partMax = Plugin.PartLevelMax != null ? Plugin.PartLevelMax.Value : 3;
        if (partMax <= partMin) partMax = partMin + 1;
        int indMin = Plugin.IndLevelMin != null ? Plugin.IndLevelMin.Value : 1;
        int indMax = Plugin.IndLevelMax != null ? Plugin.IndLevelMax.Value : 3;
        if (indMax <= indMin) indMax = indMin + 1;
        float wInd = Plugin.InductionWeight != null ? Math.Max(0f, Plugin.InductionWeight.Value) : 4f;

        bool rotary = B(() => eng.isRotary);
        string indTypes;
        bool indCapable = IsInductionCapable(eng, data, out indTypes);
        tr.InductionCapable = indCapable;
        tr.IndTypes = indTypes;
        tr.IndWeight = indCapable ? wInd : 0f;

        float wFuel = Plugin.FuelTypeWeight != null ? Math.Max(0f, Plugin.FuelTypeWeight.Value) : 0f;
        var parts = new List<(string name, int lvl, float w, bool include)>
        {
            // Real v2 logs: FuelType stays 0 even on full-tune cars (not an upgradeable engine
            // part), so by default its weight is 0 and it is NOT in the denominator — otherwise
            // full tune could never reach f=1 / maxHP.
            ("FuelType", I(() => data.FuelTypeLevel), wFuel, wFuel > 0f),
            ("AirFilter", I(() => data.AirFilterLevel), 0.8f, true),
            ("ExhManifold", I(() => data.ExhManifoldLevel), 1.0f, true),
            ("Intake", I(() => data.IntakeLevel), 1.0f, true),
            ("SparkPlug", I(() => data.SparkPlugLevel), 0.8f, true),
            ("FuelSystem", I(() => data.FuelSystemLevel), 1.0f, true),
            ("EngineBlock", I(() => data.EngineBlockLevel), 1.0f, true),
            ("Camshaft", I(() => data.CamshaftLevel), 1.0f, true),
            ("Head", I(() => data.HeadLevel), 1.0f, true),
            ("Pistons", I(() => data.PistonsLevel), 1.0f, true),
            ("ECU", I(() => data.ECULevel), 1.0f, true),
            ("Radiator", I(() => data.RadiatorLevel), 0.25f, true),
            ("OilCooling", I(() => data.OilCoolingLevel), 0.25f, true),
            ("Intercooler", I(() => data.IntercoolerLevel), 0.5f, indCapable),
            ("RotaryPort", I(() => data.RotaryIntakePortLevel), 1.0f, rotary),
            ("RotaryRotors", I(() => data.RotaryRotorsLevel), 1.0f, rotary),
        };
        float score = 0f, den = 0f;
        var lsb = new StringBuilder(160);
        foreach (var p in parts)
        {
            if (lsb.Length > 0) lsb.Append(',');
            lsb.Append(p.name).Append('=').Append(p.lvl);
            if (!p.include) continue;
            score += p.w * NormLevel(p.lvl, partMin, partMax);
            den += p.w;
        }
        tr.Levels = lsb.ToString();
        tr.CoreScore = score;
        tr.CoreDen = den;
        tr.EnginePartsProgress = den > 0f ? score / den : 0f;

        // Forced induction progress: level progress OR ForcedInductionOutput_MAX progress.
        // IMPORTANT: a stock-turbo car (e.g. R35 / 993 RWB / CLS63 / EB110) already has
        // stock induction and non-zero FIMax at stock state. If current induction type equals
        // the engine's stock_inductionType, only an upgraded turbo/super LEVEL counts as a
        // modification; stock induction must contribute 0 so stock HP stays at the table value.
        // ---- forced induction mode / progress (v2.1) ----
        // Mode progress is strictly ordered at ANY level:
        //   TURBO       0.35 .. 0.55
        //   SUPERCHARGE 0.68 .. 0.85
        //   TURBO_TWIN  1.00 .. 1.00  (installed twin = full induction progress → full tune hits max)
        // Stock-induction cars (current mode == engine's authored stock mode): stock state = 0;
        // only a higher turbo/super LEVEL counts (indP = modeMax * levelP); FIMax is ignored
        // because stock-turbo engines already report non-zero FIMax at stock state.
        float fiMax = F(() => data.ForcedInductionOutput_MAX);
        tr.FIMax = fiMax;
        string ind = S(() => data.inductionType.ToString(), "NA");
        string stockInd = "";
        try
        {
            var d = eng.definition;
            if (d != null)
            {
                string dt = S(() => d.engineType_.ToString(), "");
                string ct = S(() => eng.engineType.ToString(), "");
                if (dt.Length > 0 && string.Equals(dt, ct, StringComparison.Ordinal))
                    stockInd = S(() => d.StockInduction.ToString(), "");
            }
        }
        catch { }
        if (stockInd.Length == 0) stockInd = S(() => eng.stock_inductionType.ToString(), "NA");
        tr.StockInd = stockInd;
        tr.IndMode = ind;
        bool indAftermarket = ind != "NA" && !string.Equals(ind, stockInd, StringComparison.Ordinal);
        tr.IndAftermarket = indAftermarket;

        float indBase = 0f, indMaxP = 0f;
        if (ind == "TURBO")
        {
            indBase = Plugin.TurboIndBase != null ? Plugin.TurboIndBase.Value : 0.35f;
            indMaxP = Plugin.TurboIndMax != null ? Plugin.TurboIndMax.Value : 0.55f;
        }
        else if (ind == "SUPERCHARGE")
        {
            indBase = Plugin.SuperchargeIndBase != null ? Plugin.SuperchargeIndBase.Value : 0.68f;
            indMaxP = Plugin.SuperchargeIndMax != null ? Plugin.SuperchargeIndMax.Value : 0.85f;
        }
        else if (ind == "TURBO_TWIN")
        {
            indBase = Plugin.TurboTwinIndBase != null ? Plugin.TurboTwinIndBase.Value : 1.0f;
            indMaxP = Plugin.TurboTwinIndMax != null ? Plugin.TurboTwinIndMax.Value : 1.0f;
        }
        indBase = Math.Max(0f, Math.Min(1f, indBase));
        indMaxP = Math.Max(indBase, Math.Min(1f, indMaxP));
        tr.IndBase = indBase;
        tr.IndMax = indMaxP;

        float indP = 0f, indRawP = 0f;
        if (ind != "NA")
        {
            float lvlP = 0f;
            if (ind == "TURBO" || ind == "TURBO_TWIN") lvlP = NormLevel(I(() => data.TurboLevel), indMin, indMax);
            else if (ind == "SUPERCHARGE") lvlP = NormLevel(I(() => data.SuperChargeLevel), indMin, indMax);
            if (indAftermarket)
            {
                float refV = Plugin.InductionFullRef != null ? Plugin.InductionFullRef.Value : 250f;
                float fiP = refV > 1f ? Math.Max(0f, Math.Min(1f, fiMax / refV)) : 0f;
                indRawP = Math.Max(lvlP, fiP);
                indP = indBase + (indMaxP - indBase) * indRawP;
            }
            else
            {
                // Stock induction: only the upgraded turbo/super level contributes.
                indRawP = lvlP;
                indP = indMaxP * indRawP;
            }
            indP = Math.Max(0f, Math.Min(1f, indP));
        }
        tr.IndP = indRawP;
        tr.InductionProgress = indP;
        tr.IndContribution = (indCapable && (den + wInd) > 0f) ? (wInd * indP) / (den + wInd) : 0f;

        // Raw HP progress relative to the engine's own stock/max (reference only by default).
        float rawP = 0f;
        if (engineRawMax > engineRawStock + 1f && rawHP > 0)
            rawP = Math.Max(0f, Math.Min(1f, (rawHP - engineRawStock) / (engineRawMax - engineRawStock)));
        tr.RawProgress = rawP;

        float f;
        if (Plugin.EnableTuning == null || !Plugin.EnableTuning.Value)
        {
            f = 0f;
        }
        else if (Plugin.UsePartLevels == null || Plugin.UsePartLevels.Value)
        {
            float total = score + (indCapable ? wInd * indP : 0f);
            float totalDen = den + (indCapable ? wInd : 0f);
            f = totalDen > 0f ? total / totalDen : 0f;
            if (Plugin.UseRawHpAssist != null && Plugin.UseRawHpAssist.Value && rawP > 0f)
            {
                float assist = rawP * (Plugin.RawHpAssistWeight != null ? Plugin.RawHpAssistWeight.Value : 0.6f);
                if (assist > f) { f = assist; tr.UsedRawAssist = true; }
            }
        }
        else
        {
            f = rawP;
        }

        if (!swapped)
        {
            string tier = Plugin.GetTier(carId);
            float tw = Plugin.GetTierWeight(tier);
            tr.TierWeight = tw;
            if (Math.Abs(tw - 1f) > 0.0001f) f *= tw;
        }
        tr.F = Math.Max(0f, Math.Min(1f, f));
        return tr;
    }

    // ---------------------------------------------------------------- calibration (setCar_power postfix)

    static void SkipOnce(CarData data, int saveID, string key, string msg)
    {
        // Log once per (key, saveID), never per spawned CarData instance: keeps
        // vanilla / AI / preview cars from spamming the log.
        Log.Once("skip_" + key + "_" + saveID, $"[spec] skip ({key}) saveID={saveID}: {msg}");
    }

    static void ApplyCore(CarData data, string trigger)
    {
        CarLocalCustom car = null;
        try { car = data.carLocal; } catch { }
        if (car == null) { try { car = data.GetComponent<CarLocalCustom>(); } catch { } }
        if (car == null) car = _hintCar;
        if (car == null) return;

        int saveID = I(() => car.carLocal_saveID);
        string carId = LookupCarId(saveID);
        if (carId == null)
        {
            SkipOnce(data, saveID, "unmapped", $"saveID={saveID} is not in owned_custom_cars.json");
            return;
        }
        if (Plugin.IsExcluded(carId))
        {
            SkipOnce(data, saveID, "excluded", $"car={carId} is excluded by [General] ExcludedCars (keep original tuning/physics)");
            return;
        }
        int tableHp = Plugin.GetStockHp(carId);
        if (tableHp <= 0)
        {
            SkipOnce(data, saveID, "notable", $"carId={carId} has no >0 entry in [Spec] (disabled)");
            return;
        }

        CarEngine eng = null;
        try { eng = data.carEngine; } catch { }
        if (eng == null) { SkipOnce(data, saveID, "noengine", $"carId={carId}: carEngine is null"); return; }

        int rawHP = I(() => data.carHP);
        int minRaw = Plugin.MinRawHp != null ? Math.Max(1, Plugin.MinRawHp.Value) : 30;
        if (rawHP < minRaw)
        {
            SkipOnce(data, saveID, "lowhp", $"carId={carId}: raw carHP={rawHP} < MinRawHp={minRaw}; waiting for engine init");
            return;
        }

        var probe = DetectSwap(car, eng);

        // State (created here because the torque-curve cache lives on it; v2.1).
        long now = Now;
        SpecState st;
        if (!States.TryGetValue(data.Pointer, out st) || st == null)
        {
            st = new SpecState { DataPtr = data.Pointer, FirstSeenMs = now };
            States[data.Pointer] = st;
        }
        if (!string.Equals(st.CarId, carId, StringComparison.OrdinalIgnoreCase) || st.SaveID != saveID)
        {
            st.CarId = carId;
            st.SaveID = saveID;
            st.CurveOrig = null;
            st.CurveEngPtr = 0;
            st.CurveOrigPeak = 0f;
            st.CurveApplied = 0f;
        }

        // Engine spec snapshots (read before any scaling writes)
        float defStock = F(() => { var d = eng.definition; return d != null ? d.StockHorsepower : 0f; });
        float defMax = F(() => { var d = eng.definition; return d != null ? d.MaxHorsepower : 0f; });
        float engStock = F(() => eng.stockHP);
        float engMax = F(() => eng.maxPower_HP);
        float engMaxTQ = F(() => eng.maxPower_engineTQ);
        bool defOk = probe.DefType.Length > 0 && string.Equals(probe.DefType, probe.CurType, StringComparison.Ordinal);

        float rawStockRef = defOk && defStock > 0f ? defStock : (engStock > 0f ? engStock : 0f);
        float rawMaxRef = defOk && defMax > 0f ? defMax : (engMax > 0f ? engMax : 0f);

        int cap = Plugin.MaxTunedCap != null ? Plugin.MaxTunedCap.Value : 1800;
        if (cap < 100) cap = 1800;

        // Optional: refresh part levels before computing f (see config comment).
        if (Plugin.RefreshPartsBeforeTuning != null && Plugin.RefreshPartsBeforeTuning.Value)
        {
            try { data.getCar_engineGetParts(null, false); } catch { }
        }

        // ---- tuning growth f ∈ [0,1] from engine part levels + forced induction ----
        var tr = ComputeTuning(data, eng, rawHP, probe.Swapped, carId, rawStockRef, rawMaxRef);
        float f = (Plugin.EnableTuning != null && Plugin.EnableTuning.Value) ? tr.F : 0f;

        // ---- resolve target HP ----
        string source;
        string targetNote = "";
        float targetF;
        int stockShown;
        int maxShown;
        if (!probe.Swapped)
        {
            int maxTable = Plugin.GetMaxHp(carId);
            if (maxTable <= 0) maxTable = tableHp;
            int maxCapped = Math.Min(maxTable, cap);
            if (maxCapped < tableHp) maxCapped = tableHp;
            stockShown = tableHp;
            maxShown = maxCapped;
            targetF = tableHp + (maxCapped - tableHp) * f;
            source = f > 0.0001f ? "stock+tuning" : "stock-table";
            int fPct = (int)Math.Round(f * 100f);
            string tierLabel = Plugin.GetTier(carId);
            targetNote = $"stock={tableHp} max={maxCapped} f={Fmt(f)}({fPct}%) tier={tierLabel}" + (Math.Abs(tr.TierWeight - 1f) > 0.0001f ? "*" + Fmt(tr.TierWeight) : "");
            if (tableHp > cap)
                WarnOnce("stockcap_" + carId, $"[spec] {carId}: table stock {tableHp} > MaxTunedCap {cap}; target will be clamped to {cap}.");
        }
        else
        {
            string mode = S(() => Plugin.SwappedPowerSource.Value, "Stock").Trim();
            stockShown = (int)Math.Round(rawStockRef > 0f ? rawStockRef : rawHP);
            maxShown = (int)Math.Round(rawMaxRef > 0f ? rawMaxRef : rawHP);
            if (string.Equals(mode, "Computed", StringComparison.OrdinalIgnoreCase))
            {
                targetF = rawHP;
                source = "swapped-computed";
                targetNote = "engine's own current HP (clamp only)";
            }
            else if (string.Equals(mode, "Max", StringComparison.OrdinalIgnoreCase))
            {
                float m = defOk && defMax > 0f ? defMax : (engMax > 0f ? engMax : (defMax > 0f ? defMax : rawHP));
                targetF = m;
                source = "swapped-max";
                targetNote = $"engineMax={Fmt(m)} (defType={probe.DefType})";
            }
            else
            {
                float baseF = defOk && defStock > 0f ? defStock : (engStock > 0f ? engStock : (defStock > 0f ? defStock : rawHP));
                float maxF = defOk && defMax > 0f ? defMax : (engMax > 0f ? engMax : (defMax > 0f ? defMax : 0f));
                if (maxF <= baseF)
                {
                    float mult = Plugin.SwappedFallbackMaxMult != null ? Math.Max(1.05f, Plugin.SwappedFallbackMaxMult.Value) : 1.6f;
                    maxF = baseF * mult;
                }
                bool tuneSwap = Plugin.SwappedEngineTuning != null && Plugin.SwappedEngineTuning.Value;
                float useF = tuneSwap ? f : 0f;
                float maxCapped = Math.Min(maxF, cap);
                if (maxCapped < baseF) maxCapped = baseF;
                stockShown = (int)Math.Round(baseF);
                maxShown = (int)Math.Round(maxCapped);
                targetF = baseF + (maxCapped - baseF) * useF;
                source = tuneSwap ? "swapped-stock+tuning" : "swapped-stock";
                targetNote = $"engineStock={Fmt(baseF)} engineMax={Fmt(maxCapped)} f={Fmt(useF)}({(int)Math.Round(useF * 100f)}%)";
            }
        }
        int targetHP = (int)Math.Round(targetF);
        if (targetHP > cap) targetHP = cap;
        if (targetHP < 1) targetHP = 1;

        // Ratio
        float r = (float)((double)targetHP / (double)rawHP);
        float minR = Plugin.MinRatio != null ? Plugin.MinRatio.Value : 0.1f;
        float maxR = Plugin.MaxRatio != null ? Plugin.MaxRatio.Value : 10f;
        if (minR <= 0f) minR = 0.1f;
        if (maxR < minR) maxR = minR + 1f;
        float rClamped = Math.Max(minR, Math.Min(maxR, r));
        if (Math.Abs(rClamped - r) > 0.0001f)
        {
            WarnOnce("rclamp_" + carId, $"[spec] {carId}: ratio {Fmt(r)} outside [{Fmt(minR)}, {Fmt(maxR)}]; clamped to {Fmt(rClamped)} (rawHP={rawHP}, target={targetHP})");
            r = rClamped;
        }
        bool scaled = Math.Abs(r - 1f) > 0.0005f;

        // Raw field snapshot
        float rawLow = F(() => data.carHPlow);
        float rawOg = F(() => data.ogEngineTQ);
        float rawStat = F(() => data.engineCustomizationStaticTorque);
        var curve = GetCurve(eng);
        float rawPeak = CurvePeak(curve);
        int keys = CurveKeyCount(curve);

        // Optional per-car stock torque target (Nm) for donor cars whose torque curve is wrong.
        // Overrides static torque + torque curve + ogEngineTQ; torque scales linearly with HP.
        float torqueBase = Plugin.GetStockTorque(carId);
        bool hasTorqueOverride = torqueBase > 0f;
        float torqueTarget = 0f;
        float torqueCurveDesired = r;
        if (hasTorqueOverride)
        {
            float stockForTq = stockShown > 0 ? stockShown : rawHP;
            torqueTarget = torqueBase * (targetHP / (float)Math.Max(1, stockForTq));
            float rccTqMax = 0f;
            try { var rr = data.rcc; if (rr != null) rccTqMax = rr.engineTorqueMax; } catch { }
            float rawTqEst = rawPeak * (rccTqMax > 0f ? rccTqMax : 1000f) / 10f;
            if (rawTqEst > 1f)
                torqueCurveDesired = Math.Max(0.05f, Math.Min(10f, torqueTarget / rawTqEst));
        }

        // ---- torque curve scaling (v2.1) ----
        // Cache the engine's ORIGINAL curve and always write orig × desiredRatio. v2 real logs
        // showed R35's curve peak compounding 1.07 -> 3.7 -> ... -> 636 because setCar_power
        // there does not reset engineTqCurve and the postfix multiplied whatever it saw.
        bool curveScaled = false;
        float newPeak = rawPeak;
        float curveOrigPeak = rawPeak;
        float curveApplied = 0f;
        bool scaleCurveCfg = Plugin.ScaleTorqueCurve != null && Plugin.ScaleTorqueCurve.Value;
        if (scaleCurveCfg && curve != null && rawPeak > 0f)
        {
            long engPtr = 0;
            try { engPtr = eng.Pointer.ToInt64(); } catch { }
            bool cacheOk = st.CurveOrig != null && st.CurveEngPtr == engPtr && st.CurveOrigPeak > 0f;
            if (!cacheOk)
            {
                var copy0 = CopyCurve(curve);
                if (copy0 != null)
                {
                    st.CurveOrig = copy0;
                    st.CurveOrigPeak = rawPeak;
                    st.CurveEngPtr = engPtr;
                    st.CurveApplied = 0f;
                }
            }
            if (st.CurveOrig != null)
            {
                float origPeak = st.CurveOrigPeak;
                float applied = st.CurveApplied;
                bool shapeSame = CurveShapeSame(curve, st.CurveOrig);
                // Primary: key-by-key match. Fallback: same key times + matching peak (protects
                // against Unity normalising tangents, which must never be mistaken for an
                // external reshape — that would re-introduce compounding).
                // Reset (game restored the original curve) takes precedence over chain when the
                // curve exactly equals the original but our applied factor is far from 1.
                bool resetExact = CurveMatches(curve, st.CurveOrig, 1f, 0.01f);
                bool chainExact = applied > 0f && CurveMatches(curve, st.CurveOrig, applied, 0.05f);
                bool chainPeakTight = applied > 0f && shapeSame && Math.Abs(rawPeak - origPeak * applied) <= Math.Max(0.03f, origPeak * applied * 0.03f);
                bool chainPeak = applied > 0f && shapeSame && Math.Abs(rawPeak - origPeak * applied) <= Math.Max(0.5f, origPeak * applied * 0.12f);
                bool resetPeakTight = shapeSame && Math.Abs(rawPeak - origPeak) <= Math.Max(0.03f, origPeak * 0.03f);
                bool reset = resetExact || (resetPeakTight && Math.Abs(applied - 1f) > 0.08f && !chainExact && !chainPeakTight);
                bool chain = !reset && (chainExact || chainPeakTight || chainPeak);
                if (!chain && !reset)
                {
                    // External change (game/other plugin reshaped the curve): adopt current as base.
                    var copy1 = CopyCurve(curve);
                    if (copy1 != null)
                    {
                        st.CurveOrig = copy1;
                        st.CurveOrigPeak = rawPeak;
                        st.CurveEngPtr = engPtr;
                        st.CurveApplied = 0f;
                        origPeak = rawPeak;
                        applied = 0f;
                    }
                }
                float desired = Math.Max(0.05f, Math.Min(10f, hasTorqueOverride ? torqueCurveDesired : r));
                if (chain)
                {
                    if (Math.Abs(desired - applied) > 0.0005f)
                    {
                        float peakAfter;
                        if (WriteScaledCurve(eng, st.CurveOrig, st.CurveOrigPeak, desired, out peakAfter))
                        {
                            curveScaled = true;
                            newPeak = peakAfter;
                            st.CurveApplied = desired;
                        }
                        else newPeak = rawPeak;
                    }
                    else newPeak = rawPeak;
                }
                else if (reset)
                {
                    if (Math.Abs(desired - 1f) > 0.0005f)
                    {
                        float peakAfter;
                        if (WriteScaledCurve(eng, st.CurveOrig, st.CurveOrigPeak, desired, out peakAfter))
                        {
                            curveScaled = true;
                            newPeak = peakAfter;
                            st.CurveApplied = desired;
                        }
                        else newPeak = rawPeak;
                    }
                    else
                    {
                        newPeak = rawPeak;
                        st.CurveApplied = 1f; // curve is currently the original; treat as base×1
                    }
                }
                else
                {
                    // Fresh/adopted base: orig == current, applied == 0.
                    if (Math.Abs(desired - 1f) > 0.0005f)
                    {
                        float peakAfter;
                        if (WriteScaledCurve(eng, st.CurveOrig, st.CurveOrigPeak, desired, out peakAfter))
                        {
                            curveScaled = true;
                            newPeak = peakAfter;
                            st.CurveApplied = desired;
                        }
                        else newPeak = rawPeak;
                    }
                    else
                    {
                        newPeak = rawPeak;
                        st.CurveApplied = 0f;
                    }
                }
                curveOrigPeak = st.CurveOrigPeak;
                curveApplied = st.CurveApplied;
            }
        }

        // Planned calibrated values
        float tStat = (Plugin.ScaleStaticTorque != null && Plugin.ScaleStaticTorque.Value && scaled && rawStat > 0f) ? rawStat * r : rawStat;
        // ogEngineTQ is the engine's spec peak torque (equals maxPower_engineTQ in logs, e.g.
        // 3000 for F131, unaffected by parts/turbo). Default: restore it to that spec value
        // (undoing any framework mount scaling); only scale it when ScaleOgTorque=true.
        float tOg;
        if (Plugin.ScaleOgTorque != null && Plugin.ScaleOgTorque.Value && scaled && rawOg > 0f)
            tOg = rawOg * r;
        else
            tOg = engMaxTQ > 0f ? engMaxTQ : rawOg;
        if (hasTorqueOverride)
        {
            tStat = torqueTarget;
            tOg = torqueTarget;
        }

        // Write absolute calibrated values
        try { data.carHP = targetHP; } catch { }
        try { if (tStat > 0f) data.engineCustomizationStaticTorque = tStat; } catch { }
        try { if (tOg > 0f) data.ogEngineTQ = tOg; } catch { }

        if (Plugin.ScaleRccEngineTorqueMax != null && Plugin.ScaleRccEngineTorqueMax.Value && scaled)
        {
            try { var rcc = data.rcc; if (rcc != null && rcc.engineTorqueMax > 0f) rcc.engineTorqueMax *= r; } catch { }
        }

        // Update state (st was created above for the torque-curve cache)
        st.CarId = carId;
        st.SaveID = saveID;
        st.EngineType = probe.CurType;
        st.DefType = probe.DefType;
        st.Origin0 = probe.Origin0;
        st.OriginEngines = probe.OriginEngines;
        st.OracleOk = probe.OracleOk;
        st.Oracle = probe.Oracle;
        st.TypeDiff = probe.TypeDiff;
        st.Swapped = probe.Swapped;
        st.Source = source;
        st.TargetHP = targetHP;
        st.StockHP = stockShown;
        st.MaxHP = maxShown;
        st.F = f;
        st.Tier = Plugin.GetTier(carId);
        st.TargetWeight = Plugin.GetWeight(carId);
        st.LevelsLog = tr.Levels;
        st.TuningLog = $"f={Fmt(f)} core={Fmt(tr.EnginePartsProgress)} indMode={tr.IndMode} indAftermarket={tr.IndAftermarket} indP={Fmt(tr.IndP)} indBase={Fmt(tr.IndBase)} indMax={Fmt(tr.IndMax)} indEff={Fmt(tr.InductionProgress)} indContrib={Fmt(tr.IndContribution)} rawF={Fmt(tr.RawProgress)} engRef={Fmt(rawStockRef)}->{Fmt(rawMaxRef)} indCapable={tr.InductionCapable} indTypes=[{tr.IndTypes}] stockInd={tr.StockInd} fiMax={Fmt(tr.FIMax)} tierW={Fmt(tr.TierWeight)}";
        st.TargetLow = 0f;
        st.TargetStatTQ = tStat;
        st.TargetOgTQ = tOg;
        st.Ratio = r;
        st.RawHP = rawHP;
        st.RawLow = rawLow;
        st.RawStatTQ = rawStat;
        st.RawOgTQ = rawOg;
        st.RawCurvePeak = rawPeak;
        st.TargetCurvePeak = newPeak;
        st.RawCurveKeys = keys;
        st.Sig = MakeSig(carId, saveID, eng, data);
        st.LastAttemptSig = st.Sig;
        st.LastSeenMs = now;
        st.LastCalibMs = now;
        st.Attempts = 0;
        st.LastSkip = "";
        _lastActive = st;

        // Log
        string ind = S(() => data.inductionType.ToString(), "?");
        int tl = I(() => data.TurboLevel);
        int sl = I(() => data.SuperChargeLevel);
        var sb = new StringBuilder(480);
        sb.Append("[spec] calib car=").Append(carId).Append(" save=").Append(saveID).Append(" trigger=").Append(trigger);
        sb.Append(" engine=").Append(probe.CurType).Append(" def=").Append(probe.DefType);
        sb.Append(" origin0=").Append(probe.Origin0.Length > 0 ? probe.Origin0 : "?").Append(" originEngines=[").Append(probe.OriginEngines).Append(']');
        sb.Append(" oracle=").Append(probe.OracleOk ? probe.Oracle.ToString() : "ERR(" + probe.OracleErr + ")").Append(" typeDiff=").Append(probe.TypeDiff).Append(" detect=").Append(probe.Decision);
        sb.Append(" -> ").Append(probe.Swapped ? "SWAPPED" : "STOCK").Append(" source=").Append(source).Append(" target=").Append(targetHP);
        if (targetNote.Length > 0) sb.Append(" (").Append(targetNote).Append(')');
        sb.Append(" | rawHP=").Append(rawHP).Append(" rawStatTQ=").Append(Fmt(rawStat)).Append(" rawOgTQ=").Append(Fmt(rawOg)).Append(" rawLow=").Append(Fmt(rawLow));
        sb.Append(" rawCurvePeak=").Append(Fmt(rawPeak)).Append("(keys=").Append(keys).Append(",orig=").Append(Fmt(curveOrigPeak)).Append(",applied=").Append(Fmt(curveApplied)).Append(')');
        sb.Append(" | r=").Append(Fmt(r)).Append(scaled ? "" : " (no scaling)");
        sb.Append(" -> carHP=").Append(targetHP).Append(" statTQ=").Append(Fmt(tStat)).Append(" ogTQ=").Append(Fmt(tOg)).Append(" curvePeak=").Append(Fmt(newPeak));
        if (curveScaled) sb.Append(" (curve x").Append(Fmt(r)).Append(')');
        sb.Append(" | ind=").Append(ind).Append(" TL=").Append(tl).Append(" SL=").Append(sl);
        string logKey = carId + "|" + targetHP + "|" + rawHP + "|" + probe.CurType + "|" + probe.Swapped + "|" + (int)Math.Round(r * 1000f) + "|" + tl + "|" + sl + "|" + ind + "|" + (int)Math.Round(f * 1000f) + "|" + tr.Levels;
        if (!string.Equals(st.LastLogKey, logKey, StringComparison.Ordinal) || now - st.LastLogMs > 3000)
        {
            st.LastLogKey = logKey;
            st.LastLogMs = now;
            Log.Info(sb.ToString());
            Log.Info($"[spec] tuning car={carId} save={saveID} tier={st.Tier} target={targetHP} stock={stockShown} max={maxShown} | {st.TuningLog} | levels=[{tr.Levels}]");
        }
        else
        {
            Log.Debug(sb.ToString());
        }

        if (probe.OracleOk && !probe.Oracle && probe.TypeDiff)
            WarnOnce("oracleDiff_" + carId, $"[spec] {carId}: HasAlreadySwapped=False but engine={probe.CurType} != origin0={probe.Origin0}; treated as SWAPPED ({probe.Decision}). Set SwapDetection=OracleOnly to trust oracle.");
        if (!probe.OracleOk)
            WarnOnce("oracleErr_" + carId, $"[spec] {carId}: EngineSwapBrowse.HasAlreadySwapped failed ({probe.OracleErr}); using engineType vs origin0 fallback (typeDiff={probe.TypeDiff}).");

        if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
        {
            Log.Info($"[spec] debug car={carId}: engStockHP={Fmt(engStock)} engMaxHP={Fmt(engMax)} engMaxTQ={Fmt(engMaxTQ)} defStockHP={Fmt(defStock)} defMaxHP={Fmt(defMax)} rawPeak={Fmt(rawPeak)} newPeak={Fmt(newPeak)} rccTQmax={Fmt(F(() => data.rcc.engineTorqueMax))} rccMaxSpd={Fmt(F(() => data.rcc.maxspeed))} ogMaxSpeed={Fmt(F(() => data.ogMaxSpeed))} rawCarHP={rawHP} carHPNow={I(() => data.carHP)}");
        }
    }
}
