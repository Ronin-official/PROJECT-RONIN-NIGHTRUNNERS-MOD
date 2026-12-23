using System;
using System.Globalization;
using System.Text;

namespace Ronin.ForcedInductionUnlock;

/// <summary>
/// 强制进气 apply 诊断：只读字段/只读列表/只读 findPartType，不修改任何 native 对象。
/// 用于定位“切了模式但动力/零件没变”是哪一步没生效。
/// </summary>
internal static class ApplyDiag
{
    public static string Snapshot(CarLocalCustom car, string stage, bool includeParts = true)
    {
        var sb = new StringBuilder(512);
        sb.Append(stage).Append(": ");

        if (car == null)
        {
            sb.Append("car=null");
            return sb.ToString();
        }

        try
        {
            sb.Append("car=").Append(car.carName ?? "?").Append('/').Append(car.carLocal_saveID).Append(' ');
        }
        catch { sb.Append("car=? "); }

        CarData data = null;
        try { data = car.carData; } catch { }
        if (data == null)
        {
            sb.Append("carData=null");
            return sb.ToString();
        }

        Append(sb, "ind", () => data.inductionType.ToString());
        Append(sb, "TurboLevel", () => data.TurboLevel.ToString());
        Append(sb, "SuperLevel", () => data.SuperChargeLevel.ToString());
        Append(sb, "FIOut", () => F(data.ForcedInductionOutput));
        Append(sb, "FIMax", () => F(data.ForcedInductionOutput_MAX));
        Append(sb, "carHP", () => data.carHP.ToString());
        Append(sb, "carHPlow", () => F(data.carHPlow));
        Append(sb, "ogTQ", () => F(data.ogEngineTQ));
        Append(sb, "statTQ", () => F(data.engineCustomizationStaticTorque));

        CarEngine eng = null;
        try { eng = data.carEngine; } catch { }
        if (eng != null)
        {
            Append(sb, "engType", () => eng.engineType.ToString());
            Append(sb, "stockInd", () => eng.stock_inductionType.ToString());
            Append(sb, "engMaxHP", () => F(eng.maxPower_HP));
            Append(sb, "engMaxTQ", () => F(eng.maxPower_engineTQ));
            Append(sb, "engStockHP", () => F(eng.stockHP));
            Append(sb, "FIMod", () => F(eng.forcedInductionModifier));
            Append(sb, "stockTurboPwr", () => F(eng.stockTurboPower));
            Append(sb, "curveLen", () => { var c = eng.engineTqCurve; return c != null ? c.length.ToString() : "null"; });
            AppendDefinition(sb, eng);
        }
        else
        {
            sb.Append("eng=null ");
        }

        if (includeParts) AppendParts(sb, car);
        return sb.ToString();
    }

    static void AppendDefinition(StringBuilder sb, CarEngine eng)
    {
        try
        {
            var def = eng.definition;
            if (def == null)
            {
                sb.Append("def=null ");
                return;
            }

            Append(sb, "defType", () => def.engineType_.ToString());
            Append(sb, "defStockInd", () => def.StockInduction.ToString());
            Append(sb, "defStockTurbo", () => F(def.StockTurboPower));

            // 只读遍历 EngineDefinition.inductionTypes_（List<InductionType>）——不 Clear/Add，不修改。
            try
            {
                var list = def.inductionTypes_;
                if (list == null)
                {
                    sb.Append("defIndTypes=null ");
                    return;
                }
                int n = list.Count;
                sb.Append("defIndTypes=[");
                for (int i = 0; i < n; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(list[i].ToString());
                }
                sb.Append("] ");
            }
            catch (Exception e)
            {
                sb.Append("defIndTypes=ERR(").Append(e.GetType().Name).Append(") ");
            }
        }
        catch (Exception e)
        {
            sb.Append("def=ERR(").Append(e.GetType().Name).Append(") ");
        }
    }

    static void AppendParts(StringBuilder sb, CarLocalCustom car)
    {
        try
        {
            sb.Append("parts[");
            AppendPart(sb, car, CarPart.PartType.eng_turbo, "turbo");
            AppendPart(sb, car, CarPart.PartType.eng_twinTurbo, "twin");
            AppendPart(sb, car, CarPart.PartType.eng_supercharger, "super");
            AppendPart(sb, car, CarPart.PartType.eng_intercooler, "ic");
            AppendPart(sb, car, CarPart.PartType.eng_exhaustManifold, "exhMani");
            AppendPart(sb, car, CarPart.PartType.eng_airFilter, "airFilter");
            sb.Append("] ");
        }
        catch (Exception e)
        {
            sb.Append("parts=ERR(").Append(e.GetType().Name).Append(") ");
        }
    }

    // 输出 any/active：any = 包含 inactive 变体是否存在；active = 当前激活的零件是否存在。
    static void AppendPart(StringBuilder sb, CarLocalCustom car, CarPart.PartType pt, string name)
    {
        try
        {
            bool any = false, active = false;
            try { any = car.findPartType(pt, true); } catch { }
            try { active = any && car.findPartType(pt, false); } catch { }
            sb.Append(name).Append('=').Append(any ? 'Y' : 'N').Append('/').Append(active ? 'Y' : 'N').Append(' ');
        }
        catch
        {
            sb.Append(name).Append("=? ");
        }
    }

    static void Append(StringBuilder sb, string key, Func<string> get)
    {
        sb.Append(key).Append('=');
        try
        {
            var v = get();
            sb.Append(v ?? "null");
        }
        catch (Exception e)
        {
            sb.Append("ERR(").Append(e.GetType().Name).Append(')');
        }
        sb.Append(' ');
    }

    static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
