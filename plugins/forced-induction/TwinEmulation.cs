using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ronin.ForcedInductionUnlock;

/// <summary>
/// v3 可选“模拟双涡轮”：引擎不支持 TURBO_TWIN 但支持 TURBO 时，
/// 实际写 TURBO（走引擎支持的路径），再在每次 setCar_power 之后按倍率放大功率/扭矩。
/// 默认关闭（EmulateTwinTurbo=false）；标记仅存在于当前会话（重载后需重新选择 TWIN）。
/// </summary>
internal static class TwinEmulation
{
    static readonly HashSet<IntPtr> Marked = new HashSet<IntPtr>();

    public static void Set(CarData data, bool on)
    {
        if (data == null) return;
        try
        {
            var p = data.Pointer;
            if (on) Marked.Add(p);
            else Marked.Remove(p);
        }
        catch { }
    }

    public static bool IsMarked(CarData data)
    {
        if (data == null) return false;
        try { return Marked.Contains(data.Pointer); }
        catch { return false; }
    }

    public static void Scale(CarData data)
    {
        if (data == null) return;
        if (!Plugin.EmulateTwinTurbo.Value) return;

        double mult = Plugin.EmulateTwinMultiplier.Value;
        if (double.IsNaN(mult) || mult <= 1.0001) return;
        mult = Math.Max(1.05, Math.Min(1.6, mult));
        float f = (float)mult;

        int oldHP = -1;
        float oldOgTQ = 0f, oldStatTQ = 0f;
        try { oldHP = data.carHP; oldOgTQ = data.ogEngineTQ; oldStatTQ = data.engineCustomizationStaticTorque; } catch { }

        try { if (data.carHP > 0) data.carHP = (int)Math.Round(data.carHP * mult); } catch { }
        try { if (data.carHPlow > 0f) data.carHPlow *= f; } catch { }
        try { if (data.ogEngineTQ > 0f) data.ogEngineTQ *= f; } catch { }
        try { if (data.engineCustomizationStaticTorque > 0f) data.engineCustomizationStaticTorque *= f; } catch { }

        // 引擎扭矩曲线是真正影响加速的地方（参考 nr-ferrari-fix 的做法）。
        try
        {
            var eng = data.carEngine;
            if (eng != null)
            {
                var curve = eng.engineTqCurve;
                if (curve != null)
                {
                    var keys = curve.keys;
                    if (keys != null && keys.Length > 0)
                    {
                        for (int i = 0; i < keys.Length; i++)
                        {
                            var k = keys[i];
                            k.value *= f;
                            keys[i] = k;
                        }
                        eng.engineTqCurve = new AnimationCurve(keys);
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Once("emulCurve", "[fi] twin emulation curve scaling failed: " + e.Message);
        }

        try
        {
            Log.Once("emulScale_" + data.Pointer,
                $"[fi] twin emulation x{mult:0.###}: carHP {oldHP}->{TryGet(() => data.carHP.ToString())}, ogTQ {oldOgTQ:0.##}->{TryGet(() => data.ogEngineTQ.ToString("0.##"))}, statTQ {oldStatTQ:0.##}->{TryGet(() => data.engineCustomizationStaticTorque.ToString("0.##"))}.");
        }
        catch { }
    }

    static string TryGet(Func<string> f)
    {
        try { return f(); } catch { return "?"; }
    }
}
