using PlanetJem.Customization;

namespace Ronin.CarSpecCalibrate;

/// <summary>
/// Harmony postfix entry points. Every callback is wrapped in try/catch so a
/// calibration problem can never break the game's own update/power logic.
/// </summary>
internal static class PowerPatches
{
    public static void SetCarPowerPrefix(CarData __instance)
    {
        try { Calibrator.OnSetCarPowerPrefix(); } catch { }
    }

    public static void SetCarPowerPostfix(CarData __instance)
    {
        try { Calibrator.OnSetCarPower(__instance); } catch { }
    }

    public static void PowerOutputPostfix(CarData __instance, CarPart overWritePart, bool useShoppingCartParts, ref int __result)
    {
        try { Calibrator.OnPowerOutputGetter(__instance, overWritePart, useShoppingCartParts, ref __result); } catch { }
    }

    public static void TorquePostfix(CarData __instance, float carHP, ref int __result)
    {
        try { Calibrator.OnTorqueGetter(__instance, carHP, ref __result); } catch { }
    }

    public static void CarLocalUpdatePostfix(CarLocalCustom __instance)
    {
        try { Calibrator.OnCarUpdate(__instance); } catch { }
    }

    public static void CarDataUpdatePostfix(CarData __instance)
    {
        try
        {
            if (__instance == null) return;
            var car = __instance.carLocal;
            if (car == null) return;
            Calibrator.OnCarUpdate(car);
        }
        catch { }
    }

    public static void UpdateCarSpecPostfix(customization_storageUI __instance)
    {
        try { Calibrator.OnUpdateCarSpec(__instance); } catch { }
    }
}
