using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.SeatFix
{
    /// <summary>
    /// 隐藏指定 saveID 自定义车的车手模型（用户要求：干脆删除车手）。
    /// 四重保险：CarLocalCustom.SetDriverVisible(false) + 车手 GameObject SetActive(false)
    ///           + 关渲染器 + 把车手挪到车底 500m；每帧执行，防 CustomCars/游戏在别的回调里恢复显示。
    /// </summary>
    [BepInPlugin(Guid, "Ronin Hide Driver", "2.2.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.seatfix";
        public static BepInEx.Logging.ManualLogSource L;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> SaveID;
        internal static ConfigEntry<string> CarId;
        internal static ConfigEntry<float> LiftY;
        internal static ConfigEntry<bool> Verbose;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("Fix", "Enabled", true, "启用");
            SaveID = Config.Bind("Fix", "SaveID", 237, "目标车 saveID（0=不限）");
            CarId = Config.Bind("Fix", "CarId", "porsche_9912_gt3rs2", "目标车 carId（空=不限；按 owned_custom_cars.json 的 saveID→carId 匹配；打包给别人时用这个代替 saveID）");
            LiftY = Config.Bind("Fix", "LiftY", 0.0f, "车身抬高（米）：给 CC_VisualRoot 加 Y 偏移（轮子不动；牌照/灯随车身一起）");
            Verbose = Config.Bind("Fix", "Verbose", true, "日志");
            Harmony.CreateAndPatchAll(typeof(Tick), Guid);
            L.LogInfo("[nodriver] armed saveID=" + SaveID.Value + " (SetDriverVisible+SetActive+renderers+far)");
        }

        [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
        internal static class Tick
        {
            static Transform _car;
            static Transform _vis;
            static Vector3 _visBase, _visDesired;
            static bool _visHave, _visLogged;
            static float _nextScan;
            static bool _loggedCand;
            static readonly List<Transform> _targets = new List<Transform>();
            static readonly Dictionary<int, float> _lastLog = new Dictionary<int, float>();
            static Dictionary<int, string> _reg; static DateTime _regTime; static float _regNext;

            static string CarIdForSave(int sid)
            {
                try
                {
                    if (_reg == null || Time.unscaledTime >= _regNext)
                    {
                        _regNext = Time.unscaledTime + 10f;
                        string root = "";
                        try { root = BepInEx.Paths.GameRootPath; } catch { }
                        if (string.IsNullOrEmpty(root)) root = AppDomain.CurrentDomain.BaseDirectory;
                        string p = System.IO.Path.Combine(root, "azx777-mods", "CustomCars", "owned_custom_cars.json");
                        var d = new Dictionary<int, string>();
                        try
                        {
                            if (System.IO.File.Exists(p))
                            {
                                string txt = System.IO.File.ReadAllText(p);
                                foreach (System.Text.RegularExpressions.Match mm in System.Text.RegularExpressions.Regex.Matches(txt, "\"(\\d+)\"\\s*:\\s*\"([^\"]+)\""))
                                {
                                    int k; if (int.TryParse(mm.Groups[1].Value, out k)) d[k] = mm.Groups[2].Value;
                                }
                            }
                        }
                        catch { }
                        _reg = d;
                    }
                    string cid; return _reg.TryGetValue(sid, out cid) ? cid : "";
                }
                catch { return ""; }
            }

            static void Prefix()
            {
                try
                {
                    if (!Enabled.Value) return;
                    var gc = GodConstant.Instance;
                    if (gc == null) return;
                    var pc = gc.playerCar;
                    if (pc == null) { _car = null; _targets.Clear(); return; }
                    var cl = pc.carLocal;
                    if (cl == null) { _car = null; _targets.Clear(); return; }
                    int sid = -1;
                    try { sid = gc.player_currentDrivingCarSaveID; } catch { }
                    if (SaveID.Value > 0 && sid != SaveID.Value) { _car = null; _targets.Clear(); return; }
                    try
                    {
                        string wantCid = CarId != null ? (CarId.Value ?? "") : "";
                        if (wantCid.Length > 0)
                        {
                            // v2.2: comma/semicolon separated CarId list (e.g. 911 + 918).
                            string cid = CarIdForSave(sid);
                            bool any = false, hit = false;
                            foreach (var rawPart in wantCid.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                string part = rawPart.Trim();
                                if (part.Length == 0) continue;
                                any = true;
                                if (string.Equals(cid, part, System.StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                            }
                            if (any && !hit) { _car = null; _targets.Clear(); return; }
                        }
                    }
                    catch { }
                    Transform carT = null;
                    try { carT = cl.transform; } catch { }
                    if (carT == null) return;
                    if (_car != carT)
                    {
                        _car = carT; _loggedCand = false; _targets.Clear(); _nextScan = 0f;
                        _vis = null; _visHave = false; _visLogged = false;
                    }
                    // ① 游戏自带的车手显隐开关：每帧强制 false
                    try { cl.SetDriverVisible(false); } catch { }
                    // ② 底盘抬高：CC_VisualRoot 加 Y 偏移（车体/内饰/牌照/灯都在它下面；轮子不受影响）
                    try
                    {
                        if (_vis == null) { _vis = FindByName(carT, "CC_VisualRoot", 0); _visHave = false; }
                        if (_vis != null && Math.Abs(LiftY.Value) > 1e-5f)
                        {
                            Vector3 cur = _vis.localPosition;
                            if (!_visHave || (cur - _visDesired).sqrMagnitude > 1e-5f) { _visBase = cur; _visHave = true; }
                            Vector3 des = _visBase + new Vector3(0f, LiftY.Value, 0f);
                            if ((cur - des).sqrMagnitude > 1e-7f) _vis.localPosition = des;
                            _visDesired = des;
                            if (!_visLogged && Verbose.Value)
                            {
                                _visLogged = true;
                                L.LogInfo("[nodriver] lift CC_VisualRoot base=" + Fmt(_visBase) + " -> " + Fmt(des));
                            }
                        }
                    }
                    catch { }
                    if (Time.unscaledTime >= _nextScan)
                    {
                        _nextScan = Time.unscaledTime + 0.3f;
                        if (!_loggedCand && Verbose.Value) { DumpTransforms(carT, 0); DumpCar(carT, carT, 0); _loggedCand = true; }
                        _targets.Clear();
                        Collect(carT, _targets, 0);
                    }
                    // ② 目标车手/打码块：SetActive(false) + 关渲染器 + 挪走
                    Vector3 far = carT.TransformPoint(new Vector3(0f, -500f, 0f));
                    foreach (var t in _targets)
                    {
                        if (t == null) continue;
                        bool changed = false;
                        bool isDriver = false;
                        string nm = "";
                        try { nm = t.name; } catch { }
                        try { isDriver = nm.ToUpperInvariant().StartsWith("DRIVER"); } catch { }
                        try { if (t.gameObject.activeSelf) { t.gameObject.SetActive(false); changed = true; } } catch { }
                        int off = 0;
                        try
                        {
                            foreach (var mr in t.GetComponentsInChildren<MeshRenderer>(true)) { if (mr.enabled) { mr.enabled = false; off++; changed = true; } }
                            foreach (var sr in t.GetComponentsInChildren<SkinnedMeshRenderer>(true)) { if (sr.enabled) { sr.enabled = false; off++; changed = true; } }
                        }
                        catch { }
                        if (isDriver)
                        {
                            try { if ((t.position - far).sqrMagnitude > 4f) { t.position = far; changed = true; } } catch { }
                        }
                        int id = 0;
                        try { id = t.GetInstanceID(); } catch { }
                        float last = -99f;
                        try { _lastLog.TryGetValue(id, out last); } catch { }
                        if (changed && Verbose.Value && Time.unscaledTime - last > 1.5f)
                        {
                            try { _lastLog[id] = Time.unscaledTime; } catch { }
                            L.LogInfo("[nodriver] hide " + nm + " changed=" + changed + " rendOff=" + off + " parent=" + (t.parent != null ? t.parent.name : "null"));
                        }
                    }
                }
                catch (Exception e)
                {
                    try { L.LogError("[nodriver] err: " + e.Message); } catch { }
                }
            }

            static void Collect(Transform t, List<Transform> outList, int depth)
            {
                if (depth > 5) return;
                int n = 0;
                try { n = t.childCount; } catch { }
                for (int i = 0; i < n; i++)
                {
                    Transform c = null;
                    try { c = t.GetChild(i); } catch { }
                    if (c == null) continue;
                    string nm = "";
                    try { nm = c.name; } catch { }
                    string up = nm.ToUpperInvariant();
                    bool isDriver = up.StartsWith("DRIVER") && !up.Contains("SEATS");
                    bool isCensor = up.Contains("CENSOR_DRIVER") || up.Contains("DRIVERCENSOR");
                    if (isDriver || isCensor) outList.Add(c);
                    Collect(c, outList, depth + 1);
                }
            }

            static string Fmt(Vector3 v) { return "(" + v.x.ToString("0.###") + "," + v.y.ToString("0.###") + "," + v.z.ToString("0.###") + ")"; }

            static Transform FindByName(Transform t, string name, int depth)
            {
                if (depth > 4) return null;
                int n = 0;
                try { n = t.childCount; } catch { }
                for (int i = 0; i < n; i++)
                {
                    Transform c = null;
                    try { c = t.GetChild(i); } catch { }
                    if (c == null) continue;
                    string nm = "";
                    try { nm = c.name; } catch { }
                    if (nm == name) return c;
                    var sub = FindByName(c, name, depth + 1);
                    if (sub != null) return sub;
                }
                return null;
            }

            static void DumpCar(Transform root, Transform t, int depth)
            {
                if (depth > 3) return;
                int n = 0;
                try { n = t.childCount; } catch { }
                for (int i = 0; i < n; i++)
                {
                    Transform c = null;
                    try { c = t.GetChild(i); } catch { }
                    if (c == null) continue;
                    string nm = "";
                    try { nm = c.name; } catch { }
                    string up = nm.ToUpperInvariant();
                    if (up.Contains("VISUAL") || up.Contains("BODYSTATIC") || up.Contains("INTERIORSTATIC") || up.Contains("PLATE") || up.Contains("PIVOT") || up.Contains("CHASSIS") || up.Contains("COMBINED") || up.Contains("TIRE") || up.Contains("WHEEL") || up.Contains("CC_"))
                    {
                        string lp = "", wp = "";
                        try { var p = c.localPosition; lp = "(" + p.x.ToString("0.###") + "," + p.y.ToString("0.###") + "," + p.z.ToString("0.###") + ")"; } catch { }
                        try { var p = root.InverseTransformPoint(c.position); wp = "(" + p.x.ToString("0.###") + "," + p.y.ToString("0.###") + "," + p.z.ToString("0.###") + ")"; } catch { }
                        L.LogInfo("[car] " + new string(' ', depth * 2) + nm + " <" + (c.parent != null ? c.parent.name : "null") + "> local=" + lp + " car=" + wp + " ch=" + n);
                    }
                    DumpCar(root, c, depth + 1);
                }
            }

            static void DumpTransforms(Transform t, int depth)
            {
                if (depth > 4) return;
                int n = 0;
                try { n = t.childCount; } catch { }
                for (int i = 0; i < n; i++)
                {
                    Transform c = null;
                    try { c = t.GetChild(i); } catch { }
                    if (c == null) continue;
                    string nm = "";
                    try { nm = c.name; } catch { }
                    string up = nm.ToUpperInvariant();
                    if (up.Contains("DRIVER") || up.Contains("CENSOR")) L.LogInfo("[nodriver] cand: " + nm + " depth=" + depth);
                    DumpTransforms(c, depth + 1);
                }
            }
        }
    }
}
