using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Ronin.C1TA
{
    // ------------------------------------------------------------------ 当前车辆信息（含模组车）

    internal sealed class CarIdentity
    {
        internal string Key = "unknown";
        internal string Name = "未知车辆";
        internal string Kind = "未知";
        internal string CarId = "";
        internal int Hp;
        internal int Weight;
        internal string Drive = "?";
        internal string Engine = "?";
        internal bool HasNos;
        internal int SaveId;

        internal string CleanName
        {
            get { return Safe(Name); }
        }

        internal static string Safe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("<", "‹").Replace(">", "›").Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
        }
    }

    internal static class CarInfo
    {
        static Dictionary<int, string> _reg = new Dictionary<int, string>();
        static DateTime _regMtime = DateTime.MinValue;
        static float _nextRegScan;
        static readonly Dictionary<string, string> _nameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static CarIdentity _cached;
        static int _cachedId;
        static float _cachedUntil;

        /// <summary>游戏根目录（BepInEx 的上一级）。</summary>
        internal static string GameRoot
        {
            get
            {
                try
                {
                    string bp = BepInEx.Paths.BepInExRootPath;
                    if (!string.IsNullOrEmpty(bp))
                    {
                        string parent = System.IO.Path.GetDirectoryName(bp.TrimEnd('\\', '/'));
                        if (!string.IsNullOrEmpty(parent)) return parent;
                    }
                }
                catch { }
                try { return System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..")); } catch { }
                return @"D:\NR3312";
            }
        }

        static void RefreshRegistry()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _nextRegScan) return;
                _nextRegScan = now + 2f;
                string p = System.IO.Path.Combine(GameRoot, "azx777-mods", "CustomCars", "owned_custom_cars.json");
                if (!File.Exists(p)) return;
                DateTime mt = File.GetLastWriteTimeUtc(p);
                if (mt == _regMtime && _reg.Count > 0) return;
                string text = File.ReadAllText(p);
                var map = new Dictionary<int, string>();
                foreach (string rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    int c = line.IndexOf(':');
                    if (c <= 0) continue;
                    string ks = line.Substring(0, c).Trim().Trim('"').Trim();
                    string vs = line.Substring(c + 1).Trim().Trim().TrimEnd(',').Trim().Trim('"').Trim();
                    int sid;
                    if (int.TryParse(ks, out sid) && sid > 0 && vs.Length > 0) map[sid] = vs;
                }
                if (map.Count > 0)
                {
                    _reg = map;
                    _regMtime = mt;
                }
            }
            catch { }
        }

        static string ReadNrcarName(string carId)
        {
            if (string.IsNullOrEmpty(carId)) return "";
            string cached;
            if (_nameCache.TryGetValue(carId, out cached)) return cached;
            string name = "";
            try
            {
                string p = System.IO.Path.Combine(GameRoot, "azx777-mods", "CustomCars", "cars", carId, "car.nrcar");
                if (File.Exists(p))
                {
                    byte[] head = new byte[136];
                    using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int n = fs.Read(head, 0, head.Length);
                        if (n >= 136)
                        {
                            // "NRCR" + u32 version + char[64] id + char[64] 显示名
                            string raw = Encoding.UTF8.GetString(head, 72, 64);
                            int z = raw.IndexOf('\0');
                            if (z >= 0) raw = raw.Substring(0, z);
                            name = raw.Trim();
                        }
                    }
                }
            }
            catch { }
            if (string.IsNullOrEmpty(name)) name = carId;
            _nameCache[carId] = name;
            return name;
        }

        static CarIdentity _preview;
        internal static CarIdentity PreviewIdentity()
        {
            if (_preview == null)
            {
                _preview = new CarIdentity();
                _preview.Key = "custom:r35_lb17";
                _preview.Name = "NISSAN GT-R R35 LB-WORKS TYPE 2 2017";
                _preview.Kind = "模组车";
                _preview.CarId = "r35_lb17";
                _preview.Hp = 1650;
                _preview.Weight = 1330;
                _preview.Drive = "AWD";
                _preview.Engine = "RB26DETT";
                _preview.HasNos = true;
            }
            return _preview;
        }

        internal static CarIdentity Current(RCC_CarControllerV3 car)
        {
            if (car == null) return null;
            int id = 0;
            try { id = car.GetInstanceID(); } catch { }
            float now = Time.unscaledTime;
            if (_cached != null && id == _cachedId && now < _cachedUntil)
                return _cached;
            CarIdentity ci = Resolve(car);
            _cached = ci;
            _cachedId = id;
            _cachedUntil = now + 0.5f;
            return ci;
        }

        static CarIdentity Resolve(RCC_CarControllerV3 car)
        {
            var ci = new CarIdentity();
            CarLocalCustom cl = null;
            try { cl = car.carLocal; } catch { }

            bool custom = false;
            string carId = "";
            int saveId = 0;
            string clName = "";
            string originName = "";
            if (cl != null)
            {
                try { saveId = cl.carLocal_saveID; } catch { }
                try { clName = cl.carName ?? ""; } catch { }
                try
                {
                    var o = cl.carOrigin;
                    if (o != null)
                    {
                        originName = o.modelType.ToString();
                        try { originName += " " + o.modelYear; } catch { }
                    }
                }
                catch { }
                RefreshRegistry();
                if (saveId > 0)
                {
                    string mapped;
                    if (_reg.TryGetValue(saveId, out mapped) && !string.IsNullOrEmpty(mapped))
                    {
                        carId = mapped.Trim();
                        custom = true;
                    }
                }
                if (!custom && !string.IsNullOrEmpty(clName))
                {
                    try
                    {
                        string p = System.IO.Path.Combine(GameRoot, "azx777-mods", "CustomCars", "cars", clName, "car.nrcar");
                        if (File.Exists(p)) { carId = clName; custom = true; }
                    }
                    catch { }
                }
            }

            ci.SaveId = saveId;
            if (custom)
            {
                ci.Kind = "模组车";
                ci.CarId = carId;
                ci.Key = "custom:" + carId.ToLowerInvariant();
                ci.Name = ReadNrcarName(carId);
            }
            else
            {
                ci.Kind = "原厂车";
                ci.CarId = "";
                string nm = !string.IsNullOrEmpty(clName) ? clName : originName;
                if (string.IsNullOrEmpty(nm)) nm = "未知车辆";
                ci.Name = nm;
                ci.Key = "vanilla:" + originName.ToLowerInvariant().Replace(" ", "_");
                if (ci.Key == "vanilla:") ci.Key = "vanilla:" + nm.ToLowerInvariant().Replace(" ", "_");
            }

            try
            {
                CarData data = car.carData;
                if (data != null)
                {
                    try { ci.Hp = data.carHP; } catch { }
                    try { ci.Weight = data.carWeight; } catch { }
                    if (ci.Weight <= 0)
                    {
                        try
                        {
                            int cw = Mathf.RoundToInt(data.carWeight_cache);
                            if (cw > 0) ci.Weight = cw;
                        }
                        catch { }
                    }
                    try { ci.Drive = data.drivetrain.ToString(); } catch { }
                    try { ci.HasNos = data.NOS_hasNOS; } catch { }
                    try
                    {
                        var eng = data.carEngine;
                        if (eng != null) ci.Engine = eng.engineType.ToString();
                    }
                    catch { }
                }
            }
            catch { }
            return ci;
        }
    }

    // ------------------------------------------------------------------ 车型最佳记录（含模组车 / 车辆信息 / 氮气 / 分段最佳）

    internal sealed class CarRecord
    {
        internal string Key = "";
        internal string Name = "";
        internal string Kind = "";
        internal string CarId = "";
        internal string Drive = "";
        internal string Engine = "";
        internal string Date = "";
        internal int Hp;
        internal int Weight;
        internal bool HasNos;
        internal float BestNormal = -1f;
        internal bool BestNormalNos;
        internal float BestFlying = -1f;
        internal bool BestFlyingNos;
        internal float[] BestSectorsNormal = NewSectors();
        internal float[] BestSectorsFlying = NewSectors();

        internal static float[] NewSectors()
        {
            return new float[] { -1f, -1f, -1f, -1f };
        }

        internal float Best(bool flying)
        {
            return flying ? BestFlying : BestNormal;
        }

        internal float[] BestSectors(bool flying)
        {
            return flying ? BestSectorsFlying : BestSectorsNormal;
        }
    }

    internal static class Records
    {
        internal sealed class SectorGate
        {
            internal Vector3 Pos;
            internal Vector3 Fwd;
            internal float Lateral = 22f;
            internal float Height = 16f;
        }

        internal static readonly List<SectorGate> Gates = new List<SectorGate>();
        internal static Vector3 GateStart = Vector3.zero;
        internal static bool HasGateStart;
        internal static readonly Dictionary<string, CarRecord> Cars =
            new Dictionary<string, CarRecord>(StringComparer.OrdinalIgnoreCase);

        static bool _loaded;
        static float _warnT;
        internal static bool LoopInner;

        internal static string Dir
        {
            get
            {
                try
                {
                    string hist = History.Path;
                    string d = System.IO.Path.GetDirectoryName(hist);
                    if (!string.IsNullOrEmpty(d)) return d;
                }
                catch { }
                return System.IO.Path.Combine(CarInfo.GameRoot, "BepInEx", "C1TA");
            }
        }

        internal static string FilePath
        {
            get { return System.IO.Path.Combine(Dir, LoopInner ? "records_inner.txt" : "records.txt"); }
        }

        /// <summary>切换内环/外环：先保存当前环的记录，再载入另一环的独立记录文件（内环=records_inner.txt，外环=records.txt）。</summary>
        internal static void ReloadForLoop(bool inner)
        {
            try { if (_loaded) Save(); } catch { }
            LoopInner = inner;
            _loaded = false;
            Gates.Clear();
            Cars.Clear();
            HasGateStart = false;
            GateStart = Vector3.zero;
            Load();
            try { Plugin.L?.LogInfo("[records] loop -> " + (inner ? "内环" : "外环") + " file=" + FilePath); } catch { }
        }

        static string F(float v)
        {
            return v.ToString("0.000", CultureInfo.InvariantCulture);
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        static float P(float[] a, int i)
        {
            return (a != null && i >= 0 && i < a.Length) ? a[i] : -1f;
        }

        internal static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                Gates.Clear();
                Cars.Clear();
                HasGateStart = false;
                GateStart = Vector3.zero;
                if (!File.Exists(FilePath))
                {
                    try { Plugin.L?.LogInfo("[records] 新记录文件（首次跑完一圈后自动写入）: " + FilePath); } catch { }
                    return;
                }
                string[] lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                var carLines = new List<string[]>();
                var sectorLines = new List<string[]>();
                foreach (string raw in lines)
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    string[] p = line.Split('|');
                    if (p.Length < 2) continue;
                    switch (p[0])
                    {
                        case "START":
                            if (p.Length >= 4)
                            {
                                float x, y, z;
                                if (TryF(p[1], out x) && TryF(p[2], out y) && TryF(p[3], out z))
                                {
                                    GateStart = new Vector3(x, y, z);
                                    HasGateStart = true;
                                }
                            }
                            break;
                        case "GATE":
                            if (p.Length >= 7)
                            {
                                int idx; float x, y, z, fx, fz;
                                if (int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)
                                    && TryF(p[2], out x) && TryF(p[3], out y) && TryF(p[4], out z)
                                    && TryF(p[5], out fx) && TryF(p[6], out fz))
                                {
                                    var g = new SectorGate();
                                    g.Pos = new Vector3(x, y, z);
                                    Vector3 f = new Vector3(fx, 0f, fz);
                                    g.Fwd = f.sqrMagnitude > 1e-8f ? f.normalized : Vector3.forward;
                                    while (Gates.Count <= idx) Gates.Add(null);
                                    Gates[idx] = g;
                                }
                            }
                            break;
                        case "CAR":
                            carLines.Add(p);
                            break;
                        case "SECTOR":
                            sectorLines.Add(p);
                            break;
                    }
                }

                for (int i = Gates.Count - 1; i >= 0; i--)
                    if (Gates[i] == null) Gates.RemoveAt(i);
                if (Gates.Count != 3) Gates.Clear();

                foreach (var p in carLines)
                {
                    if (p.Length < 15) continue;
                    var r = new CarRecord();
                    r.Key = p[1];
                    r.Name = p[2];
                    r.Kind = p[3];
                    r.CarId = p[4];
                    int hp, wt;
                    int.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out hp);
                    int.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out wt);
                    r.Hp = hp; r.Weight = wt;
                    r.Drive = p[7]; r.Engine = p[8];
                    r.HasNos = p[9] == "1";
                    TryF(p[10], out r.BestNormal);
                    r.BestNormalNos = p[11] == "1";
                    TryF(p[12], out r.BestFlying);
                    r.BestFlyingNos = p[13] == "1";
                    r.Date = p[14];
                    if (r.BestNormal < 0f) r.BestNormal = -1f;
                    if (r.BestFlying < 0f) r.BestFlying = -1f;
                    Cars[r.Key] = r;
                }
                foreach (var p in sectorLines)
                {
                    if (p.Length < 5) continue;
                    CarRecord r;
                    if (!Cars.TryGetValue(p[1], out r)) continue;
                    bool flying = string.Equals(p[2], "flying", StringComparison.OrdinalIgnoreCase);
                    int idx; float t;
                    if (!int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) continue;
                    if (idx < 0 || idx > 3) continue;
                    if (!TryF(p[4], out t)) continue;
                    float[] arr = flying ? r.BestSectorsFlying : r.BestSectorsNormal;
                    if (t > 0f) arr[idx] = t;
                }

                try
                {
                    Plugin.L?.LogInfo("[records] 载入 " + Cars.Count + " 台车型记录; 分段闸门="
                        + (Gates.Count == 3 ? "已标定" : "未标定（下一整圈自动标定）")
                        + " -> " + FilePath);
                }
                catch { }
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[records] 载入失败: " + e.GetBaseException().Message); } catch { }
            }
        }

        static bool TryF(string s, out float v)
        {
            return float.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        internal static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.AppendLine("# C1TA 车型最佳记录（自动生成；全中文注释；请勿手改）");
                sb.AppendLine("# 环: " + (LoopInner ? "内环（records_inner.txt）" : "外环（records.txt）") + "；内外环记录/分段闸门互不共用");
                sb.AppendLine("# START=标定分段时的起跑线；GATE=3 个分段闸门（S1/S2/S3 的终点）");
                sb.AppendLine("# CAR=车型|车型名|类别|车id|马力|重量kg|驱动|引擎|是否装备氮气|普通最佳|普通最佳用氮气|飞行最佳|飞行最佳用氮气|日期");
                sb.AppendLine("# SECTOR=车型|normal/flying|分段0-3|最佳分段用时");
                if (HasGateStart)
                    sb.AppendLine("START|" + F(GateStart.x) + "|" + F(GateStart.y) + "|" + F(GateStart.z));
                if (Gates.Count == 3)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        var g = Gates[i];
                        if (g == null) continue;
                        sb.AppendLine("GATE|" + i.ToString(CultureInfo.InvariantCulture) + "|"
                            + F(g.Pos.x) + "|" + F(g.Pos.y) + "|" + F(g.Pos.z) + "|"
                            + F(g.Fwd.x) + "|" + F(g.Fwd.z));
                    }
                }
                foreach (var r in Cars.Values)
                {
                    if (r == null || string.IsNullOrEmpty(r.Key)) continue;
                    sb.AppendLine("CAR|" + Clean(r.Key) + "|" + Clean(r.Name) + "|" + Clean(r.Kind) + "|" + Clean(r.CarId)
                        + "|" + r.Hp.ToString(CultureInfo.InvariantCulture)
                        + "|" + r.Weight.ToString(CultureInfo.InvariantCulture)
                        + "|" + Clean(r.Drive) + "|" + Clean(r.Engine)
                        + "|" + (r.HasNos ? "1" : "0")
                        + "|" + F(r.BestNormal) + "|" + (r.BestNormalNos ? "1" : "0")
                        + "|" + F(r.BestFlying) + "|" + (r.BestFlyingNos ? "1" : "0")
                        + "|" + Clean(r.Date));
                    for (int i = 0; i < 4; i++)
                    {
                        if (r.BestSectorsNormal[i] > 0f)
                            sb.AppendLine("SECTOR|" + Clean(r.Key) + "|normal|" + i.ToString(CultureInfo.InvariantCulture) + "|" + F(r.BestSectorsNormal[i]));
                        if (r.BestSectorsFlying[i] > 0f)
                            sb.AppendLine("SECTOR|" + Clean(r.Key) + "|flying|" + i.ToString(CultureInfo.InvariantCulture) + "|" + F(r.BestSectorsFlying[i]));
                    }
                }
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _warnT)
                {
                    _warnT = Time.unscaledTime + 20f;
                    try { Plugin.L?.LogWarning("[records] 写文件失败: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        internal static CarRecord Find(CarIdentity info)
        {
            if (info == null || string.IsNullOrEmpty(info.Key)) return null;
            CarRecord r;
            Cars.TryGetValue(info.Key, out r);
            return r;
        }

        internal static CarRecord GetOrCreate(CarIdentity info)
        {
            if (info == null || string.IsNullOrEmpty(info.Key)) return null;
            CarRecord r;
            if (!Cars.TryGetValue(info.Key, out r) || r == null)
            {
                r = new CarRecord();
                r.Key = info.Key;
                Cars[info.Key] = r;
            }
            return r;
        }

        internal static float BestFor(CarIdentity info, bool flying)
        {
            var r = Find(info);
            return r == null ? -1f : r.Best(flying);
        }

        internal static float OverallBest(bool flying)
        {
            float b = -1f;
            foreach (var r in Cars.Values)
            {
                if (r == null) continue;
                float v = r.Best(flying);
                if (v > 0f && (b < 0f || v < b)) b = v;
            }
            return b;
        }

        internal static float[] BestSectorsFor(CarIdentity info, bool flying)
        {
            var r = Find(info);
            return r == null ? CarRecord.NewSectors() : r.BestSectors(flying);
        }

        /// <summary>把本次完整圈写入当前车型记录；返回是否刷新了该车型最佳。sectorBest[i]=该段是否刷新了最佳。</summary>
        static CarRecord _previewRec;
        internal static CarRecord PreviewRecord()
        {
            if (_previewRec == null)
            {
                _previewRec = new CarRecord();
                _previewRec.Key = "custom:r35_lb17";
                _previewRec.Name = "NISSAN GT-R R35 LB-WORKS TYPE 2 2017";
                _previewRec.Kind = "模组车";
                _previewRec.CarId = "r35_lb17";
                _previewRec.Hp = 1650;
                _previewRec.Weight = 1330;
                _previewRec.Drive = "AWD";
                _previewRec.Engine = "RB26DETT";
                _previewRec.HasNos = true;
                _previewRec.BestNormal = 217.166f;
                _previewRec.BestNormalNos = true;
                _previewRec.BestSectorsNormal = new float[] { 45.123f, 65.456f, 82.789f, 217.166f };
            }
            return _previewRec;
        }

        internal static bool ApplyLap(CarIdentity info, bool flying, float lapTime, float[] splits, bool nosUsed, out bool[] sectorBest)
        {
            sectorBest = new bool[] { false, false, false, false };
            if (info == null) return false;
            var r = GetOrCreate(info);
            if (r == null) return false;
            bool best = false;
            float oldBest = r.Best(flying);
            if (oldBest < 0f || lapTime < oldBest - 0.0005f)
            {
                best = true;
                r.Name = info.Name;
                r.Kind = info.Kind;
                r.CarId = info.CarId;
                r.Hp = info.Hp;
                r.Weight = info.Weight;
                r.Drive = info.Drive;
                r.Engine = info.Engine;
                r.HasNos = info.HasNos;
                r.Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                if (flying) { r.BestFlying = lapTime; r.BestFlyingNos = nosUsed; }
                else { r.BestNormal = lapTime; r.BestNormalNos = nosUsed; }
            }
            float[] sb = r.BestSectors(flying);
            for (int i = 0; i < 4; i++)
            {
                float v = P(splits, i);
                if (v <= 0f) continue;
                if (sb[i] < 0f || v < sb[i] - 0.0005f)
                {
                    sb[i] = v;
                    sectorBest[i] = true;
                }
            }
            Save();
            if (best || sectorBest[0] || sectorBest[1] || sectorBest[2] || sectorBest[3])
            {
                try
                {
                    Plugin.L?.LogInfo("[records] " + info.Name + " [" + info.Kind + (info.CarId.Length > 0 ? " " + info.CarId : "")
                        + "] hp=" + info.Hp + " weight=" + info.Weight + " " + info.Drive + "/" + info.Engine
                        + " nos=" + (nosUsed ? "used" : (info.HasNos ? "equipped-unused" : "none"))
                        + " | " + (flying ? "飞行" : "普通") + "最佳=" + Fmt.Sec(r.Best(flying)) + (best ? " (新最佳)" : "")
                        + " | 分段最佳=" + Fmt.Sec(sb[0]) + "/" + Fmt.Sec(sb[1]) + "/" + Fmt.Sec(sb[2]) + "/" + Fmt.Sec(sb[3])
                        + " -> " + FilePath);
                }
                catch { }
            }
            return best;
        }

        internal static bool GatesFor(Vector3 start)
        {
            if (Gates.Count != 3 || !HasGateStart) return false;
            float dx = start.x - GateStart.x;
            float dz = start.z - GateStart.z;
            return (dx * dx + dz * dz) <= 30f * 30f;
        }

        internal static void SetGates(Vector3 start, List<SectorGate> gates)
        {
            Gates.Clear();
            if (gates != null) Gates.AddRange(gates);
            GateStart = start;
            HasGateStart = true;
            Save();
        }

        internal static void ClearGates()
        {
            Gates.Clear();
            HasGateStart = false;
            GateStart = Vector3.zero;
            // 分段闸门换了 → 旧分段最佳不再可比；保留整圈最佳，清空分段最佳
            foreach (var r in Cars.Values)
            {
                if (r == null) continue;
                r.BestSectorsNormal = CarRecord.NewSectors();
                r.BestSectorsFlying = CarRecord.NewSectors();
            }
            Save();
        }
    }

    // ------------------------------------------------------------------ 4 分段计时（整圈仍是完赛条件；第一整圈自动标定 3 个分段闸门）

    internal static class Sectors
    {
        internal const int Count = 4;
        const float TraceStep = 2.0f;
        const float GateLateral = 34f;
        const float GateHeight = 24f;
        const float MaxSpeed = 170f;

        static readonly float[] _cur = new float[] { -1f, -1f, -1f, -1f };
        static float[] _last;
        static int _nextGate;
        static bool _recording;
        static readonly List<Vector3> _trPos = new List<Vector3>();
        static readonly List<float> _trT = new List<float>();
        static readonly List<float> _trD = new List<float>();
        static Vector3 _prevPos;
        static bool _hasPrev;
        static float _lapStart;
        static float _lastTick;
        static float _lastGateT = -999f;
        static bool _nosEquipped;
        static bool _nosUsed;
        static bool _nosInit;
        static float _nosStartFuel;
        static string _offTrackReason = "";

        internal static float[] Current { get { return _cur; } }
        internal static float[] LastSplits { get { return _last; } }
        internal static bool HasLast { get { return _last != null; } }
        internal static bool NosUsed { get { return _nosUsed; } }
        internal static bool NosEquipped { get { return _nosEquipped; } }
        internal static bool Preview { get; private set; }
        internal static bool Calibrated { get { return Preview || (Records.Gates.Count == 3 && Records.HasGateStart); } }

        internal static void PreviewSet(float[] cur, float[] last)
        {
            Preview = true;
            for (int i = 0; i < Count; i++) _cur[i] = (cur != null && i < cur.Length) ? cur[i] : -1f;
            _last = new float[4];
            for (int i = 0; i < Count; i++) _last[i] = (last != null && i < last.Length) ? last[i] : -1f;
        }
        internal static bool Recording { get { return _recording; } }
        internal static int NextGate { get { return _nextGate; } }
        internal static string OffTrackReason { get { return _offTrackReason ?? ""; } }

        internal static void ValidateOnLoad()
        {
            Records.Load();
            if (Records.Gates.Count == 3 && !Records.GatesFor(State.Start))
            {
                if (!State.UseAcMode)
                {
                    try { Plugin.L?.LogInfo("[sectors] 记录里的分段闸门不属于当前起跑线（或已改起点），已清除；下一整圈自动重新标定"); } catch { }
                    Records.ClearGates();
                }
                else
                {
                    try { Plugin.L?.LogInfo("[sectors] ac 模式：分段闸门等地图根就绪后再校验"); } catch { }
                }
            }
            else if (Records.Gates.Count == 3)
            {
                try { Plugin.L?.LogInfo("[sectors] 已载入分段闸门（共 3 个，一圈四段；完整一圈完赛）"); } catch { }
            }
            else
            {
                try { Plugin.L?.LogInfo("[sectors] 分段闸门尚未标定：第一次完整跑完一整圈时，按该圈行车线自动分成 4 段并回算本圈分段"); } catch { }
            }
        }

        internal static void OnStartChanged(Vector3 newStart)
        {
            if (Records.Gates.Count > 0 && !Records.GatesFor(newStart))
            {
                Records.ClearGates();
                _last = null;
                try { Plugin.L?.LogWarning("[sectors] 起跑线已改动，旧分段闸门作废；下一整圈将重新标定 4 段"); } catch { }
            }
            else if (Records.Gates.Count == 0)
            {
                _last = null;
            }
            AbortLap();
        }

        static float HDist(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        static float DotXZ(Vector3 a, Vector3 b)
        {
            return a.x * b.x + a.z * b.z;
        }

        static void AppendTrace(Vector3 pos, float now)
        {
            float t = Mathf.Max(0f, now - _lapStart);
            float d = _trD.Count == 0 ? 0f : _trD[_trD.Count - 1] + HDist(pos, _trPos[_trPos.Count - 1]);
            _trPos.Add(pos);
            _trT.Add(t);
            _trD.Add(d);
        }

        internal static void BeginLap(RCC_CarControllerV3 car, float now)
        {
            _lapStart = now;
            _lastTick = now;
            _offTrackReason = "";
            for (int i = 0; i < Count; i++) _cur[i] = -1f;
            _nextGate = 0;
            _lastGateT = -999f;
            _trPos.Clear();
            _trT.Clear();
            _trD.Clear();
            _recording = true;   // 全程记录轨迹：闸门没吃准时，完圈可用轨迹回算分段
            _hasPrev = false;
            _prevPos = Vector3.zero;
            if (car != null)
            {
                try { _prevPos = car.transform.position; _hasPrev = true; } catch { }
            }
            NosBegin(car);
            if (_recording && _hasPrev) AppendTrace(_prevPos, now);
        }

        internal static void ClearLapMemory()
        {
            _last = null;
            AbortLap();
        }

        internal static void AbortLap()
        {
            _offTrackReason = "";
            for (int i = 0; i < Count; i++) _cur[i] = -1f;
            _nextGate = 0;
            _recording = false;
            _hasPrev = false;
            _trPos.Clear();
            _trT.Clear();
            _trD.Clear();
            _nosUsed = false;
            _nosInit = false;
        }

        static CarData GetData(RCC_CarControllerV3 car)
        {
            try { return car != null ? car.carData : null; } catch { return null; }
        }

        static void NosBegin(RCC_CarControllerV3 car)
        {
            _nosUsed = false;
            _nosInit = false;
            _nosEquipped = false;
            _nosStartFuel = 0f;
            try
            {
                CarData d = GetData(car);
                if (d != null)
                {
                    _nosEquipped = d.NOS_hasNOS;
                    _nosStartFuel = d.NOS_fuelLevel;
                    _nosInit = true;
                    try { if (d.NOS_localTimer > 0.01f) _nosUsed = true; } catch { }
                }
            }
            catch { }
        }

        static void NosSample(RCC_CarControllerV3 car)
        {
            try
            {
                CarData d = GetData(car);
                if (d == null) return;
                if (!_nosInit)
                {
                    _nosEquipped = d.NOS_hasNOS;
                    _nosStartFuel = d.NOS_fuelLevel;
                    _nosInit = true;
                }
                if (!_nosEquipped && d.NOS_hasNOS) _nosEquipped = true;
                if (d.NOS_localTimer > 0.01f) _nosUsed = true;
                if (_nosEquipped && d.NOS_fuelLevel < _nosStartFuel - 0.02f) _nosUsed = true;
            }
            catch { }
        }

        internal static void Tick(RCC_CarControllerV3 car, float now)
        {
            if (car == null) return;
            Vector3 pos;
            try { pos = car.transform.position; } catch { return; }
            float dt = now - _lastTick;
            if (dt < 0f) dt = 0f;
            _lastTick = now;

            NosSample(car);

            if (!_hasPrev)
            {
                _prevPos = pos;
                _hasPrev = true;
                return;
            }

            float step = HDist(pos, _prevPos);

            // 冲出赛道：掉到路面以下（C1 高架） / 被游戏/Fukuoka 救援传送（单帧位移 >80m）
            if (pos.y < State.Start.y - 38f)
            {
                _offTrackReason = "掉出赛道 (y=" + pos.y.ToString("F0", CultureInfo.InvariantCulture) + ")";
                _prevPos = pos;
                return;
            }
            if (step > 80f)
            {
                _offTrackReason = "车辆被重置/传送 (jump=" + step.ToString("F0", CultureInfo.InvariantCulture) + "m)";
                _prevPos = pos;
                return;
            }

            if (_recording)
            {
                if (_trPos.Count == 0 || step >= TraceStep || (now - _lapStart) - _trT[_trT.Count - 1] >= 0.5f)
                    AppendTrace(pos, now);
            }

            if (Calibrated && _nextGate < 3 && dt > 0.0001f)
            {
                for (int gi = _nextGate; gi < 3; gi++)
                {
                    var g = Records.Gates[gi];
                    if (g == null) continue;
                    Vector3 rel = pos - g.Pos;
                    Vector3 relPrev = _prevPos - g.Pos;
                    float side = DotXZ(rel, g.Fwd);
                    float prevSide = DotXZ(relPrev, g.Fwd);
                    Vector3 delta = pos - _prevPos;
                    float along = DotXZ(delta, g.Fwd);
                    if (!(prevSide < 0f && side >= 0f && along > 0.01f)) continue;
                    float speed = step / dt;
                    if (speed < State.MinSpeed || speed > MaxSpeed) continue;
                    float lx = rel.x - side * g.Fwd.x;
                    float lz = rel.z - side * g.Fwd.z;
                    float lateral = (float)Math.Sqrt(lx * lx + lz * lz);
                    float dy = Mathf.Abs(pos.y - g.Pos.y);
                    if (lateral > g.Lateral || dy > g.Height) continue;
                    if (now - _lastGateT < 1.5f) continue;
                    _lastGateT = now;
                    _cur[gi] = now - _lapStart;
                    _nextGate = gi + 1;
                    try
                    {
                        Plugin.L?.LogInfo("[sectors] S" + (gi + 1) + " " + Fmt.Sec(_cur[gi])
                            + " (lateral=" + lateral.ToString("F1", CultureInfo.InvariantCulture) + "m)");
                    }
                    catch { }
                    break;
                }
            }

            _prevPos = pos;
        }

        static bool SampleTraceAt(float target, out Vector3 pos, out float time)
        {
            pos = Vector3.zero;
            time = -1f;
            int n = _trD.Count;
            if (n < 2) return false;
            float total = _trD[n - 1];
            if (target <= 0f) { pos = _trPos[0]; time = _trT[0]; return true; }
            if (target >= total) { pos = _trPos[n - 1]; time = _trT[n - 1]; return true; }
            int lo = 0, hi = n - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_trD[mid] < target) lo = mid; else hi = mid;
            }
            float span = _trD[hi] - _trD[lo];
            float f = span > 1e-5f ? Mathf.Clamp01((target - _trD[lo]) / span) : 0f;
            pos = Vector3.Lerp(_trPos[lo], _trPos[hi], f);
            time = Mathf.Lerp(_trT[lo], _trT[hi], f);
            return true;
        }

        static Vector3 TraceTangent(float target)
        {
            Vector3 a, b;
            float ta, tb;
            float total = _trD.Count > 0 ? _trD[_trD.Count - 1] : 0f;
            float lo = Mathf.Max(0f, target - 20f);
            float hi = Mathf.Min(total, target + 20f);
            if (!SampleTraceAt(lo, out a, out ta) || !SampleTraceAt(hi, out b, out tb)) return Vector3.zero;
            Vector3 d = new Vector3(b.x - a.x, 0f, b.z - a.z);
            return d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.zero;
        }

        static bool TryCalibrate(float lapTime)
        {
            int n = _trD.Count;
            if (n < 20) return false;
            float total = _trD[n - 1];
            if (total < 8000f)
            {
                try { Plugin.L?.LogInfo("[sectors] 本圈路径长度仅 " + total.ToString("F0", CultureInfo.InvariantCulture) + "m，不足一整圈，不用于标定"); } catch { }
                return false;
            }
            var gates = new List<Records.SectorGate>();
            var splits = new float[] { -1f, -1f, -1f, -1f };
            for (int k = 1; k <= 3; k++)
            {
                float target = total * k / 4f;
                Vector3 p; float t;
                if (!SampleTraceAt(target, out p, out t)) return false;
                Vector3 f = TraceTangent(target);
                if (f.sqrMagnitude < 1e-4f) return false;
                gates.Add(new Records.SectorGate { Pos = p, Fwd = f, Lateral = GateLateral, Height = GateHeight });
                splits[k - 1] = t;
            }
            splits[3] = lapTime;
            Records.SetGates(State.Start, gates);
            for (int i = 0; i < 4; i++) _cur[i] = splits[i];
            _recording = false;
            _nextGate = 3;
            try
            {
                Plugin.L?.LogInfo("[sectors] 首次整圈自动标定完成: 本圈路径 " + total.ToString("F0", CultureInfo.InvariantCulture) + "m"
                    + " | S1=" + Fmt.Sec(splits[0]) + " S2=" + Fmt.Sec(splits[1]) + " S3=" + Fmt.Sec(splits[2]) + " S4=" + Fmt.Sec(splits[3])
                    + " | 闸门0=(" + Fmt.Vec3(gates[0].Pos) + ") fwd=(" + Fmt.Vec3(gates[0].Fwd) + ")");
            }
            catch { }
            return true;
        }

        /// <summary>在起终点线过线、本次完整圈完成时调用：返回 4 段用时（缺失段 -1）；首次整圈会标定闸门。</summary>
        static void FillSectorFromTrace(int i)
        {
            int n = _trPos.Count;
            if (n < 5 || i < 0 || i > 2) return;
            if (i >= Records.Gates.Count || Records.Gates[i] == null) return;
            Vector3 g = Records.Gates[i].Pos;
            float best = 1e9f;
            int bi = -1;
            for (int j = 0; j < n; j++)
            {
                float d = HDist(_trPos[j], g);
                if (d < best) { best = d; bi = j; }
            }
            float t = -1f;
            string how = "";
            if (bi >= 0 && best <= 45f)
            {
                t = _trT[bi];
                how = "gate-proximity " + best.ToString("F1", CultureInfo.InvariantCulture) + "m @idx " + bi;
            }
            else
            {
                float total = _trD[n - 1];
                Vector3 p; float tt;
                if (SampleTraceAt(total * (i + 1) / 4f, out p, out tt))
                {
                    t = tt;
                    how = "quarter-distance (nearest gate " + best.ToString("F0", CultureInfo.InvariantCulture) + "m too far)";
                }
            }
            if (t > 0f)
            {
                if (i > 0 && _cur[i - 1] > 0f && t <= _cur[i - 1]) t = _cur[i - 1] + 0.001f;
                _cur[i] = t;
                try { Plugin.L?.LogInfo("[sectors] S" + (i + 1) + " fallback from trace: " + Fmt.Sec(t) + " (" + how + ")"); } catch { }
            }
        }

        /// <summary>在起终点线过线、本次完整圈完成时调用：返回 4 段用时（缺失段 -1）；首次整圈会标定闸门；闸门漏了用轨迹回算。</summary>
        internal static float[] FinishLap(float lapTime, float now, Vector3 finishPos)
        {
            _cur[3] = lapTime;
            if (_recording && _trPos.Count > 0)
            {
                Vector3 last = _trPos[_trPos.Count - 1];
                if (HDist(last, finishPos) >= 0.5f) AppendTrace(finishPos, now);
            }
            if (!Calibrated && _recording)
            {
                TryCalibrate(lapTime);
            }
            else if (Calibrated && _recording)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (_cur[i] <= 0f) FillSectorFromTrace(i);
                }
            }
            _cur[3] = lapTime;
            _last = new float[4];
            for (int i = 0; i < 4; i++) _last[i] = _cur[i];
            return new float[] { _cur[0], _cur[1], _cur[2], _cur[3] };
        }

    }
}
