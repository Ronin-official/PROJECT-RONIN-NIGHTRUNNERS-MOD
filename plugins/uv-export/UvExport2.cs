using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Ronin.UvExport2
{
    /// <summary>
    /// 车漆 UV 线稿导出（AZX 共存版 2.1.1）。
    /// 默认 F10：把玩家当前车的 UV 线稿导出成 PNG（黑线 = 车身/车漆，蓝线 = 玻璃），
    /// 输出到 游戏根目录\UVExport\&lt;车名&gt;[_改装件]_uv.png。
    ///
    /// AZX 兼容改造（原 2.0.0 会崩溃，0xC0000005）：
    ///   原实现 = Harmony patch GodConstant.Update（Postfix 里检测热键）。
    ///   AZX（NIGHT-RUNNERS 原生模组框架）已经用 MinHook 在原生层 detour 了
    ///   GodConstant.Update；HarmonyX 对 IL2CPP 方法也是在函数入口写 detour，
    ///   同一地址两个 detour 叠加会直接访问冲突崩溃。
    ///   现在不再 patch 任何 AZX 已 hook 的方法：
    ///     - 自建一个 PlanetJem.Debugging.ImguiDrawer 实例（游戏自带的 IMGUI 调试组件，
    ///       不在 AZX MinHook 列表里），new GameObject + AddComponent + DontDestroyOnLoad；
    ///     - 只对 ImguiDrawer.OnGUI 做 Harmony Prefix/Postfix，且 Prefix 只认我们自己
    ///       那个实例的 Pointer（其它实例一律放行，不干预游戏/其它插件的 IMGUI 绘制）；
    ///     - OnGUI 一帧会因 Layout/Repaint/输入事件被调用多次，用 Time.frameCount 去重，
    ///       保证热键检测每帧只跑一次。
    ///   导出逻辑本身（网格收集 / UV 线稿绘制 / PNG 写出）完全保留，没有改动。
    /// </summary>
    [BepInPlugin(Guid, "NR UV Export 2", "2.1.1")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nruvexport2";
        public const string BuildTag = "azx-compat-2.1.1";
        public static BepInEx.Logging.ManualLogSource L;
        internal static ConfigEntry<string> Hotkey;
        internal static ConfigEntry<int> SizeCfg;

        public override void Load()
        {
            L = Log;
            try
            {
                // 默认热键沿用玩家实际在用的 F10（旧版源码默认值是 F11，但 BepInEx 配置里一直是 F10）。
                Hotkey = Config.Bind("Export", "Hotkey", "F10", "导出热键（改完重启游戏生效）；AZX 共存版已不再 patch GodConstant.Update");
                SizeCfg = Config.Bind("Export", "Size", 2048, "输出贴图尺寸（512-4096）");
                Exporter.PluginSize = () => SizeCfg.Value;

                // AZX 兼容：先把每帧 tick 载体（ImguiDrawer）建好，再挂 OnGUI 补丁。
                // 绝不 patch GodConstant.Update / TMP_Text / CarData / CarLight / URP.Render 等 AZX 清单内方法。
                TickHost.EnsureCreated();
                Harmony.CreateAndPatchAll(typeof(TickHostPatch), Guid);

                L.LogInfo("[uv2] loaded " + BuildTag + "  hotkey=" + Hotkey.Value
                    + "  tick=PlanetJem.Debugging.ImguiDrawer.OnGUI (AZX-safe, GodConstant.Update 不挂补丁)");
            }
            catch (Exception e) { L.LogError("[uv2] load: " + e); }
        }
    }

    /// <summary>
    /// AZX 兼容的每帧 tick 补丁。
    /// 只 patch PlanetJem.Debugging.ImguiDrawer.OnGUI —— 该类不在 AZX MinHook 清单中，
    /// 且 HarmonyX 的多个 Harmony 补丁共存没有问题（不是 MinHook 双 detour 场景）。
    /// Prefix 只对我们自建的 drawer 生效：驱动一次 tick 后 return false 跳过原生 OnGUI
    /// （我们不用它的绘制队列）；其它实例原样放行。
    /// Postfix 作为兜底：游戏/其它插件自己的 ImguiDrawer 每帧绘制时也顺带驱动一次
    /// （TickOnce 内部用 Time.frameCount 去重，同一帧绝不会执行两次）。
    /// </summary>
    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    internal static class TickHostPatch
    {
        static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
        {
            try
            {
                if (TickHost.IsOurs(__instance))
                {
                    TickHost.TickOnce();
                    return false; // 自建 drawer 没有向游戏注册绘制队列，跳过原生 OnGUI
                }
            }
            catch { }
            return true; // 其它 ImguiDrawer 正常绘制
        }

        static void Postfix()
        {
            try { TickHost.TickOnce(); } catch { }
        }
    }

    /// <summary>每帧 tick 宿主：自建 ImguiDrawer 实例 + frameCount 去重。</summary>
    internal static class TickHost
    {
        static GameObject _go;
        static PlanetJem.Debugging.ImguiDrawer _ui;
        static int _lastTickFrame = -1;
        static int _nextInitTryFrame = -1;
        static bool _tickLogged;
        static bool _createFailLogged;

        /// <summary>Plugin.Load 里提前创建（失败会被 TickOnce 按帧间隔重试）。</summary>
        internal static void EnsureCreated()
        {
            try { Ensure(); } catch { }
        }

        /// <summary>判断某个 ImguiDrawer 是不是我们自建的那个 tick 载体。</summary>
        internal static bool IsOurs(PlanetJem.Debugging.ImguiDrawer inst)
        {
            Ensure();
            try { return inst != null && _ui != null && inst.Pointer == _ui.Pointer; }
            catch { return false; }
        }

        static bool Ensure()
        {
            if (_ui != null) return true;

            int frame = -1;
            try { frame = Time.frameCount; } catch { }
            if (frame >= 0 && frame < _nextInitTryFrame) return false; // 失败后不刷屏，约 5 秒后再试
            _nextInitTryFrame = frame >= 0 ? frame + 300 : 0;

            try
            {
                if (_go == null)
                {
                    _go = new GameObject("RoninUvExportTick");
                    UnityEngine.Object.DontDestroyOnLoad(_go);
                }
                var comp = _go.AddComponent(Il2CppType.Of<PlanetJem.Debugging.ImguiDrawer>());
                _ui = comp != null ? comp.TryCast<PlanetJem.Debugging.ImguiDrawer>() : null;
                if (_ui != null)
                {
                    try { _ui.enabled = true; } catch { } // 保证 OnGUI 会被 Unity 派发
                    Log("tick 载体就绪：自建 PlanetJem.Debugging.ImguiDrawer 实例（代替 GodConstant.Update 补丁）");
                }
                else Log("tick 载体 ImguiDrawer 创建返回 null，稍后重试");
            }
            catch (Exception e)
            {
                if (!_createFailLogged)
                {
                    _createFailLogged = true;
                    Log("tick 载体创建失败: " + e.Message + "（稍后重试）");
                }
            }
            return _ui != null;
        }

        /// <summary>每帧只执行一次。</summary>
        internal static void TickOnce()
        {
            try
            {
                Ensure();
                int frame = Time.frameCount;
                if (frame == _lastTickFrame) return;
                _lastTickFrame = frame;

                if (!_tickLogged)
                {
                    _tickLogged = true;
                    Log("tick 已由 ImguiDrawer.OnGUI 驱动（Time.frameCount 去重，每帧一次）");
                }
                Exporter.Tick();
            }
            catch { }
        }

        static void Log(string msg)
        {
            try { if (Plugin.L != null) Plugin.L.LogInfo("[uv2] " + msg); } catch { }
        }
    }

    internal static class Exporter
    {
        internal static Func<int> PluginSize;

        // 解析一次热键（配置改了要重启游戏才生效，和原来一样）
        static bool _keyParsed;
        static KeyCode _key = KeyCode.F10;

        /// <summary>每帧 tick 入口：只做热键检测，命中才真正导出。</summary>
        internal static void Tick()
        {
            try
            {
                if (!_keyParsed)
                {
                    _keyParsed = true;
                    try
                    {
                        string s = Plugin.Hotkey != null ? Plugin.Hotkey.Value : null;
                        KeyCode k;
                        if (!string.IsNullOrEmpty(s) && Enum.TryParse<KeyCode>(s, true, out k)) _key = k;
                        else _key = KeyCode.F10;
                        Log("热键 = " + _key);
                    }
                    catch { _key = KeyCode.F10; }
                }
                if (Input.GetKeyDown(_key)) Run();
            }
            catch { }
        }

        // ===== 以下导出逻辑与 2.0.0 完全一致（保留原功能） =====
        struct Tri
        {
            public Vector2[] uv;
            public int[] tris;
            public bool glass;
        }

        static readonly List<Tri> Parts = new List<Tri>();

        internal static void Run()
        {
            try
            {
                var gc = GodConstant.Instance;
                var pc = gc != null ? gc.playerCar : null;
                var cl = pc != null ? pc.carLocal : null;
                if (cl == null) { Log("no player car"); return; }

                string carName = "car";
                try { carName = cl.carOrigin.modelType.ToString(); } catch { }

                Parts.Clear();

                foreach (var r in cl.GetComponentsInChildren<MeshRenderer>(true))
                    Collect(r, carName);
                foreach (var r in cl.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    Collect(r, carName);

                if (Parts.Count == 0) { Log("no UV meshes found for " + carName); return; }

                int size = Mathf.Clamp(Plugin2Size(), 512, 4096);
                var buf = new Color32[size * size];
                var white = new Color32(255, 255, 255, 255);
                var body = new Color32(20, 20, 20, 255);
                var glassInk = new Color32(30, 90, 220, 255);
                for (int i = 0; i < buf.Length; i++) buf[i] = white;

                int lines = 0;
                foreach (var p in Parts)
                {
                    var ink = p.glass ? glassInk : body;
                    for (int t = 0; t + 2 < p.tris.Length; t += 3)
                    {
                        int a = p.tris[t], b = p.tris[t + 1], c = p.tris[t + 2];
                        if (a >= p.uv.Length || b >= p.uv.Length || c >= p.uv.Length) continue;
                        var pa = Px(p.uv[a], size); var pb = Px(p.uv[b], size); var pc2 = Px(p.uv[c], size);
                        Line(buf, size, pa.x, pa.y, pb.x, pb.y, ink);
                        Line(buf, size, pb.x, pb.y, pc2.x, pc2.y, ink);
                        Line(buf, size, pc2.x, pc2.y, pa.x, pa.y, ink);
                        lines++;
                    }
                }

                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                tex.SetPixels32(buf);
                tex.Apply(false);

                string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "UVExport");
                Directory.CreateDirectory(dir);

                string kit = KitLabel(cl);
                string baseName = carName.Replace(' ', '_').Replace('/', '_').Replace('\\', '_').Replace(':', '_');
                if (!string.IsNullOrEmpty(kit)) baseName += "_" + kit;
                string path = Path.Combine(dir, baseName + "_uv.png");
                int n = 2;
                while (File.Exists(path))
                {
                    path = Path.Combine(dir, baseName + "_" + n + "_uv.png");
                    n++;
                    if (n > 99) break;
                }
                File.WriteAllBytes(path, tex.EncodeToPNG());
                UnityEngine.Object.Destroy(tex);

                Log("wrote " + path + " (" + Parts.Count + " meshes, " + lines + " tris)");
            }
            catch (Exception e) { Log("export failed: " + e.Message); }
        }

        static int Plugin2Size()
        {
            try { return PluginSize != null ? PluginSize() : 2048; } catch { return 2048; }
        }

        static void Collect(Renderer r, string carName)
        {
            try
            {
                if (r == null || r.gameObject == null) return;
                // 自定义车：跳过被 CustomCars 隐藏的 donor 渲染器（只导出玩家车真正显示的部件）
                try
                {
                    if (!r.enabled || !r.gameObject.activeInHierarchy) return;
                }
                catch { }
                Mesh m = null;
                var mf = r.GetComponent<MeshFilter>();
                if (mf != null) m = mf.sharedMesh;
                if (m == null)
                {
                    var sm = r as SkinnedMeshRenderer;
                    if (sm != null) m = sm.sharedMesh;
                }
                if (m == null) return;
                if (!m.isReadable) return;
                var uv = m.uv;
                if (uv == null || uv.Length == 0) return;
                string meshName = (m.name ?? "").ToLowerInvariant();
                string goName = "";
                try { goName = (r.gameObject.name ?? "").ToLowerInvariant(); } catch { }
                if (SkipName(meshName) || SkipName(goName)) return;

                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0) return;

                int subs = Mathf.Min(m.subMeshCount, mats.Length);
                for (int si = 0; si < subs; si++)
                {
                    int cat = Classify(mats[si]);   // 0 body, 1 glass, -1 skip
                    if (cat < 0) continue;
                    bool glass = cat == 1;
                    int[] tris;
                    try { tris = m.GetTriangles(si); } catch { continue; }
                    if (tris == null || tris.Length < 3) continue;
                    Parts.Add(new Tri { uv = uv, tris = tris, glass = glass });
                }
            }
            catch { }
        }


        static string KitLabel(CarLocalCustom cl)
        {
            try
            {
                var parts = cl.GetExteriorCarParts();
                if (parts == null) return "";
                var seen = new System.Collections.Generic.List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    var p = parts[i];
                    if (p == null) continue;
                    string pt = "";
                    try { pt = p.partType.ToString().ToLowerInvariant(); } catch { }
                    if (pt.IndexOf("bumper") < 0 && pt.IndexOf("skirt") < 0 && pt.IndexOf("bodykit") < 0) continue;

                    string nm = "";
                    try { nm = p.partName.ToString(); } catch { }
                    if (string.IsNullOrEmpty(nm) || nm == "null_part") continue;
                    nm = nm.Replace(' ', '_');
                    if (!seen.Contains(nm)) seen.Add(nm);
                }
                if (seen.Count == 0) return "";
                return string.Join("-", seen).ToLowerInvariant();
            }
            catch { return ""; }
        }

        static readonly string[] SkipParts = {
            "wheel", "whl", "tire", "tyre", "brake", "caliper", "disc",
            "rim", "spoke", "hub", "tread",
            "interior", "seat", "dash", "steer", "pedal", "shifter",
            "gauge", "radio", "console", "carpet", "doorcard",
            "engine", "eng_", "_eng", "exhaust", "manifold", "turbo",
            "intake", "radiator", "fan", "battery", "bay", "mount",
            "suspension", "coil", "spring", "shock", "arm_",
            "undercarriage", "bottom", "chassis_movement",
            "lod1", "lod3", "badge", "emblem", "plate", "mirror_glass"
        };

        static bool SkipName(string n)
        {
            if (string.IsNullOrEmpty(n)) return false;
            foreach (var k in SkipParts)
                if (n.Contains(k)) return true;
            return false;
        }

        static int Classify(Material mat)
        {
            try
            {
                string s = mat != null ? (mat.name ?? "").ToLowerInvariant() : "";
                try
                {
                    var t = mat != null ? mat.mainTexture : null;
                    if (t != null) s += " " + (t.name ?? "").ToLowerInvariant();
                }
                catch { }

                if (s.Contains("glass")) return 1;
                if (s.Contains("paint")) return 0;
                if (s.Contains("livery")) return 0;
                if (s.Contains("carbon")) return 0;
                return -1;
            }
            catch { return -1; }
        }

        static Vector2Int Px(Vector2 uv, int size)
        {
            int x = Mathf.Clamp((int)(uv.x * size), 0, size - 1);
            int y = Mathf.Clamp((int)(uv.y * size), 0, size - 1);
            return new Vector2Int(x, y);
        }

        static void Line(Color32[] buf, int size, int x0, int y0, int x1, int y1, Color32 ink)
        {
            int dx = Mathf.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            int guard = 0;
            while (true)
            {
                if (x0 >= 0 && x0 < size && y0 >= 0 && y0 < size) buf[y0 * size + x0] = ink;
                if ((x0 == x1 && y0 == y1) || guard++ > 4000) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        static void Log(string msg)
        {
            try { if (Plugin.L != null) Plugin.L.LogInfo("[uv2] " + msg); } catch { }
        }
    }
}
