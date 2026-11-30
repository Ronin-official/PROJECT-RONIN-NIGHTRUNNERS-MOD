using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.NoPlate
{
    /// <summary>
    /// 隐藏车牌：扫描玩家车下的 renderer，按名字/材质名匹配 numberPlate。
    /// F2 菜单或 cfg 控制；关掉会恢复显示。
    /// </summary>
    [BepInPlugin(Guid, "NR No Plate", "0.1.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrnoplate";
        public static BepInEx.Logging.ManualLogSource L;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Target;      // Front / Rear / Both
        public static ConfigEntry<float> ScanSeconds;
        public static ConfigEntry<bool> Verbose;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("Plate", "Enabled", true, "隐藏车牌");
            Target = Config.Bind("Plate", "Target", "Front", "Front / Rear / Both");
            ScanSeconds = Config.Bind("Plate", "ScanSeconds", 1.0f, "扫描间隔（秒）");
            Verbose = Config.Bind("Plate", "Verbose", true, "首次匹配写日志");

            try
            {
                var h = new Harmony(Guid);
                h.CreateClassProcessor(typeof(Driver)).Patch();
                L.LogInfo("[noplate] loaded, target=" + Target.Value);
            }
            catch (Exception e) { L.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(RCC_CarControllerV3), "FixedUpdate")]
    internal static class Driver
    {
        static float _nextScan;
        static readonly List<Renderer> _hidden = new List<Renderer>();
        static bool _logged;

        static void Postfix()
        {
            try
            {
                if (Time.unscaledTime < _nextScan) return;
                _nextScan = Time.unscaledTime + Mathf.Max(0.2f, Plugin.ScanSeconds.Value);

                var gc = GodConstant.Instance;
                var pc = gc != null ? gc.playerCar : null;

                if (pc == null || !Plugin.Enabled.Value)
                {
                    Restore();
                    return;
                }

                Scan(pc.transform);
            }
            catch { }
        }

        static void Scan(Transform root)
        {
            try
            {
                string target = (Plugin.Target.Value ?? "Front").Trim();
                bool wantFront = target.Equals("Front", StringComparison.OrdinalIgnoreCase) || target.Equals("Both", StringComparison.OrdinalIgnoreCase);
                bool wantRear = target.Equals("Rear", StringComparison.OrdinalIgnoreCase) || target.Equals("Both", StringComparison.OrdinalIgnoreCase);
                if (target.Equals("Both", StringComparison.OrdinalIgnoreCase)) { wantFront = true; wantRear = true; }

                var all = root.GetComponentsInChildren<Renderer>(true);
                if (all == null) return;

                for (int i = 0; i < all.Length; i++)
                {
                    var r = all[i];
                    if (r == null) continue;
                    if (!IsPlate(r, out bool isFront)) continue;

                    bool shouldHide = (isFront && wantFront) || (!isFront && wantRear);
                    if (!shouldHide) continue;

                    if (r.enabled)
                    {
                        r.enabled = false;
                        if (!_hidden.Contains(r)) _hidden.Add(r);
                        if (!_logged && Plugin.Verbose.Value)
                        {
                            _logged = true;
                            Plugin.L?.LogInfo("[noplate] hid " + r.gameObject.name + (isFront ? " (front)" : " (rear/unknown)"));
                        }
                    }
                }
            }
            catch { }
        }

        static bool IsPlate(Renderer r, out bool isFront)
        {
            isFront = false;
            try
            {
                string n = r.gameObject.name ?? "";
                if (n.IndexOf("numberplate", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    isFront = n.IndexOf("front", StringComparison.OrdinalIgnoreCase) >= 0;
                    return true;
                }

                var mats = r.sharedMaterials;
                if (mats == null) return false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null) continue;
                    string mn = m.name ?? "";
                    if (mn.IndexOf("numberplate", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string obj = r.gameObject.name ?? "";
                        isFront = obj.IndexOf("front", StringComparison.OrdinalIgnoreCase) >= 0;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static void Restore()
        {
            try
            {
                for (int i = 0; i < _hidden.Count; i++)
                {
                    var r = _hidden[i];
                    if (r != null) r.enabled = true;
                }
                _hidden.Clear();
            }
            catch { }
        }
    }
}
