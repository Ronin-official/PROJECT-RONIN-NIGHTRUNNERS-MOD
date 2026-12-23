using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ronin.ParkCar
{
    /// <summary>
    /// 0.4.0
    /// - 每 1 秒强制保证停车容器处于隐藏状态（被游戏重新启用也会再关）
    /// - 可选：把场景里所有疑似车辆物体导出成 txt，用来找漏掉的容器
    /// </summary>
    [BepInPlugin(Guid, "NR Park Car Remover", "0.4.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrparkcar";
        public static Plugin Instance;
        public static BepInEx.Logging.ManualLogSource L;
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> MatchName;
        public static ConfigEntry<float> Interval;
        public static ConfigEntry<bool> DumpEnabled;
        public static ConfigEntry<bool> HideMovingTraffic;

        public override void Load()
        {
            Instance = this; L = Log;
            Enabled = Config.Bind("General", "Enabled", true, "隐藏停车区的 NPC 车辆容器");
            MatchName = Config.Bind("General", "MatchName", "Props_ParkedTraffic", "物体名关键词（包含匹配）");
            Interval = Config.Bind("General", "ScanIntervalSeconds", 3.0f, "扫描间隔（秒）");
            DumpEnabled = Config.Bind("Dump", "DumpEnabled", false, "true = 每个场景导出一次物体清单到 BepInEx/ParkCarDump");
            HideMovingTraffic = Config.Bind("Traffic", "HideMovingTraffic", true, "隐藏路上行驶的 NPC 交通车（把交通密度压到 0）");

            try
            {
                Harmony.CreateAndPatchAll(typeof(Probe), Guid);
                L.LogInfo("[parkcar] loaded 0.4.0  match=" + MatchName.Value + "  dump=" + DumpEnabled.Value);
            }
            catch (Exception e) { L.LogError("[parkcar] patch failed: " + e); }
        }
    }

    internal static class Probe
    {
        static float _next;
        static float _nextTrafficClean;
        static string _lastCleanScene = "";
        static string _lastScene = "";
        static readonly HashSet<int> _logged = new HashSet<int>();
        static readonly HashSet<string> _dumped = new HashSet<string>();

        static readonly string[] Keys = { "car", "vehicle", "park", "npc", "traffic", "kei", "truck", "van", "4x4" };

        [HarmonyPatch(typeof(RCC_CarControllerV3), "FixedUpdate")]
        [HarmonyPostfix]
        static void AfterFixedUpdate()
        {
            try
            {
                var now = Time.realtimeSinceStartup;
                if (now < _next) return;
                _next = now + Mathf.Max(0.5f, Plugin.Interval.Value);

                var sc = SceneManager.GetActiveScene();
                if (sc.name != _lastScene)
                {
                    _lastScene = sc.name;
                    _logged.Clear();
                    Plugin.L?.LogInfo("[parkcar] scene -> " + sc.name);
                }

                if (Plugin.DumpEnabled.Value && !_dumped.Contains(sc.name))
                {
                    _dumped.Add(sc.name);
                    Dump(sc);
                }

                // 行驶中的 NPC 交通车：压密度 + 关自动生成 + 清理已有车辆
                if (Plugin.HideMovingTraffic.Value)
                {
                    try
                    {
                        var tc = PlanetJem.Roads.Traffic.TrafficCoordinator.Instance;
                        if (tc != null)
                        {
                            tc.desiredNearbyTraffic_ = 0;
                            tc.maxActiveTraffic_ = 0;
                            tc.autoSpawn_ = false;
                        }
                    }
                    catch { }

                    if (now >= _nextTrafficClean)
                    {
                        _nextTrafficClean = now + 5f;
                        try
                        {
                            _lastCleanScene = sc.name;
                            var arr = UnityEngine.Object.FindObjectsOfType(Il2CppInterop.Runtime.Il2CppType.Of<PlanetJem.Roads.Traffic.TrafficVehicle>());
                            if (arr != null)
                            {
                                for (int i = 0; i < arr.Length; i++)
                                {
                                    var v = arr[i] as PlanetJem.Roads.Traffic.TrafficVehicle;
                                    if (v == null) continue;
                                    var go = v.gameObject;
                                    if (go != null && go.activeSelf) go.SetActive(false);
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (!Plugin.Enabled.Value) return;

                string want = Plugin.MatchName.Value ?? "Props_ParkedTraffic";
                int fixedCount = 0;
                foreach (var root in sc.GetRootGameObjects())
                {
                    if (root == null) continue;
                    Walk(root.transform, want, ref fixedCount);
                }
            }
            catch (Exception e) { Plugin.L?.LogWarning("[parkcar] probe: " + e.Message); }
        }

        static void Walk(Transform t, string want, ref int fixedCount)
        {
            if (t == null) return;
            string n = t.name ?? "";
            if (n.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int id = t.GetInstanceID();
                if (t.gameObject.activeSelf)
                {
                    t.gameObject.SetActive(false);
                    fixedCount++;
                    if (_logged.Add(id))
                        Plugin.L?.LogInfo("[parkcar] hide '" + PathOf(t) + "' children=" + t.childCount);
                }
                return;
            }
            int c = t.childCount;
            for (int i = 0; i < c; i++)
            {
                var ch = t.GetChild(i);
                if (ch == null) continue;
                Walk(ch, want, ref fixedCount);
            }
        }

        static void Dump(Scene sc)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("=== NR PARK CAR SCAN ===");
                sb.AppendLine("scene : " + sc.name);
                sb.AppendLine("time  : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine();
                int scanned = 0;
                var hits = new List<string>();
                foreach (var root in sc.GetRootGameObjects())
                {
                    if (root == null) continue;
                    DumpWalk(root.transform, root.name, hits, ref scanned);
                }
                sb.AppendLine("scanned : " + scanned);
                sb.AppendLine("matched : " + hits.Count);
                sb.AppendLine();
                foreach (var h in hits) sb.AppendLine(h);

                string dir = Path.Combine(Paths.BepInExRootPath, "ParkCarDump");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, San(sc.name) + ".txt");
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                Plugin.L?.LogInfo("[parkcar] dump '" + sc.name + "' scanned=" + scanned + " matched=" + hits.Count);
            }
            catch (Exception e) { Plugin.L?.LogWarning("[parkcar] dump failed: " + e.Message); }
        }

        static void DumpWalk(Transform t, string path, List<string> hits, ref int scanned)
        {
            scanned++;
            string low = (t.name ?? "").ToLowerInvariant();
            bool m = false;
            foreach (var k in Keys) if (low.Contains(k)) { m = true; break; }
            if (m)
            {
                var comps = new List<string>();
                try
                {
                    var arr = t.GetComponents<Component>();
                    if (arr != null)
                        foreach (var c in arr)
                        {
                            if (c == null) continue;
                            comps.Add(c.GetType().Name);
                        }
                }
                catch { }
                hits.Add((path.Length > 170 ? path.Substring(0, 170) + "…" : path) + "   [" + string.Join(",", comps) + "]");
            }
            int n = t.childCount;
            for (int i = 0; i < n; i++)
            {
                var ch = t.GetChild(i);
                if (ch == null) continue;
                DumpWalk(ch, path + "/" + (ch.name ?? ""), hits, ref scanned);
            }
        }

        static string San(string s)
        {
            foreach (var ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return s;
        }

        static string PathOf(Transform t)
        {
            var sb = new StringBuilder(t.name);
            var p = t.parent; int g = 0;
            while (p != null && g++ < 6) { sb.Insert(0, p.name + "/"); p = p.parent; }
            return sb.ToString();
        }
    }
}
