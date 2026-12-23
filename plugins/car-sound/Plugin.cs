using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using PlanetJem.Core;

namespace Ronin.CarSound
{
    public class SoundLayer
    {
        public string OnPath;
        public string OffPath;
        public AudioClip On;
        public AudioClip Off;
        public float Fade0, Fade1, Pitch0, Pitch1, Vol;
        public float Center;
        public float RpmLo, RpmHi;
        public string Label;
    }

    public class SoundPack
    {
        public string Name = "?";
        public string Folder = "";
        public string CarId = "";
        public List<string> Match = new List<string>();
        public List<SoundLayer> Layers = new List<SoundLayer>();
        public override string ToString() { return Name + "(" + Folder + ", layers=" + Layers.Count + ")"; }
    }

    public sealed class MatchInfo
    {
        public string ResName = "";
        public string ThisCarName = "";
        public int SaveId = -999999;
        public string SaveSrc = "none";
        public string CarId = "";
        public string CarIdSrc = "none";
        public bool SaveMapped;
        public bool LooksCustom;
        public string CarName = "";
        public string Candidates = "";
        public string Src = "none";
        public string MatchBy = "";
        public string Detail = "";
        public string RegistryPath = "";
        public bool RegistryExists;
        public int RegistryCount;
        public string LogPath = "";
        public bool LogExists;
        public int LogCount;
    }

    // 极简 JSON 解析器（不依赖 System.Text.Json，兼容 il2cpp/BepInEx 运行时）
    internal static class CarsoundJson
    {
        public static object Parse(string s)
        {
            if (s == null) throw new FormatException("null input");
            int i = 0;
            object v = ParseValue(s, ref i);
            SkipWs(s, ref i);
            if (i < s.Length) throw new FormatException("unexpected trailing data at " + i);
            return v;
        }

        public static Dictionary<string, object> AsObject(object o)
        {
            return o as Dictionary<string, object>;
        }

        public static string Str(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null) return def;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            string s = v as string;
            if (s != null) return s;
            if (v is bool) return ((bool)v) ? "true" : "false";
            if (v is double) return ((double)v).ToString("R", CultureInfo.InvariantCulture);
            return def;
        }

        public static double Num(Dictionary<string, object> d, string key, double def = 0)
        {
            if (d == null) return def;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return def;
            if (v is double) return (double)v;
            string s = v as string;
            if (s != null)
            {
                double r;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return r;
            }
            return def;
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (!d.TryGetValue(key, out v)) return null;
            return v as List<object>;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') i++;
                else break;
            }
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end of JSON");
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && MatchLit(s, ref i, "true")) return true;
            if (c == 'f' && MatchLit(s, ref i, "false")) return false;
            if (c == 'n' && MatchLit(s, ref i, "null")) return null;
            return ParseNumber(s, ref i);
        }

        private static bool MatchLit(string s, ref int i, string lit)
        {
            if (i + lit.Length > s.Length) return false;
            if (string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0) return false;
            i += lit.Length;
            return true;
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("expected object key at " + i);
                string k = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("expected ':' at " + i);
                i++;
                d[k] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("unterminated object");
                if (s[i] == ',')
                {
                    i++;
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; return d; } // tolerate trailing comma
                    continue;
                }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("expected ',' or '}' at " + i);
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (true)
            {
                list.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("unterminated array");
                if (s[i] == ',')
                {
                    i++;
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ']') { i++; return list; } // tolerate trailing comma
                    continue;
                }
                if (s[i] == ']') { i++; return list; }
                throw new FormatException("expected ',' or ']' at " + i);
            }
        }

        private static string ParseString(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++; // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 <= s.Length)
                        {
                            int code;
                            if (int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                        }
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("unterminated string");
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                else break;
            }
            if (i == start) throw new FormatException("unexpected character at " + start);
            string tok = s.Substring(start, i - start);
            double d;
            if (!double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                throw new FormatException("bad number '" + tok + "' at " + start);
            return d;
        }
    }

    [BepInPlugin("ronin.carsound", "NR Car Sound Replace", "0.3.0")]
    public class Plugin : BasePlugin
    {
        public static ManualLogSource L;
        public static string Dir;
        public static bool DebugOn;
        public static ConfigEntry<float> Gain;
        public static ConfigEntry<string> CarLogPath;
        public static ConfigEntry<string> OwnedJsonPath;
        public static readonly List<SoundPack> Packs = new List<SoundPack>();
        private static StreamWriter _w;
        private const int NoSaveId = -999999;
        private static readonly DateTime BootUtc = DateTime.UtcNow;

        public override void Load()
        {
            L = Log;
            Dir = Path.Combine(Paths.BepInExRootPath, "CarSound");
            try { Directory.CreateDirectory(Dir); } catch (Exception e) { try { L.LogWarning("[carsound] create dir failed: " + e.Message); } catch { } }
            var enabled = Config.Bind("General", "Enabled", true, "启用 AC 声浪替换");
            DebugOn = Config.Bind("General", "DebugLog", false, "输出详细调试日志到 CarSound/debug.log").Value;
            Gain = Config.Bind("General", "Gain", 1.0f, "声浪总音量倍数（1.0=标准，1.5=更响）");
            CarLogPath = Config.Bind("General", "CarLogPath",
                "",
                "CustomCars 日志路径（留空=自动找 <游戏目录>\\azx777-mods\\CustomCars\\CustomCars.log）");
            OwnedJsonPath = Config.Bind("General", "OwnedCarsJsonPath",
                "",
                "CustomCars 车辆注册表路径（留空=自动找 <游戏目录>\\azx777-mods\\CustomCars\\owned_custom_cars.json）");
            if (!enabled.Value)
            {
                L.LogInfo("[carsound] disabled by config");
                return;
            }
            try
            {
                var harmony = new Harmony("ronin.carsound");
                harmony.PatchAll(typeof(Plugin).Assembly);
            }
            catch (Exception e) { try { L.LogWarning("[carsound] Harmony patch failed: " + e); } catch { } }
            L.LogInfo("[carsound] v0.3 loaded dir=" + Dir);
            Line("v0.3 loaded dir=" + Dir);
            LoadPacks();
            ReportSaveSources();
        }

        public static void Line(string s)
        {
            if (!DebugOn) return;
            try
            {
                if (_w == null) { _w = new StreamWriter(Path.Combine(Dir, "debug.log"), true); _w.AutoFlush = true; }
                _w.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + s);
            }
            catch { }
        }

        public static void Info(string s)
        {
            try { if (L != null) L.LogInfo("[carsound] " + s); } catch { }
            Line(s);
        }

        public static void Warn(string s)
        {
            try { if (L != null) L.LogWarning("[carsound] " + s); } catch { }
            Line(s);
        }

        private static string SafeName(UnityEngine.Object o)
        {
            try { return o != null ? (o.name ?? "") : ""; } catch { return ""; }
        }

        public static float Now()
        {
            try { return Time.realtimeSinceStartup; } catch { return (float)(DateTime.UtcNow - BootUtc).TotalSeconds; }
        }

        // ------------------------------------------------------------------
        // packs
        // ------------------------------------------------------------------
        private static void LoadPacks()
        {
            try
            {
                Packs.Clear();
                string root = Path.Combine(Dir, "packs");
                if (!Directory.Exists(root))
                {
                    Warn("no packs dir: " + root + " (expected <packs>\\<carid>\\manifest.json; no sounds will be replaced)");
                    return;
                }
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception e) { Warn("packs dir unreadable: " + root + " : " + e.Message); return; }
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                int dirCount = 0, missingManifest = 0;
                foreach (var d in dirs)
                {
                    dirCount++;
                    string mf = Path.Combine(d, "manifest.json");
                    if (!File.Exists(mf)) { missingManifest++; Warn("pack dir without manifest.json: " + d); continue; }
                    try
                    {
                        var p = LoadPack(d, mf);
                        SoundPack dup = null;
                        if (!string.IsNullOrEmpty(p.CarId))
                        {
                            foreach (var q in Packs)
                            {
                                if (string.Equals(q.CarId, p.CarId, StringComparison.OrdinalIgnoreCase)) { dup = q; break; }
                            }
                        }
                        if (dup != null) Warn("duplicate carid '" + p.CarId + "' for " + d + " (already loaded from " + dup.Folder + "); both kept, first wins");
                        Packs.Add(p);
                        Info("pack loaded: " + p);
                    }
                    catch (Exception e) { Warn("pack load failed " + d + ": " + e.Message); }
                }
                if (Packs.Count == 0) Warn("no usable sound packs loaded (dirs=" + dirCount + ", missing manifests=" + missingManifest + ") in " + root);
                else Info("packs loaded: " + Packs.Count + "/" + dirCount + " from " + root);
            }
            catch (Exception e) { Warn("LoadPacks: " + e.Message); }
        }

        private static SoundPack LoadPack(string dir, string mf)
        {
            var p = new SoundPack { Folder = dir };
            string txt = File.ReadAllText(mf);
            object rootObj;
            try { rootObj = CarsoundJson.Parse(txt); }
            catch (Exception e) { throw new InvalidDataException("invalid JSON: " + e.Message, e); }
            var root = CarsoundJson.AsObject(rootObj);
            if (root == null) throw new InvalidDataException("manifest root is not a JSON object");
            p.CarId = CarsoundJson.Str(root, "carid", CarsoundJson.Str(root, "carId", CarsoundJson.Str(root, "id", ""))).Trim();
            p.Name = CarsoundJson.Str(root, "name", "").Trim();
            var matchArr = CarsoundJson.Arr(root, "match");
            if (matchArr != null)
            {
                foreach (var o in matchArr)
                {
                    string m = o as string;
                    if (!string.IsNullOrEmpty(m) && m.Trim().Length > 0) p.Match.Add(m.Trim());
                }
            }
            var layersArr = CarsoundJson.Arr(root, "layers");
            if (layersArr != null)
            {
                foreach (var lo in layersArr)
                {
                    var ld = lo as Dictionary<string, object>;
                    if (ld == null) continue;
                    string on = CarsoundJson.Str(ld, "on", "").Trim();
                    if (on.Length == 0) continue;
                    string label = CarsoundJson.Str(ld, "label", on).Trim();
                    var lay = new SoundLayer
                    {
                        Label = label.Length > 0 ? label : on,
                        OnPath = ResolvePackFile(dir, on),
                        Fade0 = (float)CarsoundJson.Num(ld, "fade0", 0),
                        Fade1 = (float)CarsoundJson.Num(ld, "fade1", 0),
                        Pitch0 = (float)CarsoundJson.Num(ld, "pitch0", 1.0),
                        Pitch1 = (float)CarsoundJson.Num(ld, "pitch1", 1.0),
                        Vol = (float)CarsoundJson.Num(ld, "vol", 1.0),
                        Center = (float)CarsoundJson.Num(ld, "center", 0),
                        RpmLo = (float)CarsoundJson.Num(ld, "rpm_lo", 0),
                        RpmHi = (float)CarsoundJson.Num(ld, "rpm_hi", 0)
                    };
                    string off = CarsoundJson.Str(ld, "off", "").Trim();
                    if (off.Length > 0) lay.OffPath = ResolvePackFile(dir, off);
                    p.Layers.Add(lay);
                }
            }
            if (p.Name.Length == 0) p.Name = p.CarId.Length > 0 ? p.CarId : Path.GetFileName(dir);
            if (p.CarId.Length == 0 && p.Match.Count == 0) throw new InvalidDataException("manifest has neither carid nor match");
            if (p.Layers.Count == 0) throw new InvalidDataException("manifest has no usable layers");
            int missing = 0;
            string firstMissing = "";
            foreach (var lay in p.Layers)
            {
                if (!File.Exists(lay.OnPath)) { missing++; if (firstMissing.Length == 0) firstMissing = Path.GetFileName(lay.OnPath); }
                if (!string.IsNullOrEmpty(lay.OffPath) && !File.Exists(lay.OffPath)) { missing++; if (firstMissing.Length == 0) firstMissing = Path.GetFileName(lay.OffPath); }
            }
            if (missing > 0) Warn("pack '" + p.Name + "' (" + p.CarId + "): " + missing + " wav file(s) missing, e.g. '" + firstMissing + "' (dir=" + dir + ")");
            return p;
        }

        private static string ResolvePackFile(string dir, string rel)
        {
            try
            {
                if (Path.IsPathRooted(rel)) return rel;
                return Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            }
            catch { return rel; }
        }

        // ------------------------------------------------------------------
        // audio clips
        // ------------------------------------------------------------------
        private static readonly Dictionary<string, AudioClip> ClipCache = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> ClipFailed = new HashSet<string>();

        public static AudioClip LoadClip(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string key = path.ToLowerInvariant();
            AudioClip cached;
            if (ClipCache.TryGetValue(key, out cached)) return cached;
            if (ClipFailed.Contains(key)) return null;
            if (!File.Exists(path))
            {
                ClipFailed.Add(key);
                try { if (L != null) L.LogWarning("[carsound] wav missing: " + path); } catch { }
                return null;
            }
            float[] data; int ch; int sr;
            if (!Wav.Read(path, out data, out ch, out sr))
            {
                ClipFailed.Add(key);
                try { if (L != null) L.LogWarning("[carsound] wav decode failed: " + path); } catch { }
                return null;
            }
            try
            {
                int frames = data.Length / ch;
                if (frames <= 0)
                {
                    ClipFailed.Add(key);
                    try { if (L != null) L.LogWarning("[carsound] wav empty: " + path); } catch { }
                    return null;
                }
                var clip = AudioClip.Create(Path.GetFileNameWithoutExtension(path), frames, ch, sr, false);
                clip.SetData(data, 0);
                ClipCache[key] = clip;
                Info("clip " + Path.GetFileName(path) + " " + (frames / (float)sr).ToString("F2") + "s " + sr + "Hz ch=" + ch);
                return clip;
            }
            catch (Exception e)
            {
                ClipFailed.Add(key);
                try { if (L != null) L.LogWarning("[carsound] clip create failed: " + path + " : " + e.Message); } catch { }
                return null;
            }
        }

        // ------------------------------------------------------------------
        // source file discovery (owned_custom_cars.json / CustomCars.log)
        // ------------------------------------------------------------------
        private static string _foundRegPath;
        private static string _foundLogPath;
        private static float _lastRegScan = -999f;
        private static float _lastLogScan = -999f;
        private const float SourceScanInterval = 2.0f;

        private static string CfgPath(ConfigEntry<string> e)
        {
            try { string s = e != null ? (e.Value ?? "") : ""; return s.Trim().Trim('"'); } catch { return ""; }
        }

        private static string GameRoot()
        {
            try { return Paths.GameRootPath ?? ""; } catch { return ""; }
        }

        private static string BepRoot()
        {
            try { return Paths.BepInExRootPath ?? ""; } catch { return ""; }
        }

        private static void AddIf(List<string> list, string p)
        {
            try { if (!string.IsNullOrEmpty(p)) list.Add(p); } catch { }
        }

        private static List<string> RegistryCandidates()
        {
            var list = new List<string>();
            try
            {
                AddIf(list, CfgPath(OwnedJsonPath));
                string cl = CfgPath(CarLogPath);
                if (cl.Length > 0)
                {
                    try { string d = Path.GetDirectoryName(cl); AddIf(list, string.IsNullOrEmpty(d) ? null : Path.Combine(d, "owned_custom_cars.json")); } catch { }
                }
                string gr = GameRoot();
                if (gr.Length > 0)
                {
                    AddIf(list, Path.Combine(gr, "azx777-mods", "CustomCars", "owned_custom_cars.json"));
                    AddIf(list, Path.Combine(gr, "CustomCars", "owned_custom_cars.json"));
                    AddIf(list, Path.Combine(gr, "mods", "CustomCars", "owned_custom_cars.json"));
                    AddIf(list, Path.Combine(gr, "azx777-mods", "owned_custom_cars.json"));
                }
                string br = BepRoot();
                if (br.Length > 0)
                {
                    AddIf(list, Path.Combine(br, "plugins", "CustomCars", "owned_custom_cars.json"));
                    AddIf(list, Path.Combine(br, "CustomCars", "owned_custom_cars.json"));
                    try
                    {
                        string parent = Path.GetDirectoryName(br.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        AddIf(list, string.IsNullOrEmpty(parent) ? null : Path.Combine(parent, "azx777-mods", "CustomCars", "owned_custom_cars.json"));
                    }
                    catch { }
                }
            }
            catch { }
            return list;
        }

        private static List<string> LogCandidates()
        {
            var list = new List<string>();
            try
            {
                AddIf(list, CfgPath(CarLogPath));
                string reg = !string.IsNullOrEmpty(_foundRegPath) ? _foundRegPath : _regMapPath;
                if (!string.IsNullOrEmpty(reg))
                {
                    try { string d = Path.GetDirectoryName(reg); AddIf(list, string.IsNullOrEmpty(d) ? null : Path.Combine(d, "CustomCars.log")); } catch { }
                }
                string gr = GameRoot();
                if (gr.Length > 0)
                {
                    AddIf(list, Path.Combine(gr, "azx777-mods", "CustomCars", "CustomCars.log"));
                    AddIf(list, Path.Combine(gr, "CustomCars", "CustomCars.log"));
                    AddIf(list, Path.Combine(gr, "mods", "CustomCars", "CustomCars.log"));
                    AddIf(list, Path.Combine(gr, "azx777-mods", "CustomCars.log"));
                }
                string br = BepRoot();
                if (br.Length > 0)
                {
                    AddIf(list, Path.Combine(br, "plugins", "CustomCars", "CustomCars.log"));
                    AddIf(list, Path.Combine(br, "CustomCars", "CustomCars.log"));
                }
            }
            catch { }
            return list;
        }

        // 有限深度扫描：只在常见目录找，避免遍历整个游戏目录
        private static string ScanForFile(string fileName)
        {
            try
            {
                var roots = new List<string>();
                AddIf(roots, GameRoot());
                AddIf(roots, BepRoot());
                foreach (var root in roots)
                {
                    string[] tops;
                    try { tops = Directory.GetDirectories(root); } catch { continue; }
                    foreach (var top in tops)
                    {
                        string name = "";
                        try { name = Path.GetFileName(top) ?? ""; } catch { }
                        if (name.Length == 0) continue;
                        if (name.Equals("NIGHT-RUNNERS PRIVATE ALPHA_Data", StringComparison.OrdinalIgnoreCase)) continue;
                        try { string p = Path.Combine(top, fileName); if (File.Exists(p)) return p; } catch { }
                        try { string p = Path.Combine(top, "CustomCars", fileName); if (File.Exists(p)) return p; } catch { }
                        if (name.IndexOf("mod", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("azx", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string[] subs;
                            try { subs = Directory.GetDirectories(top); } catch { continue; }
                            foreach (var s in subs)
                            {
                                try { string p = Path.Combine(s, fileName); if (File.Exists(p)) return p; } catch { }
                                try { string p = Path.Combine(s, "CustomCars", fileName); if (File.Exists(p)) return p; } catch { }
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string FindRegistryPath(bool rescan)
        {
            try
            {
                if (!rescan && !string.IsNullOrEmpty(_foundRegPath) && File.Exists(_foundRegPath)) return _foundRegPath;
                var cands = RegistryCandidates();
                foreach (var c in cands)
                {
                    try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) { _foundRegPath = c; return c; } } catch { }
                }
                float now = Now();
                if (rescan || now - _lastRegScan >= SourceScanInterval)
                {
                    _lastRegScan = now;
                    string found = ScanForFile("owned_custom_cars.json");
                    if (!string.IsNullOrEmpty(found)) { _foundRegPath = found; return found; }
                }
                foreach (var c in cands) if (!string.IsNullOrEmpty(c)) return c;
            }
            catch { }
            return null;
        }

        private static string FindLogPath(bool rescan)
        {
            try
            {
                if (!rescan && !string.IsNullOrEmpty(_foundLogPath) && File.Exists(_foundLogPath)) return _foundLogPath;
                var cands = LogCandidates();
                foreach (var c in cands)
                {
                    try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) { _foundLogPath = c; return c; } } catch { }
                }
                float now = Now();
                if (rescan || now - _lastLogScan >= SourceScanInterval)
                {
                    _lastLogScan = now;
                    string found = ScanForFile("CustomCars.log");
                    if (!string.IsNullOrEmpty(found)) { _foundLogPath = found; return found; }
                }
                foreach (var c in cands) if (!string.IsNullOrEmpty(c)) return c;
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------
        // owned_custom_cars.json -> saveId -> carId
        // ------------------------------------------------------------------
        private static Dictionary<int, string> _regMap;
        private static string _regMapPath;
        private static DateTime _regMapTime = DateTime.MinValue;
        private static int _regCount;
        private static string _regIssue = "";
        private static float _regWarnTime = -999f;

        private static Dictionary<int, string> ParseRegistry(string path, out string issue)
        {
            issue = "";
            var map = new Dictionary<int, string>();
            string txt = ReadAllTextShared(path);
            object rootObj = CarsoundJson.Parse(txt);
            var root = CarsoundJson.AsObject(rootObj);
            if (root == null) { issue = "root is not an object"; return map; }
            int skipped = 0;
            CollectRegistry(root, map, 0, ref skipped);
            if (skipped > 0) issue = skipped + " unrecognized entries";
            return map;
        }

        private static string ReadAllTextShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                return sr.ReadToEnd();
        }

        private static void CollectRegistry(Dictionary<string, object> d, Dictionary<int, string> map, int depth, ref int skipped)
        {
            if (d == null || depth > 2) return;
            foreach (var kv in d)
            {
                int sid;
                bool keyIsInt = int.TryParse((kv.Key ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out sid);
                var sub = kv.Value as Dictionary<string, object>;
                if (keyIsInt)
                {
                    string carId = null;
                    if (kv.Value is string) carId = ((string)kv.Value).Trim();
                    else if (sub != null)
                    {
                        carId = CarsoundJson.Str(sub, "carid", CarsoundJson.Str(sub, "carId", CarsoundJson.Str(sub, "id", CarsoundJson.Str(sub, "name", "")))).Trim();
                    }
                    if (!string.IsNullOrEmpty(carId)) map[sid] = carId;
                    else skipped++;
                    continue;
                }
                if (sub != null)
                {
                    // 兼容 {"cars": {...}} / {"owned": {...}} 之类的包装
                    if (depth == 0) CollectRegistry(sub, map, depth + 1, ref skipped);
                    else skipped++;
                    continue;
                }
                // 兼容反转格式 {"huayra": "233"}
                string key = (kv.Key ?? "").Trim();
                int inv = 0;
                bool invOk = false;
                if (kv.Value is double)
                {
                    double dv = (double)kv.Value;
                    if (dv > 0 && dv == Math.Floor(dv) && dv <= int.MaxValue) { inv = (int)dv; invOk = true; }
                }
                else
                {
                    string sv = kv.Value as string;
                    if (sv != null && int.TryParse(sv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out inv) && inv > 0) invOk = true;
                }
                if (invOk && key.Length > 0)
                {
                    map[inv] = key;
                }
                else skipped++;
            }
        }

        private static void EnsureRegistry(bool force = false)
        {
            try
            {
                string path = FindRegistryPath(false);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    _regMap = null; _regCount = 0; _regMapPath = path; _regMapTime = DateTime.MinValue; _regIssue = "file not found";
                    return;
                }
                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(path); } catch { mtime = DateTime.MinValue; }
                if (!force && _regMap != null && string.Equals(_regMapPath, path, StringComparison.OrdinalIgnoreCase) && mtime == _regMapTime) return;
                Dictionary<int, string> map;
                string issue;
                try
                {
                    map = ParseRegistry(path, out issue);
                }
                catch (Exception e)
                {
                    _regMap = null; _regMapPath = path; _regMapTime = mtime; _regCount = 0; _regIssue = "parse failed: " + e.Message;
                    if (Now() - _regWarnTime > 10f)
                    {
                        _regWarnTime = Now();
                        Warn("owned_custom_cars.json parse failed: " + path + " : " + e.Message);
                    }
                    return;
                }
                _regMap = map; _regMapPath = path; _regMapTime = mtime; _regCount = map.Count; _regIssue = issue;
                if (!string.IsNullOrEmpty(issue)) Line("registry " + path + ": " + issue);
            }
            catch (Exception e)
            {
                if (Now() - _regWarnTime > 10f)
                {
                    _regWarnTime = Now();
                    Warn("registry load err: " + e.GetType().Name + " " + e.Message);
                }
            }
        }

        private static string RegistryLookup(int saveId)
        {
            if (saveId <= 0) return null;
            try
            {
                EnsureRegistry(false);
                string id;
                if (_regMap != null && _regMap.TryGetValue(saveId, out id) && !string.IsNullOrEmpty(id)) return id;
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------
        // CustomCars.log -> saveId -> carId (+ last mounted)
        // ------------------------------------------------------------------
        private sealed class MountInfo
        {
            public string CarId = "";
            public int SaveId;
            public ulong CarGo;
            public bool HasCarGo;
            public bool Preview;
            public bool Auction;
            public bool Real { get { return !Preview && !Auction; } }
        }

        private static readonly Regex MountedIdRe = new Regex(@"Mounted\s+['""]([^'""]+)['""]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UnquotedMountedIdRe = new Regex(@"Mounted\s+([A-Za-z0-9_.\-]+)\s+onto", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AltCarIdRe = new Regex(@"(?<![A-Za-z0-9_])(?:carId|carID|car_id|id)\s*=\s*['""]?([^'""\s,;)]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SaveIdRe = new Regex(@"saveId\s*=\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CarGoRe = new Regex(@"carGo\s*=\s*(?:0x)?([0-9a-fA-F]{4,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PreviewRe = new Regex(@"preview\s*=\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AuctionRe = new Regex(@"auction\s*=\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static Dictionary<int, string> _saveIdMap;
        private static readonly List<MountInfo> _mounts = new List<MountInfo>();
        private static string _logMapPath;
        private static DateTime _logMapTime = DateTime.MinValue;
        private static long _logLastLen = -1;
        private static float _logLastParse = -999f;
        private static string _lastMounted;
        private static string _lastMountedReal;
        private static float _logWarnTime = -999f;
        private const long LogTailBytes = 1048576; // 1MB，防止长时间驾驶后 Mounted 行滚出尾部
        private const float LogParseInterval = 0.35f;

        private static void EnsureLogMap(bool force = false)
        {
            try
            {
                string path = FindLogPath(false);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    _saveIdMap = null; _mounts.Clear(); _lastMounted = null; _lastMountedReal = null;
                    _logMapPath = path; _logMapTime = DateTime.MinValue; _logLastLen = -1;
                    return;
                }
                long len; DateTime mtime;
                try
                {
                    var fi = new FileInfo(path);
                    len = fi.Length;
                    mtime = fi.LastWriteTimeUtc;
                }
                catch { return; }
                bool pathChanged = !string.Equals(_logMapPath, path, StringComparison.OrdinalIgnoreCase);
                if (!force && !pathChanged && _saveIdMap != null && mtime == _logMapTime) return;
                if (!force && !pathChanged && _saveIdMap != null && (Now() - _logLastParse) < LogParseInterval) return;
                bool truncated = pathChanged || len < _logLastLen;
                _logLastParse = Now();
                _logMapPath = path;
                _logMapTime = mtime;
                _logLastLen = len;
                if (truncated)
                {
                    _saveIdMap = new Dictionary<int, string>();
                    _mounts.Clear();
                    _lastMounted = null;
                    _lastMountedReal = null;
                }
                if (_saveIdMap == null) _saveIdMap = new Dictionary<int, string>();
                long start = Math.Max(0, len - LogTailBytes);
                int total = (int)Math.Min(len - start, LogTailBytes);
                if (total <= 0) return;
                var buf = new byte[total];
                int read = 0;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(start, SeekOrigin.Begin);
                    while (read < total)
                    {
                        int n = fs.Read(buf, read, total - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                if (read <= 0) return;
                string txt = Encoding.UTF8.GetString(buf, 0, read);
                ParseLogText(txt);
            }
            catch (Exception e)
            {
                if (Now() - _logWarnTime > 10f)
                {
                    _logWarnTime = Now();
                    Warn("CustomCars.log read err: " + e.GetType().Name + " " + e.Message);
                }
            }
        }

        private static void ParseLogText(string txt)
        {
            try
            {
                if (string.IsNullOrEmpty(txt)) return;
                string[] lines = txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var fresh = new List<MountInfo>();
                foreach (var raw in lines)
                {
                    string line = raw;
                    bool isMount = line.IndexOf("Mounted", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isAttach = line.IndexOf("[Attach]", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isMount && !isAttach) continue;
                    var sm = SaveIdRe.Match(line);
                    if (!sm.Success) continue;
                    int sid;
                    if (!int.TryParse(sm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out sid)) continue;
                    string carId = null;
                    var im = MountedIdRe.Match(line);
                    if (im.Success) carId = im.Groups[1].Value;
                    else
                    {
                        var um = UnquotedMountedIdRe.Match(line);
                        if (um.Success) carId = um.Groups[1].Value;
                        else
                        {
                            var am = AltCarIdRe.Match(line);
                            if (am.Success) carId = am.Groups[1].Value;
                        }
                    }
                    if (string.IsNullOrEmpty(carId)) continue;
                    carId = carId.Trim();
                    if (carId.Length == 0) continue;
                    var mi = new MountInfo { CarId = carId, SaveId = sid };
                    var gm = CarGoRe.Match(line);
                    if (gm.Success)
                    {
                        ulong p;
                        if (ulong.TryParse(gm.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out p) && p != 0)
                        {
                            mi.CarGo = p;
                            mi.HasCarGo = true;
                        }
                    }
                    var pm = PreviewRe.Match(line);
                    if (pm.Success) { int v; if (int.TryParse(pm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v != 0) mi.Preview = true; }
                    var aum = AuctionRe.Match(line);
                    if (aum.Success) { int v; if (int.TryParse(aum.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v != 0) mi.Auction = true; }
                    if (sid > 0 && _saveIdMap != null)
                    {
                        string old;
                        if (_saveIdMap.TryGetValue(sid, out old) && !string.Equals(old, carId, StringComparison.OrdinalIgnoreCase))
                            Line("log remap saveId=" + sid + " '" + old + "' -> '" + carId + "'");
                        _saveIdMap[sid] = carId;
                    }
                    fresh.Add(mi);
                }
                // 合并 mount 列表（同一行可能因 tail 重叠被重复解析）
                foreach (var m in fresh)
                {
                    bool dup = false;
                    for (int i = _mounts.Count - 1; i >= 0 && i >= _mounts.Count - 40; i--)
                    {
                        var o = _mounts[i];
                        if (o.SaveId == m.SaveId && o.CarGo == m.CarGo && o.Preview == m.Preview && o.Auction == m.Auction
                            && string.Equals(o.CarId, m.CarId, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    }
                    if (!dup) _mounts.Add(m);
                }
                while (_mounts.Count > 300) _mounts.RemoveAt(0);
                _lastMounted = null;
                _lastMountedReal = null;
                foreach (var m in _mounts)
                {
                    _lastMounted = m.CarId;
                    if (m.Real) _lastMountedReal = m.CarId;
                }
            }
            catch (Exception e) { Line("ParseLogText err: " + e.Message); }
        }

        private static string LogLookup(int saveId)
        {
            if (saveId <= 0) return null;
            try
            {
                EnsureLogMap(false);
                string id;
                if (_saveIdMap != null && _saveIdMap.TryGetValue(saveId, out id) && !string.IsNullOrEmpty(id)) return id;
            }
            catch { }
            return null;
        }

        public static string ResolveCarIdEx(int saveId, out string src)
        {
            src = "none";
            try
            {
                if (saveId <= 0) return null;
                string id = RegistryLookup(saveId);
                if (!string.IsNullOrEmpty(id)) { src = "json"; return id; }
                id = LogLookup(saveId);
                if (!string.IsNullOrEmpty(id)) { src = "log"; return id; }
            }
            catch { }
            return null;
        }

        public static string ResolveCarId(int saveId)
        {
            string src;
            return ResolveCarIdEx(saveId, out src);
        }

        // ------------------------------------------------------------------
        // saveId probing
        // ------------------------------------------------------------------
        private sealed class SaveIdCandidate
        {
            public int Id;
            public string Src = "";
        }

        private sealed class ProbeContext
        {
            public RCC_CarControllerV3 PlayerCar;
            public RCC_CarControllerV3 ThisCar;
            public CarParent CarParent;
            public CarLocalCustom CarLocalCustom;
            public string CarName = "";
            public readonly List<SaveIdCandidate> Candidates = new List<SaveIdCandidate>();
            public readonly StringBuilder Detail = new StringBuilder();

            public void Add(int id, string src)
            {
                if (id > 0) Candidates.Add(new SaveIdCandidate { Id = id, Src = src });
            }

            public void Note(string s)
            {
                try
                {
                    if (Detail.Length >= 1600) return;
                    if (Detail.Length > 0) Detail.Append("; ");
                    Detail.Append(s);
                }
                catch { }
            }
        }

        private static string SafeGoName(UnityEngine.GameObject go)
        {
            try { return go != null ? (go.name ?? "") : ""; } catch { return ""; }
        }

        private static int SafeCarParentSaveId(CarParent cp)
        {
            try { return cp != null ? cp.car_saveID : 0; } catch { return 0; }
        }

        private static int SafeCarLocalSaveId(CarLocalCustom cl)
        {
            try { return cl != null ? cl.carLocal_saveID : 0; } catch { return 0; }
        }

        private static string SafeCarName(CarLocalCustom cl)
        {
            try { return cl != null ? (cl.carName ?? "") : ""; } catch { return ""; }
        }

        private static void ConsiderCarParent(CarParent cp, string src, ProbeContext ctx, HashSet<IntPtr> seen)
        {
            if (cp == null) return;
            try { if (!seen.Add(cp.Pointer)) return; } catch { }
            int sid = SafeCarParentSaveId(cp);
            ctx.Note(src + "(sid=" + sid + ")");
            if (sid > 0) ctx.Add(sid, src);
        }

        private static void ConsiderCarLocal(CarLocalCustom cl, string src, ProbeContext ctx, HashSet<IntPtr> seen)
        {
            if (cl == null) return;
            try { if (!seen.Add(cl.Pointer)) return; } catch { }
            int sid = SafeCarLocalSaveId(cl);
            string cn = SafeCarName(cl);
            if (cn.Length > 0 && ctx.CarName.Length == 0) ctx.CarName = cn;
            if (ctx.CarLocalCustom == null) ctx.CarLocalCustom = cl;
            ctx.Note(src + "(sid=" + sid + (cn.Length > 0 ? " name='" + cn + "'" : "") + ")");
            if (sid > 0) ctx.Add(sid, src);
        }

        private static void ProbeCarObject(UnityEngine.GameObject go, string label, ProbeContext ctx, HashSet<IntPtr> seen)
        {
            if (go == null) return;
            try
            {
                CarParent selfCp = null; try { selfCp = go.GetComponent<CarParent>(); } catch { }
                CarParent parCp = null; try { parCp = go.GetComponentInParent<CarParent>(); } catch { }
                ConsiderCarParent(selfCp, label + ".CarParent(self)", ctx, seen);
                ConsiderCarParent(parCp, label + ".CarParent(parent)", ctx, seen);
                CarParent[] cps = null;
                try { cps = go.GetComponentsInChildren<CarParent>(true); } catch { }
                if (cps != null)
                {
                    foreach (var cp in cps) ConsiderCarParent(cp, label + ".CarParent(child)", ctx, seen);
                }

                CarLocalCustom selfCl = null; try { selfCl = go.GetComponent<CarLocalCustom>(); } catch { }
                CarLocalCustom parCl = null; try { parCl = go.GetComponentInParent<CarLocalCustom>(); } catch { }
                ConsiderCarLocal(selfCl, label + ".CarLocalCustom(self)", ctx, seen);
                ConsiderCarLocal(parCl, label + ".CarLocalCustom(parent)", ctx, seen);
                CarLocalCustom[] cls = null;
                try { cls = go.GetComponentsInChildren<CarLocalCustom>(true); } catch { }
                if (cls != null)
                {
                    foreach (var cl in cls) ConsiderCarLocal(cl, label + ".CarLocalCustom(child)", ctx, seen);
                }
            }
            catch (Exception e) { ctx.Note(label + " probe err=" + e.GetType().Name); }
        }

        private static void ProbeChain(Transform t, string label, ProbeContext ctx, HashSet<IntPtr> seen)
        {
            int depth = 0;
            while (t != null && depth < 12)
            {
                try
                {
                    var cp = t.GetComponent<CarParent>();
                    if (cp != null) ConsiderCarParent(cp, label + ".CarParent(parent" + depth + ")", ctx, seen);
                }
                catch { }
                try
                {
                    var cl = t.GetComponent<CarLocalCustom>();
                    if (cl != null) ConsiderCarLocal(cl, label + ".CarLocalCustom(parent" + depth + ")", ctx, seen);
                }
                catch { }
                try { t = t.parent; } catch { break; }
                depth++;
            }
        }

        private static bool RelatedToPlayer(RealisticEngineSound res, RCC_CarControllerV3 pc, CarParent cp)
        {
            try
            {
                if (cp == null) return false;
                if (res != null && res.transform.IsChildOf(cp.transform)) return true;
                if (res != null)
                {
                    var tc = res.thisCar;
                    if (tc != null && tc.transform.IsChildOf(cp.transform)) return true;
                }
                if (pc != null)
                {
                    if (pc.transform.IsChildOf(cp.transform)) return true;
                    if (cp.transform.IsChildOf(pc.transform)) return true;
                }
            }
            catch { }
            return false;
        }

        private static float _lastReverseTime = -999f;

        private static void ReverseLookup(RealisticEngineSound res, RCC_CarControllerV3 pc, ProbeContext ctx)
        {
            if (res == null && pc == null) return;
            try
            {
                float now = Now();
                if (now - _lastReverseTime < 0.5f) { ctx.Note("reverse=throttled"); return; }
                _lastReverseTime = now;
                CarLocalCustom[] cars = null;
                try { cars = UnityEngine.Object.FindObjectsOfType<CarLocalCustom>(); } catch (Exception e) { ctx.Note("reverse FindObjects err=" + e.GetType().Name); return; }
                if (cars == null) return;
                for (int i = 0; i < cars.Length; i++)
                {
                    var c = cars[i];
                    if (c == null) continue;
                    bool hit = false;
                    string how = "";
                    try
                    {
                        var es = c.MainEngineSounds;
                        if (es != null && res != null && es.Pointer == res.Pointer) { hit = true; how = "MainEngineSounds"; }
                    }
                    catch { }
                    if (!hit && pc != null)
                    {
                        try
                        {
                            var rcc = c.rcc;
                            if (rcc != null && rcc.Pointer == pc.Pointer) { hit = true; how = "rcc"; }
                        }
                        catch { }
                    }
                    if (!hit) continue;
                    if (ctx.CarLocalCustom == null) ctx.CarLocalCustom = c;
                    string cn = SafeCarName(c);
                    if (cn.Length > 0 && ctx.CarName.Length == 0) ctx.CarName = cn;
                    int sid = SafeCarLocalSaveId(c);
                    ctx.Note("reverse:" + how + "(sid=" + sid + ")");
                    if (sid > 0) ctx.Add(sid, "CarLocalCustom." + how);
                }
            }
            catch (Exception e) { ctx.Note("reverse err=" + e.GetType().Name); }
        }

        private static void CaptureCarName(RCC_CarControllerV3 pc, RealisticEngineSound res, ProbeContext ctx)
        {
            if (!string.IsNullOrEmpty(ctx.CarName)) return;
            try
            {
                CarLocalCustom cl = ctx.CarLocalCustom;
                if (cl == null && pc != null)
                {
                    try { cl = pc.GetComponentInChildren<CarLocalCustom>(true); } catch { }
                }
                if (cl == null && res != null)
                {
                    try { cl = res.GetComponentInParent<CarLocalCustom>(); } catch { }
                }
                if (cl != null)
                {
                    string cn = SafeCarName(cl);
                    if (cn.Length > 0) ctx.CarName = cn;
                }
            }
            catch { }
        }

        private static List<SaveIdCandidate> ProbeCandidates(RealisticEngineSound res, ProbeContext ctx)
        {
            GodConstant gc = null;
            try { gc = GodConstant.Instance; } catch (Exception e) { ctx.Note("gc err=" + e.GetType().Name); }
            if (gc == null) { ctx.Note("gc=null"); return ctx.Candidates; }

            // 1) GodConstant.player_currentDrivingCarSaveID
            try
            {
                int sid = gc.player_currentDrivingCarSaveID;
                ctx.Note("drivingSaveID=" + sid);
                ctx.Add(sid, "player_currentDrivingCarSaveID");
            }
            catch (Exception e) { ctx.Note("drivingSaveID err=" + e.GetType().Name); }

            try { ctx.CarParent = gc.carParent; } catch { }

            var seen = new HashSet<IntPtr>();

            // 2) playerCar
            RCC_CarControllerV3 pc = null;
            try { pc = gc.playerCar; } catch (Exception e) { ctx.Note("playerCar err=" + e.GetType().Name); }
            ctx.PlayerCar = pc;
            if (pc != null)
            {
                ctx.Note("playerCar='" + SafeGoName(pc.gameObject) + "'");
                ProbeCarObject(pc.gameObject, "playerCar", ctx, seen);
            }

            // 3) res.thisCar
            RCC_CarControllerV3 tc = null;
            try { tc = res != null ? res.thisCar : null; } catch (Exception e) { ctx.Note("thisCar err=" + e.GetType().Name); }
            ctx.ThisCar = tc;
            if (tc != null && (pc == null || tc.Pointer != pc.Pointer))
            {
                ctx.Note("thisCar='" + SafeGoName(tc.gameObject) + "'");
                ProbeCarObject(tc.gameObject, "thisCar", ctx, seen);
            }

            // 4) res 自身向上找
            if (res != null)
            {
                try { ProbeChain(res.transform, "res", ctx, seen); } catch (Exception e) { ctx.Note("res chain err=" + e.GetType().Name); }
            }

            // 5) GodConstant.carParent（仅当与当前车相关）
            try
            {
                var cp = ctx.CarParent;
                if (cp != null)
                {
                    int sid = SafeCarParentSaveId(cp);
                    ctx.Note("gc.carParent='" + SafeGoName(cp.gameObject) + "' saveID=" + sid);
                    if (sid > 0 && RelatedToPlayer(res, pc, cp)) ctx.Add(sid, "GodConstant.carParent");
                }
            }
            catch (Exception e) { ctx.Note("gc.carParent err=" + e.GetType().Name); }

            // 6) 反查 CarLocalCustom（MainEngineSounds / rcc）——已有可映射候选时不必扫描场景
            bool anyMapped = false;
            foreach (var c in ctx.Candidates)
            {
                if (c.Id <= 0) continue;
                if (RegistryLookup(c.Id) != null || LogLookup(c.Id) != null) { anyMapped = true; break; }
            }
            if (!anyMapped) ReverseLookup(res, pc, ctx);

            if (string.IsNullOrEmpty(ctx.CarName)) CaptureCarName(pc, res, ctx);
            return ctx.Candidates;
        }

        private static void PickSaveId(ProbeContext ctx, out int saveId, out string saveSrc, out string carId, out string carIdSrc)
        {
            saveId = NoSaveId;
            saveSrc = "none";
            carId = null;
            carIdSrc = "none";
            try
            {
                var cands = ctx.Candidates;
                // 按 saveID 来源优先级依次尝试映射，每个 saveID 先 JSON 后日志
                for (int i = 0; i < cands.Count; i++)
                {
                    var c = cands[i];
                    if (c.Id <= 0) continue;
                    string id = RegistryLookup(c.Id);
                    if (!string.IsNullOrEmpty(id)) { saveId = c.Id; saveSrc = c.Src; carId = id; carIdSrc = "json"; return; }
                    id = LogLookup(c.Id);
                    if (!string.IsNullOrEmpty(id)) { saveId = c.Id; saveSrc = c.Src; carId = id; carIdSrc = "log"; return; }
                }
                // 都不映射时，取优先级最高的有效 saveId
                for (int i = 0; i < cands.Count; i++)
                {
                    if (cands[i].Id > 0) { saveId = cands[i].Id; saveSrc = cands[i].Src; return; }
                }
            }
            catch { }
        }

        public static int PlayerCarSaveId(RealisticEngineSound res)
        {
            try
            {
                var ctx = new ProbeContext();
                ProbeCandidates(res, ctx);
                int saveId; string saveSrc, carId, carIdSrc;
                PickSaveId(ctx, out saveId, out saveSrc, out carId, out carIdSrc);
                return saveId;
            }
            catch { return NoSaveId; }
        }

        // ------------------------------------------------------------------
        // fallbacks: last mounted / custom-car marker / carName
        // ------------------------------------------------------------------
        private static HashSet<ulong> CollectCarPointers(RealisticEngineSound res, ProbeContext ctx)
        {
            var set = new HashSet<ulong>();
            try { AddHierarchyPointers(set, res != null ? res.transform : null); } catch { }
            try { if (ctx != null && ctx.ThisCar != null) AddHierarchyPointers(set, ctx.ThisCar.transform); } catch { }
            try { if (ctx != null && ctx.PlayerCar != null) AddHierarchyPointers(set, ctx.PlayerCar.transform); } catch { }
            try { if (ctx != null && ctx.CarParent != null) AddHierarchyPointers(set, ctx.CarParent.transform); } catch { }
            try { if (ctx != null && ctx.CarLocalCustom != null) AddHierarchyPointers(set, ctx.CarLocalCustom.transform); } catch { }
            return set;
        }

        private static void AddHierarchyPointers(HashSet<ulong> set, Transform t)
        {
            int depth = 0;
            while (t != null && depth++ < 10)
            {
                try
                {
                    var go = t.gameObject;
                    if (go != null)
                    {
                        ulong p = (ulong)go.Pointer.ToInt64();
                        if (p != 0) set.Add(p);
                    }
                }
                catch { }
                try
                {
                    ulong p2 = (ulong)t.Pointer.ToInt64();
                    if (p2 != 0) set.Add(p2);
                }
                catch { }
                try { t = t.parent; } catch { break; }
            }
        }

        private static float _lastCustomScan = -999f;
        private static IntPtr _lastCustomKey = IntPtr.Zero;
        private static bool _lastCustomVal;

        private static bool LooksLikeCustomCar(RealisticEngineSound res, ProbeContext ctx)
        {
            try
            {
                UnityEngine.GameObject root = null;
                if (ctx != null && ctx.PlayerCar != null) { try { root = ctx.PlayerCar.gameObject; } catch { } }
                if (root == null && ctx != null && ctx.ThisCar != null) { try { root = ctx.ThisCar.gameObject; } catch { } }
                if (root == null && res != null) { try { root = res.transform.root.gameObject; } catch { } }
                if (root == null) return false;
                IntPtr key = IntPtr.Zero;
                try { key = root.Pointer; } catch { }
                float now = Now();
                if (key != IntPtr.Zero && key == _lastCustomKey)
                {
                    if (_lastCustomVal) return true;
                    if ((now - _lastCustomScan) < 1.0f) return false;
                }
                bool found = false;
                try
                {
                    var all = root.GetComponentsInChildren<Transform>(true);
                    if (all != null && all.Length <= 20000)
                    {
                        for (int i = 0; i < all.Length; i++)
                        {
                            var t = all[i];
                            if (t == null) continue;
                            string nm = "";
                            try { nm = t.name ?? ""; } catch { }
                            if (nm == "CC_VisualRoot" || nm == "CC_BodyStatic" || nm.StartsWith("CC_Pivot_", StringComparison.Ordinal))
                            {
                                found = true;
                                break;
                            }
                        }
                    }
                }
                catch { }
                _lastCustomKey = key; _lastCustomScan = now; _lastCustomVal = found;
                if (ctx != null) ctx.Note("customMarker=" + found + " root='" + SafeGoName(root) + "'");
                return found;
            }
            catch { return false; }
        }

        private static string LastMountedCarIdFor(RealisticEngineSound res, ProbeContext ctx, int saveId, out string how)
        {
            how = "";
            try
            {
                EnsureLogMap(false);
                if (_mounts.Count == 0) return null;
                bool anyCarGo = false;
                for (int i = 0; i < _mounts.Count; i++)
                {
                    if (_mounts[i].HasCarGo) { anyCarGo = true; break; }
                }
                if (anyCarGo)
                {
                    var ptrs = CollectCarPointers(res, ctx);
                    ctx.Note("carGoPtrs=" + ptrs.Count + " mounts=" + _mounts.Count);
                    // 最新优先，real 优先；指针匹配到当前车则优先采用
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = _mounts.Count - 1; i >= 0; i--)
                        {
                            var m = _mounts[i];
                            if (!m.HasCarGo || !ptrs.Contains(m.CarGo)) continue;
                            if (pass == 0 && !m.Real) continue;
                            if (saveId > 0 && m.SaveId > 0 && m.SaveId != saveId) continue; // 两边都有 saveId 但不一致，不轻信
                            how = "carGo(" + (m.Real ? "real" : "preview") + ")";
                            return m.CarId;
                        }
                    }
                }
                else ctx.Note("mounts have no carGo; mounts=" + _mounts.Count);

                string lastReal = null, lastAny = null;
                for (int i = 0; i < _mounts.Count; i++)
                {
                    lastAny = _mounts[i].CarId;
                    if (_mounts[i].Real) lastReal = _mounts[i].CarId;
                }
                string best = !string.IsNullOrEmpty(lastReal) ? lastReal : lastAny;
                if (string.IsNullOrEmpty(best)) return null;
                if (saveId > 0)
                {
                    // saveId 有效但没映射：只有确认是自定义车时才用 lastMounted 兜底，避免原版车被误换声浪
                    if (LooksLikeCustomCar(res, ctx)) { how = "customMarker"; return best; }
                    return null;
                }
                how = "loose";
                return best;
            }
            catch (Exception e)
            {
                ctx.Note("lastMounted err=" + e.GetType().Name);
                return null;
            }
        }

        private static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // carName 兜底匹配：先试 carid 整体（去符号），再按 carid 的分隔 token 逐个匹配
        private static bool CarNameMatchesId(string normName, string carId)
        {
            if (string.IsNullOrEmpty(normName) || string.IsNullOrEmpty(carId)) return false;
            string nid = Norm(carId);
            if (nid.Length >= 5 && normName.Contains(nid)) return true;
            int count = 0;
            int start = 0;
            for (int i = 0; i <= carId.Length; i++)
            {
                char c = i < carId.Length ? carId[i] : '\0';
                if (i < carId.Length && char.IsLetterOrDigit(c)) continue;
                if (i > start)
                {
                    string tok = Norm(carId.Substring(start, i - start));
                    if (tok.Length > 0)
                    {
                        if (tok.Length < 3) return false; // 太短的 token 不可靠
                        if (!normName.Contains(tok)) return false;
                        count++;
                    }
                }
                start = i + 1;
            }
            return count > 0;
        }

        // ------------------------------------------------------------------
        // matching
        // ------------------------------------------------------------------
        private static void RefreshSourceInfo(MatchInfo info)
        {
            try
            {
                EnsureRegistry(false);
                info.RegistryPath = !string.IsNullOrEmpty(_foundRegPath) ? _foundRegPath : (_regMapPath ?? "");
                info.RegistryExists = !string.IsNullOrEmpty(info.RegistryPath) && File.Exists(info.RegistryPath);
                info.RegistryCount = _regCount;
                EnsureLogMap(false);
                info.LogPath = !string.IsNullOrEmpty(_foundLogPath) ? _foundLogPath : (_logMapPath ?? "");
                info.LogExists = !string.IsNullOrEmpty(info.LogPath) && File.Exists(info.LogPath);
                info.LogCount = _saveIdMap != null ? _saveIdMap.Count : 0;
            }
            catch { }
        }

        public static SoundPack Match(RealisticEngineSound res)
        {
            MatchInfo info;
            return MatchEx(res, out info);
        }

        public static SoundPack MatchEx(RealisticEngineSound res, out MatchInfo info)
        {
            info = new MatchInfo();
            ProbeContext ctx = null;
            try
            {
                string a = SafeName(res != null ? res.gameObject : null);
                string b = "";
                try { if (res != null && res.thisCar != null) b = SafeName(res.thisCar.gameObject); } catch { }
                info.ResName = a;
                info.ThisCarName = b;
                string blob = (a + " | " + b).ToLowerInvariant();

                ctx = new ProbeContext();
                ProbeCandidates(res, ctx);
                int saveId; string saveSrc, carId, carIdSrc;
                PickSaveId(ctx, out saveId, out saveSrc, out carId, out carIdSrc);
                info.SaveId = saveId;
                info.SaveSrc = string.IsNullOrEmpty(saveSrc) ? "none" : saveSrc;
                info.CarId = carId ?? "";
                info.CarIdSrc = string.IsNullOrEmpty(carIdSrc) ? "none" : carIdSrc;
                info.SaveMapped = carIdSrc == "json" || carIdSrc == "log";
                info.CarName = ctx.CarName ?? "";
                try
                {
                    var csb = new StringBuilder();
                    var ids = new HashSet<int>();
                    foreach (var c in ctx.Candidates)
                    {
                        if (c.Id <= 0) continue;
                        ids.Add(c.Id);
                        if (csb.Length > 0) csb.Append(",");
                        csb.Append(c.Src).Append(":").Append(c.Id);
                    }
                    if (ids.Count > 1) info.Candidates = csb.ToString();
                }
                catch { }
                RefreshSourceInfo(info);

                if (saveId <= 0 || !info.SaveMapped)
                {
                    try { info.LooksCustom = LooksLikeCustomCar(res, ctx); } catch { }
                }

                if (string.IsNullOrEmpty(carId))
                {
                    string lmHow;
                    string lm = LastMountedCarIdFor(res, ctx, saveId, out lmHow);
                    if (!string.IsNullOrEmpty(lm))
                    {
                        carId = lm;
                        carIdSrc = "last";
                        info.CarId = lm;
                        info.CarIdSrc = "last";
                        info.MatchBy = "lastMounted:" + lmHow;
                        ctx.Note("lastMounted='" + lm + "' how=" + lmHow);
                    }
                    RefreshSourceInfo(info);
                }

                if (!string.IsNullOrEmpty(carId))
                {
                    foreach (var p in Packs)
                    {
                        if (!string.IsNullOrEmpty(p.CarId) && string.Equals(p.CarId, carId, StringComparison.OrdinalIgnoreCase))
                        {
                            info.Src = carIdSrc;
                            info.MatchBy = "carid";
                            info.Detail = ctx.Detail.ToString();
                            return p;
                        }
                    }
                }

                // manifest match（保留原逻辑：res 名 / thisCar 名 子串）
                foreach (var p in Packs)
                {
                    foreach (var m in p.Match)
                    {
                        if (!string.IsNullOrEmpty(m) && blob.Contains(m.ToLowerInvariant()))
                        {
                            info.Src = "match";
                            info.MatchBy = "manifest:'" + m + "'";
                            info.Detail = ctx.Detail.ToString();
                            return p;
                        }
                    }
                }

                // 最后兜底：carName（CarLocalCustom 上的车名）包含 carid
                if (!string.IsNullOrEmpty(ctx.CarName))
                {
                    string ncn = Norm(ctx.CarName);
                    if (ncn.Length > 0)
                    {
                        foreach (var p in Packs)
                        {
                            if (CarNameMatchesId(ncn, p.CarId))
                            {
                                info.Src = "match";
                                info.MatchBy = "carName:'" + p.CarId + "'";
                                info.Detail = ctx.Detail.ToString();
                                return p;
                            }
                        }
                    }
                }

                info.Src = "none";
                info.Detail = ctx.Detail.ToString();
            }
            catch (Exception e)
            {
                info.Src = "none";
                info.Detail = "MatchEx err: " + e.GetType().Name + ": " + e.Message;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // diagnostics
        // ------------------------------------------------------------------
        private static readonly HashSet<string> DiagDone = new HashSet<string>();
        private static readonly HashSet<string> MissLogged = new HashSet<string>();
        private static readonly HashSet<int> UnmappedLogged = new HashSet<int>();
        private static bool _warnedNoSaveId;

        private static string MiniSummary(string path, bool exists, int count)
        {
            if (string.IsNullOrEmpty(path)) return "none";
            string fn = path;
            try { fn = Path.GetFileName(path) ?? path; } catch { }
            return (exists ? "ok" : "missing") + ":" + fn + "(" + count + ")";
        }

        public static void LogMatchInfo(MatchInfo info)
        {
            try
            {
                if (info == null) return;
                string key = (info.ResName ?? "") + "|" + info.SaveId + "|" + (info.CarId ?? "") + "|" + (info.Src ?? "");
                if (DiagDone.Count >= 80) return;
                if (!DiagDone.Add(key)) return;
                var sb = new StringBuilder();
                sb.Append("match res='").Append(info.ResName).Append("' thisCar='").Append(info.ThisCarName)
                  .Append("' saveId=").Append(info.SaveId)
                  .Append(" carId='").Append(info.CarId ?? "")
                  .Append("' src=").Append(string.IsNullOrEmpty(info.Src) ? "none" : info.Src);
                sb.Append(" saveSrc=").Append(string.IsNullOrEmpty(info.SaveSrc) ? "none" : info.SaveSrc);
                sb.Append(" carIdSrc=").Append(string.IsNullOrEmpty(info.CarIdSrc) ? "none" : info.CarIdSrc);
                if (!string.IsNullOrEmpty(info.CarName)) sb.Append(" carName='").Append(info.CarName).Append("'");
                if (!string.IsNullOrEmpty(info.Candidates)) sb.Append(" cands=[").Append(info.Candidates).Append("]");
                if (!string.IsNullOrEmpty(info.MatchBy)) sb.Append(" matchBy=").Append(info.MatchBy);
                sb.Append(" registry=").Append(MiniSummary(info.RegistryPath, info.RegistryExists, info.RegistryCount));
                sb.Append(" log=").Append(MiniSummary(info.LogPath, info.LogExists, info.LogCount));
                Info(sb.ToString());
                if (DebugOn && !string.IsNullOrEmpty(info.Detail)) Line("detail res='" + info.ResName + "' " + info.Detail);
            }
            catch { }
        }

        public static void LogSaveIdDiag(MatchInfo info)
        {
            try
            {
                if (info == null) return;
                if (info.SaveId <= 0)
                {
                    if (info.LooksCustom && !_warnedNoSaveId)
                    {
                        _warnedNoSaveId = true;
                        Warn("custom car detected but saveId is unavailable (saveId=" + info.SaveId + "); fallback carId='" + (info.CarId ?? "") + "' src=" + info.Src
                            + " | registry=" + MiniSummary(info.RegistryPath, info.RegistryExists, info.RegistryCount)
                            + " log=" + MiniSummary(info.LogPath, info.LogExists, info.LogCount));
                    }
                    return;
                }
                if (info.SaveMapped || !info.LooksCustom) return;
                if (UnmappedLogged.Count >= 20) return;
                if (!UnmappedLogged.Add(info.SaveId)) return;
                Warn("saveId=" + info.SaveId + " (from " + info.SaveSrc + ") has no mapping in registry or CustomCars.log; fallback carId='" + (info.CarId ?? "") + "' src=" + info.Src
                    + " | registry='" + (info.RegistryPath ?? "") + "' exists=" + info.RegistryExists + " entries=" + info.RegistryCount
                    + " | log='" + (info.LogPath ?? "") + "' exists=" + info.LogExists + " entries=" + info.LogCount);
            }
            catch { }
        }

        public static void LogNoMatch(MatchInfo info)
        {
            try
            {
                if (info == null) return;
                string key = (info.ResName ?? "") + "|" + info.SaveId + "|" + (info.CarId ?? "") + "|" + (info.Src ?? "") + "|" + (info.CarIdSrc ?? "");
                if (MissLogged.Count >= 16) return;
                if (!MissLogged.Add(key)) return;
                var sb = new StringBuilder();
                sb.Append("no matching pack for res='").Append(info.ResName).Append("' (packs=").Append(Packs.Count).Append(")")
                  .Append(" saveId=").Append(info.SaveId)
                  .Append(" carId='").Append(info.CarId ?? "")
                  .Append("' saveSrc=").Append(string.IsNullOrEmpty(info.SaveSrc) ? "none" : info.SaveSrc)
                  .Append(" carIdSrc=").Append(string.IsNullOrEmpty(info.CarIdSrc) ? "none" : info.CarIdSrc)
                  .Append(" src=").Append(string.IsNullOrEmpty(info.Src) ? "none" : info.Src);
                if (!string.IsNullOrEmpty(info.CarName)) sb.Append(" carName='").Append(info.CarName).Append("'");
                if (!string.IsNullOrEmpty(info.Candidates)) sb.Append(" cands=[").Append(info.Candidates).Append("]");
                sb.Append(" registry=").Append(MiniSummary(info.RegistryPath, info.RegistryExists, info.RegistryCount));
                sb.Append(" log=").Append(MiniSummary(info.LogPath, info.LogExists, info.LogCount));
                if (Packs.Count == 0)
                {
                    string root = "";
                    try { root = Path.Combine(Dir ?? "", "packs"); } catch { }
                    sb.Append("; packs dir empty/missing: ").Append(root);
                }
                Warn(sb.ToString());
                if (DebugOn && !string.IsNullOrEmpty(info.Detail)) Line("detail res='" + info.ResName + "' " + info.Detail);
            }
            catch { }
        }

        private static void ReportSaveSources()
        {
            try
            {
                string reg = FindRegistryPath(true);
                bool regOk = false;
                try { regOk = !string.IsNullOrEmpty(reg) && File.Exists(reg); } catch { }
                int regN = 0;
                string regIssue = "";
                if (regOk)
                {
                    EnsureRegistry(true);
                    regN = _regCount;
                    regIssue = _regIssue ?? "";
                }
                string log = FindLogPath(true);
                bool logOk = false;
                try { logOk = !string.IsNullOrEmpty(log) && File.Exists(log); } catch { }
                int logN = 0;
                if (logOk)
                {
                    EnsureLogMap(true);
                    logN = _saveIdMap != null ? _saveIdMap.Count : 0;
                }
                Info("save sources: registry='" + (reg ?? "") + "' exists=" + regOk + " entries=" + regN + (regIssue.Length > 0 ? " issue=" + regIssue : "")
                    + " | customcarsLog='" + (log ?? "") + "' exists=" + logOk + " entries=" + logN);
                if (!regOk) Warn("owned_custom_cars.json not found/readable (looked at '" + (reg ?? "") + "'); saveId->carId relies on CustomCars.log / lastMounted / match/carName fallbacks");
                if (!logOk) Warn("CustomCars.log not found/readable (looked at '" + (log ?? "") + "'); saveId->carId relies on owned_custom_cars.json / lastMounted / match/carName fallbacks");
            }
            catch (Exception e) { Warn("ReportSaveSources: " + e.Message); }
        }

        public static string LastMountedCarId()
        {
            try
            {
                EnsureLogMap(false);
                return !string.IsNullOrEmpty(_lastMountedReal) ? _lastMountedReal : _lastMounted;
            }
            catch { return null; }
        }
    }

    internal static class Wav
    {
        // 只支持 PCM16 / PCM8 的 RIFF wav（我们的包都是 PCM16 44.1k 立体声）
        public static bool Read(string path, out float[] data, out int channels, out int sampleRate)
        {
            data = null; channels = 0; sampleRate = 0;
            try
            {
                byte[] b = File.ReadAllBytes(path);
                if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F') return false;
                int pos = 12;
                int bits = 16;
                int dpos = -1, dlen = 0;
                while (pos + 8 <= b.Length)
                {
                    string id = Encoding.ASCII.GetString(b, pos, 4);
                    int sz = BitConverter.ToInt32(b, pos + 4);
                    int body = pos + 8;
                    if (id == "fmt ")
                    {
                        int fmt = BitConverter.ToInt16(b, body);
                        channels = BitConverter.ToInt16(b, body + 2);
                        sampleRate = BitConverter.ToInt32(b, body + 4);
                        bits = BitConverter.ToInt16(b, body + 14);
                    }
                    else if (id == "data")
                    {
                        dpos = body; dlen = Math.Min(sz, b.Length - body);
                    }
                    pos = body + sz + (sz & 1);
                }
                if (dpos < 0 || channels <= 0 || sampleRate <= 0) return false;
                int bytesPerSample = bits / 8;
                if (bits != 16 && bits != 8) return false;
                int n = dlen / bytesPerSample;
                data = new float[n];
                for (int i = 0; i < n; i++)
                {
                    int off = dpos + i * bytesPerSample;
                    if (bits == 16) data[i] = BitConverter.ToInt16(b, off) / 32768f;
                    else data[i] = (b[off] - 128) / 128f;
                }
                return true;
            }
            catch { return false; }
        }
    }

    internal static class Applier
    {
        public static readonly HashSet<IntPtr> Applied = new HashSet<IntPtr>();
        private static readonly HashSet<string> SkipLogged = new HashSet<string>();
        private static readonly HashSet<string> SkipInfoLogged = new HashSet<string>();
        private static readonly HashSet<string> LayerErrLogged = new HashSet<string>();
        private static readonly HashSet<string> FailLogged = new HashSet<string>();
        private static readonly Dictionary<IntPtr, float> FailTry = new Dictionary<IntPtr, float>();
        private static readonly Dictionary<IntPtr, float> MissTry = new Dictionary<IntPtr, float>();
        private static int _appliedLogCount;
        private static float _lastNoPlayerWarn = -999f;
        private static int _noPlayerWarnCount;
        private static float _mainEsScanTime = -999f;
        private static IntPtr _mainEsPcKey = IntPtr.Zero;
        private static IntPtr _mainEsPtr = IntPtr.Zero;

        public static bool IsPlayerCar(RealisticEngineSound res)
        {
            string why;
            return IsPlayerCar(res, out why);
        }

        public static bool IsPlayerCar(RealisticEngineSound res, out string why)
        {
            why = "";
            try
            {
                var gc = GodConstant.Instance;
                if (gc == null) { why = "GodConstant.Instance=null"; return false; }
                var pc = gc.playerCar;
                if (pc == null) { why = "playerCar=null"; return false; }
                if (res == null) { why = "res=null"; return false; }
                IntPtr pp = IntPtr.Zero;
                try { pp = pc.Pointer; } catch { }
                RCC_CarControllerV3 tc = null;
                try { tc = res.thisCar; } catch { }
                if (tc != null && pp != IntPtr.Zero)
                {
                    try { if (tc.Pointer == pp) { why = "thisCar==playerCar"; return true; } } catch { }
                }
                bool child = false;
                try { child = res.transform.IsChildOf(pc.transform); } catch { }
                if (child) { why = "res child of playerCar"; return true; }
                if (tc != null)
                {
                    bool tchild = false;
                    try { tchild = tc.transform.IsChildOf(pc.transform); } catch { }
                    if (tchild) { why = "thisCar child of playerCar"; return true; }
                }
                try
                {
                    if (pp == IntPtr.Zero)
                    {
                        var cl0 = pc.GetComponentInChildren<CarLocalCustom>(true);
                        if (cl0 != null)
                        {
                            var es0 = cl0.MainEngineSounds;
                            if (es0 != null && es0.Pointer == res.Pointer) { why = "playerCar.MainEngineSounds==res"; return true; }
                        }
                    }
                    else
                    {
                        float now = Plugin.Now();
                        if (pp != _mainEsPcKey || now - _mainEsScanTime > 1.0f)
                        {
                            _mainEsPcKey = pp;
                            _mainEsScanTime = now;
                            _mainEsPtr = IntPtr.Zero;
                            try
                            {
                                var cl = pc.GetComponentInChildren<CarLocalCustom>(true);
                                if (cl != null)
                                {
                                    var es = cl.MainEngineSounds;
                                    if (es != null) _mainEsPtr = es.Pointer;
                                }
                            }
                            catch { }
                        }
                        if (_mainEsPtr != IntPtr.Zero)
                        {
                            try { if (res.Pointer == _mainEsPtr) { why = "playerCar.MainEngineSounds==res"; return true; } } catch { }
                        }
                    }
                }
                catch { }
                why = "not player car (thisCar='" + (tc != null ? SafeGoName(tc.gameObject) : "null") + "')";
                return false;
            }
            catch (Exception e) { why = "err " + e.GetType().Name + " " + e.Message; return false; }
        }

        private static string SafeGoName(UnityEngine.GameObject go)
        {
            try { return go != null ? (go.name ?? "") : ""; } catch { return ""; }
        }

        public static void Ensure(RealisticEngineSound res, bool force)
        {
            try
            {
                if (res == null) return;
                string nm = SafeGoName(res.gameObject);
                string why;
                if (!IsPlayerCar(res, out why))
                {
                    if (why == "playerCar=null" || why == "GodConstant.Instance=null" || why.StartsWith("err "))
                    {
                        float now = Plugin.Now();
                        if (now - _lastNoPlayerWarn > 5f && _noPlayerWarnCount < 6)
                        {
                            _lastNoPlayerWarn = now;
                            _noPlayerWarnCount++;
                            Plugin.Info("player car not available (" + why + "); res='" + nm + "' skipped");
                        }
                    }
                    else if (why.StartsWith("not player car") && SkipInfoLogged.Count < 8)
                    {
                        string tcn = "";
                        try { tcn = res.thisCar != null ? SafeGoName(res.thisCar.gameObject) : ""; } catch { }
                        string pcName = "";
                        try { var gc = GodConstant.Instance; if (gc != null && gc.playerCar != null) pcName = SafeGoName(gc.playerCar.gameObject); } catch { }
                        string nk = nm + "|" + tcn;
                        if (SkipInfoLogged.Add(nk))
                            Plugin.Info("skip non-player res='" + nm + "' thisCar='" + tcn + "' playerCar='" + pcName + "' (" + why + ")");
                    }
                    if (Plugin.DebugOn && SkipLogged.Count < 20)
                    {
                        string sk = nm + "|" + why;
                        if (SkipLogged.Add(sk)) Plugin.Line("skip res='" + nm + "' (" + why + ")");
                    }
                    return;
                }
                IntPtr k = res.Pointer;
                if (!force && Applied.Contains(k)) return;
                if (!force)
                {
                    float last;
                    if (MissTry.TryGetValue(k, out last) && (Plugin.Now() - last) < 0.25f) return;
                    if (FailTry.TryGetValue(k, out last) && (Plugin.Now() - last) < 0.5f) return;
                }
                MatchInfo info;
                var pack = Plugin.MatchEx(res, out info);
                Plugin.LogMatchInfo(info);
                Plugin.LogSaveIdDiag(info);
                if (pack == null)
                {
                    MissTry[k] = Plugin.Now();
                    if (MissTry.Count > 64) MissTry.Clear();
                    Plugin.LogNoMatch(info);
                    return;
                }
                bool ok = Apply(res, pack, k, info);
                if (!ok)
                {
                    FailTry[k] = Plugin.Now();
                    if (FailTry.Count > 64) FailTry.Clear();
                }
                else
                {
                    FailTry.Remove(k);
                    MissTry.Remove(k);
                }
            }
            catch (Exception e) { Plugin.Info("apply err " + e.GetType().Name + " " + e.Message); }
        }

        private static bool Apply(RealisticEngineSound res, SoundPack pack, IntPtr key, MatchInfo info)
        {
            var list = res.engineSoundList;
            if (list == null) return false;
            int n = Math.Min(list.Count, pack.Layers.Count);
            if (n <= 0) return false;
            string resName = SafeGoName(res.gameObject);
            int done = 0;
            int errLogged = 0;
            for (int i = 0; i < n; i++)
            {
                var e = list[i];
                var l = pack.Layers[i];
                if (e == null)
                {
                    if (errLogged++ < 4 && LayerErrLogged.Count < 24 && LayerErrLogged.Add(pack.Folder + "|entry" + i))
                        Plugin.Info("layer " + i + " entry null");
                    continue;
                }
                if (l == null)
                {
                    if (errLogged++ < 4 && LayerErrLogged.Count < 24 && LayerErrLogged.Add(pack.Folder + "|layer" + i))
                        Plugin.Info("layer " + i + " pack layer null");
                    continue;
                }
                l.On = Plugin.LoadClip(l.OnPath);
                if (l.Off == null && !string.IsNullOrEmpty(l.OffPath)) l.Off = Plugin.LoadClip(l.OffPath);
                if (l.On == null)
                {
                    if (errLogged++ < 4 && LayerErrLogged.Count < 24 && LayerErrLogged.Add(pack.Folder + "|clip" + i))
                        Plugin.Info("layer " + i + " clip null path=" + l.OnPath);
                    continue;
                }
                try
                {
                    float fade0 = l.Fade0, fade1 = l.Fade1;
                    float maxRPM = 7500f;
                    try { if (res.thisCar != null && res.thisCar.maxEngineRPM > 500f) maxRPM = res.thisCar.maxEngineRPM; } catch { }
                    if (l.Center > 0f && l.RpmHi > 0f)
                    {
                        // 按采样真实录制转速与相邻层边界换算交叉淡化窗口
                        // clipsValue ≈ 0.89*(rpm/maxRPM)+0.11
                        float c0 = 0.89f * (l.RpmLo / maxRPM) + 0.11f;
                        float c1 = 0.89f * (l.RpmHi / maxRPM) + 0.11f;
                        fade0 = c0; fade1 = c1;
                        if (i == 0) fade0 = 0f;
                        if (i == n - 1) fade1 = 2.0f;   // 红线区也保持有声
                    }
                    else if (l.Center > 0f)
                    {
                        float c = 0.89f * (l.Center / maxRPM) + 0.11f;
                        float half = Math.Abs(l.Fade1 - l.Fade0) * 0.5f;
                        if (half < 0.05f) half = 0.07f;
                        fade0 = c - half;
                        fade1 = c + half;
                        if (i == 0) fade0 = 0f;
                        if (i == n - 1) fade1 = 2.0f;
                    }
                    e.engineClip = l.On;
                    if (l.Off != null) e.engineClipOff = l.Off;
                    e.fadeStart = fade0;
                    e.fadeEnd = fade1;
                    e.pitchStart = l.Pitch0;
                    e.pitchEnd = l.Pitch1;
                    e.volume = l.Vol * (Plugin.Gain != null ? Plugin.Gain.Value : 1.0f);
                    e.isFirst = (i == 0);
                    e.isLast = (i == n - 1);
                    var src = e.audioSource;
                    if (src != null)
                    {
                        src.clip = l.On;
                        src.loop = true;
                        src.pitch = l.Pitch0;
                        if (!src.isPlaying) src.Play();
                    }
                    var srcOff = e.audioSourceOff;
                    if (srcOff != null && l.Off != null)
                    {
                        srcOff.clip = l.Off;
                        srcOff.loop = true;
                        if (!srcOff.isPlaying) srcOff.Play();
                    }
                    done++;
                }
                catch (Exception ex)
                {
                    if (errLogged++ < 8 && LayerErrLogged.Count < 24 && LayerErrLogged.Add(pack.Folder + "|err" + i))
                        Plugin.Info("layer " + i + " err " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            // 包里没有的层：静音，避免原车剩余声层混进来
            try
            {
                for (int i = pack.Layers.Count; i < list.Count; i++)
                {
                    var e2 = list[i];
                    try { e2.volume = 0f; } catch { }
                    try { e2.fadeStart = 0f; e2.fadeEnd = 0f; } catch { }
                    try { if (e2.audioSource != null) e2.audioSource.volume = 0f; } catch { }
                }
            }
            catch { }
            if (done <= 0)
            {
                string fkey = pack.Folder + "|" + (info != null ? info.SaveId : 0) + "|" + resName;
                if (FailLogged.Count < 16 && FailLogged.Add(fkey))
                    Plugin.Warn("no layer applied for pack '" + pack.Name + "' res='" + resName + "' layers=0/" + list.Count + " (check wav files / manifest)");
                return false;
            }
            Applied.Add(key);
            if (_appliedLogCount < 32)
            {
                _appliedLogCount++;
                Plugin.Info("applied '" + pack.Name + "' res='" + resName + "' layers=" + done + "/" + list.Count);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(RealisticEngineSound), "NewStart")]
    internal static class PatchNewStart
    {
        private static void Postfix(RealisticEngineSound __instance)
        {
            try { Applier.Ensure(__instance, true); } catch { }
        }
    }

    [HarmonyPatch(typeof(RealisticEngineSound), "Update")]
    internal static class PatchUpdate
    {
        private static void Postfix(RealisticEngineSound __instance)
        {
            try
            {
                Applier.Ensure(__instance, false);
                try
                {
                    // 老 Korschen 930/964: 尾追视角下游戏用 3D 空间音频（spatialBlend=1，
                    // 实际 engine source 又不在车旁 / 距离衰减过大 → 尾追没声，驾驶舱 2D 有声）。
                    // 这里强制走 2D，让尾追视角也能听到引擎声浪。
                    if (__instance != null && __instance.gameObject.name.StartsWith("FLAT6_OLD"))
                        __instance.spatialBlend = 0f;
                }
                catch { }
                if (Plugin.DebugOn) Probe.Tick(__instance);
            }
            catch { }
        }
    }

    // 捕获真正的 engine AudioSource（e.audioSource 在 interop 里拿不到），
    // 对老 911 强制 spatialBlend=0，绕开尾追视角的 3D 距离衰减。
    [HarmonyPatch(typeof(RealisticEngineSound), "ApplyLayerPlayback")]
    internal static class PatchApplyLayerPlayback
    {
        private static readonly HashSet<int> Logged = new HashSet<int>();
        private static void Postfix(RealisticEngineSound __instance, AudioSource source)
        {
            try
            {
                if (source == null || __instance == null) return;
                if (!__instance.gameObject.name.StartsWith("FLAT6_OLD")) return;
                if (Plugin.DebugOn && Logged.Count < 24 && Logged.Add(source.GetInstanceID()))
                {
                    Plugin.Line("FIX-2D source='" + source.gameObject.name + "' clip='"
                        + (source.clip != null ? source.clip.name : "-") + "' oldsp=" + source.spatialBlend.ToString("F2")
                        + " min=" + source.minDistance.ToString("F1") + " max=" + source.maxDistance.ToString("F0")
                        + " vol=" + source.volume.ToString("F2") + " play=" + source.isPlaying
                        + " parent='" + (source.transform.parent != null ? source.transform.parent.name : "-") + "'");
                }
                source.spatialBlend = 0f;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(RealisticEngineSound), "StartEngineLoop")]
    internal static class PatchStartEngineLoop
    {
        private static void Postfix(RealisticEngineSound __instance, AudioSource source, AudioSource sibling)
        {
            try
            {
                if (__instance == null || !__instance.gameObject.name.StartsWith("FLAT6_OLD")) return;
                if (source != null) source.spatialBlend = 0f;
                if (sibling != null) sibling.spatialBlend = 0f;
            }
            catch { }
        }
    }

    // 调试采样（DebugLog=true 时才有输出）
    internal static class Probe
    {
        private static readonly Dictionary<IntPtr, int> Frames = new Dictionary<IntPtr, int>();
        public static void Tick(RealisticEngineSound res)
        {
            IntPtr k = res.Pointer;
            int f;
            Frames.TryGetValue(k, out f);
            f++; Frames[k] = f;
            if (f % 30 != 0) return;
            if (f % 60 == 0 && res.gameObject.name.StartsWith("FLAT6_OLD"))
            {
                try { DumpAudio(res); } catch (Exception e) { Plugin.Line("ADUMPERR " + e.GetType().Name + ": " + e.Message); }
            }
            var sb = new StringBuilder();
            sb.Append("TICK go='").Append(res.gameObject.name).Append("' rpm=");
            try { sb.Append(res.engineCurrentRPM.ToString("F0")).Append(" clips=").Append(res.clipsValue.ToString("F3")); } catch { }
            sb.Append(" layers=");
            try
            {
                var list = res.engineSoundList;
                if (list != null) sb.Append(list.Count);
                for (int i = 0; list != null && i < list.Count; i++)
                {
                    var e = list[i];
                    if (e == null) continue;
                    sb.Append("|L").Append(i).Append(" c=").Append(e.engineClip != null ? e.engineClip.name : "-")
                      .Append(" v=").Append(e.volume.ToString("F2")).Append(" x=").Append(e.crossFadeValue.ToString("F2"));
                }
            }
            catch { }
            Plugin.Line(sb.ToString());
        }

        // 尾追视角/车内视角的音频诊断（只在 FLAT6_OLD 老 911 + DebugLog 时输出）
        private static void DumpAudio(RealisticEngineSound res)
        {
            var sb = new StringBuilder();
            sb.Append("ADUMP go='").Append(res.gameObject.name).Append("'");
            try
            {
                var cam = PlanetJem.GameCamera.DrivingCamera.Current;
                if (cam != null)
                {
                    sb.Append(" camMode=").Append(cam.Mode)
                      .Append(" cockpit=").Append(cam.IsCockpitView)
                      .Append(" lookBack=").Append(cam.IsLookingBack);
                }
                else sb.Append(" camMode=null");
            }
            catch (Exception e) { sb.Append(" camErr=").Append(e.GetType().Name); }
            try
            {
                sb.Append(" sndMode=").Append(res.soundMode)
                  .Append(" camNear=").Append(res.isCameraNear)
                  .Append(" spatial=").Append(res.spatialBlend.ToString("F2"))
                  .Append(" engineVol=").Append(res.engineVolume.ToString("F2"))
                  .Append(" localVol=").Append(res.local_engineVolume.ToString("F2"))
                  .Append(" parented=").Append(res.isParented)
                  .Append(" noMainCam=").Append(res.noMainCam)
                  .Append(" bypassStock=").Append(res.debugBypassStockExhaust);
            }
            catch (Exception e) { sb.Append(" resErr=").Append(e.GetType().Name); }
            Plugin.Line(sb.ToString());

            try
            {
                var elist = res.engineSoundList;
                for (int i = 0; elist != null && i < elist.Count && i < 8; i++)
                {
                    var e = elist[i];
                    if (e == null) continue;
                    for (int side = 0; side < 2; side++)
                    {
                        var a = side == 0 ? e.audioSource : e.audioSourceOff;
                        if (a == null) { Plugin.Line("ADUMP-L" + i + (side == 0 ? "_on" : "_off") + " null"); continue; }
                        sb = new StringBuilder();
                        sb.Append("ADUMP-L").Append(i).Append(side == 0 ? "_on" : "_off")
                          .Append(" go='").Append(a.gameObject.name).Append("'")
                          .Append(" clip='").Append(a.clip != null ? a.clip.name : "-").Append("'")
                          .Append(" vol=").Append(a.volume.ToString("F2"))
                          .Append(" sp=").Append(a.spatialBlend.ToString("F2"))
                          .Append(" min=").Append(a.minDistance.ToString("F1"))
                          .Append(" max=").Append(a.maxDistance.ToString("F0"))
                          .Append(" play=").Append(a.isPlaying)
                          .Append(" mute=").Append(a.mute)
                          .Append(" en=").Append(a.enabled)
                          .Append(" active=").Append(a.gameObject.activeInHierarchy)
                          .Append(" prio=").Append(a.priority)
                          .Append(" loop=").Append(a.loop)
                          .Append(" parent='").Append(a.transform.parent != null ? a.transform.parent.name : "-").Append("'")
                          .Append(" pos=").Append(a.transform.position.ToString("F1"));
                        Plugin.Line(sb.ToString());
                    }
                }
            }
            catch (Exception e) { Plugin.Line("ADUMP-LERR " + e.GetType().Name + ": " + e.Message); }

            try
            {
                var root = res.transform.root;
                sb = new StringBuilder();
                sb.Append("ADUMP-AS root='").Append(root.name).Append("'");
                try
                {
                    var mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
                    var seen = new HashSet<string>();
                    foreach (var mb in mbs)
                    {
                        if (mb == null) continue;
                        string tn = mb.GetType().FullName ?? "";
                        if ((tn.IndexOf("Exhaust", StringComparison.OrdinalIgnoreCase) >= 0
                             || tn.IndexOf("Backfire", StringComparison.OrdinalIgnoreCase) >= 0
                             || tn.IndexOf("Sound", StringComparison.OrdinalIgnoreCase) >= 0)
                            && seen.Add(tn)) sb.Append(" MB=").Append(tn);
                    }
                }
                catch (Exception e) { sb.Append(" mbErr=").Append(e.GetType().Name); }
                Plugin.Line(sb.ToString());

                var srcs = root.GetComponentsInChildren<AudioSource>(true);
                for (int i = 0; i < srcs.Length && i < 60; i++)
                {
                    var a = srcs[i];
                    if (a == null) continue;
                    sb = new StringBuilder();
                    sb.Append("ADUMP-AS[").Append(i).Append("] go='").Append(a.gameObject.name).Append("'")
                      .Append(" clip='").Append(a.clip != null ? a.clip.name : "-").Append("'")
                      .Append(" vol=").Append(a.volume.ToString("F2"))
                      .Append(" sp=").Append(a.spatialBlend.ToString("F2"))
                      .Append(" min=").Append(a.minDistance.ToString("F1"))
                      .Append(" max=").Append(a.maxDistance.ToString("F0"))
                      .Append(" play=").Append(a.isPlaying)
                      .Append(" mute=").Append(a.mute)
                      .Append(" en=").Append(a.enabled)
                      .Append(" active=").Append(a.gameObject.activeInHierarchy)
                      .Append(" prio=").Append(a.priority)
                      .Append(" loop=").Append(a.loop)
                      .Append(" parent='").Append(a.transform.parent != null ? a.transform.parent.name : "-").Append("'")
                      .Append(" pos=").Append(a.transform.position.ToString("F1"));
                    Plugin.Line(sb.ToString());
                }
                Plugin.Line("ADUMP-AS count=" + srcs.Length + " listenerCount=" + UnityEngine.Object.FindObjectsOfType<AudioListener>().Length);
            }
            catch (Exception e) { Plugin.Line("ADUMP-ASERR " + e.GetType().Name + ": " + e.Message); }
        }
    }
}
