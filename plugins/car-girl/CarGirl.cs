#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Ronin.CarGirl
{
    /// <summary>
    /// Night-Runners 车库车模：把静态角色网格（NRCG 自定义包）固定在当前车库车辆的车体局部坐标上。
    /// 预设姿势：站右门旁 / 靠右门 / 坐后备箱 / 坐机盖。F7 显隐；Shift+F7 换姿势。
    /// </summary>
    [BepInPlugin(Guid, "Ronin Car Girl", "1.18.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.cargirl";
        public static ManualLogSource L;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> ModelDir;
        internal static ConfigEntry<int> Pose;
        internal static ConfigEntry<bool> FaceCamera;
        internal static ConfigEntry<float> Scale;
        internal static ConfigEntry<float> YOffset;
        internal static ConfigEntry<bool> FlipV;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("General", "Enabled", true, "车库车模总开关");
            ModelDir = Config.Bind("General", "ModelDir", "RoninCarGirl", "模型目录（相对 BepInEx/plugins；含 poses/ 与 tex/）");
            Pose = Config.Bind("General", "Pose", 4, "姿势：0 站右门旁 / 1 靠右门 / 2 坐地靠车 / 3 野宫(泳装)站姿 / 4 未花(制服)站姿");
            FaceCamera = Config.Bind("General", "FaceCamera", false, "面向镜头（默认关：车体固定朝向，不随镜头转）");
            Scale = Config.Bind("General", "Scale", 1.0f, "模型缩放（1.0 ≈ 1.65m）");
            YOffset = Config.Bind("General", "YOffset", 0.0f, "相对锚点的垂直偏移（m）");
            FlipV = Config.Bind("General", "FlipV", false, "翻转纹理 V 坐标（默认关闭）");
            Harmony.CreateAndPatchAll(typeof(Tick), Guid);
            L.LogInfo("[cargirl] loaded | F7 show/hide | Shift+F7 pose | data=" + ModelDir.Value);
        }

        [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
        internal static class Tick
        {
            static int _lastFrame = -1;
            static void Postfix()
            {
                try
                {
                    int f = Time.frameCount;
                    if (f == _lastFrame) return;
                    _lastFrame = f;
                    CarGirl.Tick();
                }
                catch (Exception e) { CarGirl.OnceErr(e); }
            }
        }
    }

    internal struct PoseDef
    {
        public string name, file;
        public float right, forward;   // 车体局部：+right=车右侧，+forward=车头方向
        public bool useSurface;        // true: 对 anchor 向下 raycast 找机盖/后备箱顶面
        public float buttHeight;       // 坐姿：臀部最低点到脚底/root 的高度
        public float surfaceRel;       // 坐姿：车体局部的支撑面相对车根节点的高度（车根 y 不是地面）
        public float yaw;              // 相对车头方向的偏航角（度）；0=朝向车头，90=车右侧，180=车尾
        public PoseDef(string name, string file, float right, float forward, bool useSurface, float buttHeight, float surfaceRel, float yaw)
        {
            this.name = name; this.file = file; this.right = right; this.forward = forward;
            this.useSurface = useSurface; this.buttHeight = buttHeight; this.surfaceRel = surfaceRel; this.yaw = yaw;
        }
    }

    internal static class CarGirl
    {
        static readonly PoseDef[] Poses = new PoseDef[]
        {
            new PoseDef("站右门旁",   "iroha_stand.nrcg",      1.28f, -0.10f, false, 0f,     0f,    118f),
            new PoseDef("靠右门",     "iroha_lean.nrcg",       1.06f, -0.10f, false, 0f,     0f,    118f),
            new PoseDef("坐地靠车(腿触地)", "iroha_sit_ground.nrcg", 1.05f, -0.25f, false, 0f, 0f, 105f),
            new PoseDef("野宫(泳装)站姿", "nonomi_stand.nrcg", 1.30f, -0.10f, false, 0f, 0f, 118f),
            new PoseDef("未花(制服)站姿", "mika_stand.nrcg", 1.30f, -0.10f, false, 0f, 0f, 118f),
        };

        class PoseModel
        {
            public string file;
            public Mesh mesh;
            public Material[] mats;
        }

        static readonly Dictionary<string, PoseModel> _models = new Dictionary<string, PoseModel>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        static bool _initTried, _initOk;
        static Shader _shader;
        static string _shaderName = "?";
        static string _dataDir = "";
        static GameObject _root;
        static MeshFilter _mf;
        static MeshRenderer _mr;
        static PoseModel _applied;
        static bool _wantVisible = true;
        static int _poseIndex = -1;
        static bool _errLogged, _diagLogged;
        static bool _floorSet;
        static float _floorY;
        static Vector3 _lastFloorPos = new Vector3(1e9f, 1e9f, 1e9f);
        static float _lastFloorAt;
        static float _lastFloorLogY = 1e9f;
        static float _lastF7Down = -100f;
        static bool _wantBeforeF7 = true;
        static string _lastState = "";
        static float _logNext;

        internal static void OnceErr(Exception e)
        {
            if (_errLogged) return;
            _errLogged = true;
            try { Plugin.L.LogError("[cargirl] tick: " + e); } catch { }
        }

        static bool EnsureInit()
        {
            if (_initTried) return _initOk;
            _initTried = true;
            try
            {
                foreach (string sn in new string[] { "Universal Render Pipeline/Unlit", "Universal Render Pipeline/Lit", "Unlit/Transparent", "Sprites/Default", "Standard" })
                {
                    try { _shader = Shader.Find(sn); } catch { _shader = null; }
                    if (_shader != null) { _shaderName = sn; break; }
                }
                if (_shader == null) { Plugin.L.LogError("[cargirl] no usable shader"); return false; }
                _dataDir = Path.Combine(Paths.PluginPath, Plugin.ModelDir.Value);
                _initOk = true;
                Plugin.L.LogInfo("[cargirl] init shader=" + _shaderName + " dir=" + _dataDir);
                return true;
            }
            catch (Exception e) { Plugin.L.LogError("[cargirl] init: " + e); return false; }
        }

        static Texture2D LoadTex(string tn)
        {
            if (string.IsNullOrEmpty(tn)) return null;
            Texture2D tex;
            if (_texCache.TryGetValue(tn, out tex) && tex != null) return tex;
            string tp = Path.Combine(_dataDir, "tex", tn);
            if (!File.Exists(tp)) { Plugin.L.LogWarning("[cargirl] texture missing: " + tp); return null; }
            try
            {
                byte[] tb = File.ReadAllBytes(tp);
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, tb)) { Plugin.L.LogWarning("[cargirl] decode failed: " + tp); return null; }
                tex.name = tn;
                // MMD textures use repeat addressing (eye/facial UVs are tiled; also keeps any UV slightly outside 0..1 safe)
                tex.wrapMode = TextureWrapMode.Repeat;
                tex.filterMode = FilterMode.Bilinear;
                tex.anisoLevel = 4;
                try { UnityEngine.Object.DontDestroyOnLoad(tex); } catch { }
                _texCache[tn] = tex;
                return tex;
            }
            catch (Exception e) { Plugin.L.LogWarning("[cargirl] tex: " + e.Message); return null; }
        }

        static Material MakeMaterial(string mname, string texname, bool alpha, Color color, int order)
        {
            string mn = (mname ?? "").ToLowerInvariant();
            var m = new Material(_shader);
            Texture2D tex = LoadTex(texname);
            try { if (tex != null) { m.SetTexture("_BaseMap", tex); m.mainTexture = tex; } } catch { }
            try { m.SetColor("_BaseColor", color); m.color = color; } catch { }
            try { m.SetFloat("_Cull", 0f); } catch { } // 双面，避免头发/衣摆破洞
            if (alpha)
            {
                try
                {
                    if (mn == "face_mat")
                    {
                        // 脸部皮肤：alpha cutout + 写深度；眉毛/眼睛/嘴在透明队列里后画
                        m.SetFloat("_Surface", 0f);
                        m.SetFloat("_AlphaClip", 1f);
                        m.SetFloat("_Cutoff", 0.5f);
                        m.SetFloat("_SrcBlend", (float)BlendMode.One);
                        m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                        m.SetFloat("_ZWrite", 1f);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        m.renderQueue = 2450;
                    }
                    else
                    {
                        m.SetFloat("_Surface", 1f);
                        m.SetFloat("_Blend", 0f);
                        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        m.SetFloat("_ZWrite", 0f);
                        m.SetFloat("_AlphaClip", 0f);
                        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        m.DisableKeyword("_ALPHATEST_ON");
                        m.SetOverrideTag("RenderType", "Transparent");
                        int q = 3000 + order * 2;
                        if (mn == "mayuge_mat") q = 3002;
                        else if (mn == "eyelight") q = 3004;
                        else if (mn == "face_part_mat") q = 3006;
                        else if (mn == "ring_mat") q = 3008;
                        else if (mn == "hair_mat") q = 3020;
                        else if (mn == "hat_mat") q = 3022;
                        m.renderQueue = q;
                    }
                }
                catch { }
            }
            else
            {
                try
                {
                    m.SetFloat("_Surface", 0f);
                    m.SetFloat("_SrcBlend", (float)BlendMode.One);
                    m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                    m.SetFloat("_ZWrite", 1f);
                    m.renderQueue = 2000;
                }
                catch { }
            }
            m.name = "cargirl_" + mn;
            try { UnityEngine.Object.DontDestroyOnLoad(m); } catch { }
            return m;
        }

        static int ReadInt(byte[] b, ref int p) { int v = BitConverter.ToInt32(b, p); p += 4; return v; }
        static float ReadFloat(byte[] b, ref int p) { float v = BitConverter.ToSingle(b, p); p += 4; return v; }
        static string ReadStr(byte[] b, ref int p)
        {
            int n = ReadInt(b, ref p);
            if (n < 0 || p + n > b.Length) { p = b.Length; return ""; }
            string s = Encoding.UTF8.GetString(b, p, n); p += n; return s;
        }

        static PoseModel GetPoseModel(string file)
        {
            PoseModel pm;
            if (_models.TryGetValue(file, out pm) && pm != null && pm.mesh != null) return pm;
            string path = Path.Combine(_dataDir, "poses", file);
            if (!File.Exists(path)) { Plugin.L.LogError("[cargirl] pose file missing: " + path); return null; }
            try
            {
                byte[] b = File.ReadAllBytes(path);
                if (b.Length < 12 || b[0] != 'N' || b[1] != 'R' || b[2] != 'C' || b[3] != 'G') { Plugin.L.LogError("[cargirl] bad NRCG magic: " + file); return null; }
                int p = 4;
                int ver = ReadInt(b, ref p), matCount = ReadInt(b, ref p);
                if (ver != 1 || matCount <= 0 || matCount > 128) { Plugin.L.LogError("[cargirl] bad header " + file); return null; }
                var mnames = new string[matCount]; var tnames = new string[matCount];
                var alpha = new bool[matCount]; var colors = new Color[matCount];
                for (int i = 0; i < matCount; i++)
                {
                    mnames[i] = ReadStr(b, ref p); tnames[i] = ReadStr(b, ref p);
                    if (p + 17 > b.Length) { Plugin.L.LogError("[cargirl] truncated material " + file); return null; }
                    alpha[i] = b[p++] != 0;
                    colors[i] = new Color(ReadFloat(b, ref p), ReadFloat(b, ref p), ReadFloat(b, ref p), ReadFloat(b, ref p));
                }
                int subCount = ReadInt(b, ref p);
                var subMat = new int[subCount]; var subStart = new int[subCount]; var subCountTris = new int[subCount];
                for (int i = 0; i < subCount; i++) { subMat[i] = ReadInt(b, ref p); subStart[i] = ReadInt(b, ref p); subCountTris[i] = ReadInt(b, ref p); }
                int vc = ReadInt(b, ref p); ReadInt(b, ref p);
                if (vc <= 0 || vc > 1000000 || vc % 3 != 0) { Plugin.L.LogError("[cargirl] bad vertex count " + file); return null; }
                if (p + vc * 32 > b.Length) { Plugin.L.LogError("[cargirl] truncated vertex data " + file); return null; }
                var verts = new Vector3[vc]; var norms = new Vector3[vc]; var uvs = new Vector2[vc];
                for (int i = 0; i < vc; i++) verts[i] = new Vector3(ReadFloat(b, ref p), ReadFloat(b, ref p), ReadFloat(b, ref p));
                for (int i = 0; i < vc; i++) norms[i] = new Vector3(ReadFloat(b, ref p), ReadFloat(b, ref p), ReadFloat(b, ref p));
                for (int i = 0; i < vc; i++)
                {
                    float uu = ReadFloat(b, ref p), vv = ReadFloat(b, ref p);
                    uvs[i] = new Vector2(uu, Plugin.FlipV.Value ? 1f - vv : vv);
                }
                var mats = new Material[matCount];
                for (int i = 0; i < matCount; i++) mats[i] = MakeMaterial(mnames[i], tnames[i], alpha[i], colors[i], i);
                var mesh = new Mesh();
                mesh.name = "RoninCarGirl_" + file;
                try { mesh.indexFormat = IndexFormat.UInt32; } catch { }
                mesh.vertices = verts; mesh.normals = norms; mesh.uv = uvs;
                mesh.subMeshCount = subCount;
                for (int i = 0; i < subCount; i++)
                {
                    int st = subStart[i], cnt = subCountTris[i];
                    if (st < 0 || cnt < 0 || st + cnt * 3 > vc) { Plugin.L.LogError("[cargirl] bad submesh " + i + " in " + file); return null; }
                    int[] tris = new int[cnt * 3];
                    for (int k = 0; k < cnt * 3; k++) tris[k] = st + k;
                    mesh.SetTriangles(tris, i);
                }
                mesh.RecalculateBounds();
                try { UnityEngine.Object.DontDestroyOnLoad(mesh); } catch { }
                pm = new PoseModel { file = file, mesh = mesh, mats = mats };
                _models[file] = pm;
                Plugin.L.LogInfo("[cargirl] loaded pose " + file + ": " + vc + " corners / " + (vc / 3) + " tris / " + subCount + " subs");
                return pm;
            }
            catch (Exception e) { Plugin.L.LogError("[cargirl] load " + file + ": " + e); return null; }
        }

        static void EnsureRoot()
        {
            if (_root != null) return;
            _root = new GameObject("RoninCarGirl");
            try { UnityEngine.Object.DontDestroyOnLoad(_root); } catch { }
            _mf = _root.AddComponent<MeshFilter>();
            _mr = _root.AddComponent<MeshRenderer>();
            _mr.shadowCastingMode = ShadowCastingMode.Off;
            _mr.receiveShadows = false;
            _mr.lightProbeUsage = LightProbeUsage.Off;
            _mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _root.SetActive(false);
        }

        static void SetVisible(bool on)
        {
            if (_root == null) return;
            if (_root.activeSelf != on) _root.SetActive(on);
        }

        static Transform PlayerCarTransform()
        {
            try
            {
                var gc = GodConstant.Instance;
                if (gc == null) return null;
                var car = gc.playerCar;
                if (car == null) return null;
                return car.transform;
            }
            catch { return null; }
        }

        static Camera FindCam()
        {
            try
            {
                var c = Camera.main;
                if (c != null) return c;
                var all = Camera.allCameras;
                if (all != null && all.Length > 0) return all[0];
            }
            catch { }
            return null;
        }

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            if (v.sqrMagnitude < 0.000001f) return Vector3.forward;
            return v.normalized;
        }

        static void LogDiag(Transform ct)
        {
            if (_diagLogged) return;
            _diagLogged = true;
            try
            {
                Vector3 carPos = ct.position;
                Vector3 fwd = Flat(ct.forward);
                Vector3 right = Flat(Vector3.Cross(Vector3.up, fwd));
                var rs = ct.GetComponentsInChildren<Renderer>(true);
                Vector3 mn = new Vector3(1e9f, 1e9f, 1e9f), mx = new Vector3(-1e9f, -1e9f, -1e9f);
                for (int i = 0; i < rs.Length; i++)
                {
                    var r = rs[i]; if (r == null) continue;
                    var b = r.bounds;
                    mn = Vector3.Min(mn, b.min); mx = Vector3.Max(mx, b.max);
                }
                Plugin.L.LogInfo("[cargirl] diag car=" + ct.name + " pos=" + carPos.x.ToString("F2") + "," + carPos.y.ToString("F2") + "," + carPos.z.ToString("F2") + " fwd=" + fwd.x.ToString("F2") + "," + fwd.z.ToString("F2") + " right=" + right.x.ToString("F2") + "," + right.z.ToString("F2") + " boundsMin=" + (mn.x - carPos.x).ToString("F2") + "," + (mn.y - carPos.y).ToString("F2") + "," + (mn.z - carPos.z).ToString("F2") + " boundsMax=" + (mx.x - carPos.x).ToString("F2") + "," + (mx.y - carPos.y).ToString("F2") + "," + (mx.z - carPos.z).ToString("F2"));
                var sb = new StringBuilder("[cargirl] diag hits(f,r -> YaboveCar/obj): ");
                foreach (float f in new float[] { -2.0f, -1.6f, -1.2f, -0.8f, 0f, 0.8f, 1.2f, 1.6f, 2.0f })
                {
                    foreach (float rr in new float[] { -0.7f, -0.3f, 0.3f, 0.7f })
                    {
                        Vector3 origin = carPos + right * rr + fwd * f + Vector3.up * 2.6f;
                        var hits = Physics.RaycastAll(origin, Vector3.down, 8f);
                        float best = -1e9f; string bestName = "";
                        if (hits != null)
                        {
                            for (int hi = 0; hi < hits.Length; hi++)
                            {
                                var hh = hits[hi];
                                if (hh.collider == null) continue;
                                string hn = hh.collider.gameObject.name;
                                if (hn.IndexOf("AI_LOCATION", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                float rel = hh.point.y - carPos.y;
                                if (rel > 0.15f && rel > best) { best = rel; bestName = hn; }
                            }
                        }
                        if (best > -1000f)
                            sb.Append("f").Append(f.ToString("F1")).Append(" r").Append(rr.ToString("F1")).Append(" -> ").Append(best.ToString("F2")).Append("/").Append(bestName).Append(" | ");
                    }
                }
                Plugin.L.LogInfo(sb.ToString());
                try
                {
                    var cols = ct.GetComponentsInChildren<Collider>(true);
                    var cs = new StringBuilder("[cargirl] diag colliders: ");
                    for (int i = 0; i < cols.Length; i++)
                    {
                        var cc = cols[i]; if (cc == null) continue;
                        cs.Append(cc.gameObject.name).Append("/en=").Append(cc.enabled).Append("/layer=").Append(cc.gameObject.layer).Append("/b=").Append(cc.bounds.size.x.ToString("F1")).Append("x").Append(cc.bounds.size.y.ToString("F1")).Append("x").Append(cc.bounds.size.z.ToString("F1")).Append(" | ");
                    }
                    Plugin.L.LogInfo(cs.ToString());
                }
                catch { }
            }
            catch (Exception e) { try { Plugin.L.LogWarning("[cargirl] diag: " + e.Message); } catch { } }
        }

        /// <summary>车库地面高度（车根节点 y≈0.7–0.8 是悬挂/重心，不是地面；必须单独找地板）。</summary>
        static float FindFloor(Vector3 carPos, Vector3 right, Vector3 fwd)
        {
            float best = float.NaN;
            try
            {
                Vector3[] dirs = new Vector3[] { right, -right, fwd, -fwd, (right + fwd).normalized, (right - fwd).normalized, (-right + fwd).normalized, (-right - fwd).normalized };
                foreach (float dist in new float[] { 2.2f, 2.8f, 3.4f })
                {
                    for (int di = 0; di < dirs.Length; di++)
                    {
                        Vector3 origin = carPos + dirs[di] * dist + Vector3.up * 2.6f;
                        var hits = Physics.RaycastAll(origin, Vector3.down, 10f);
                        if (hits == null) continue;
                        for (int hi = 0; hi < hits.Length; hi++)
                        {
                            var hh = hits[hi];
                            if (hh.collider == null) continue;
                            if (hh.collider.gameObject.name.IndexOf("AI_LOCATION", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            float yy = hh.point.y;
                            if (yy < carPos.y - 0.25f && yy > carPos.y - 2.5f)
                            {
                                if (float.IsNaN(best) || yy < best) best = yy;
                            }
                        }
                    }
                }
            }
            catch { }
            if (float.IsNaN(best)) best = carPos.y - 0.78f;
            return best;
        }

        static bool IsPlayableScene(string scene)
        {
            if (string.IsNullOrEmpty(scene)) return false;
            string s = scene.ToLowerInvariant();
            if (s == "bootstrap" || s == "mainmenu" || s.Contains("menu") || s.Contains("title") || s.Contains("credits") || s.Contains("loading") || s.Contains("intro")) return false;
            return true;
        }

        internal static void Tick()
        {
            if (!Plugin.Enabled.Value) { SetVisible(false); return; }
            // F7 单击 = 显示/隐藏；Shift+F7 或 双击 F7 = 切换姿势预设
            if (Input.GetKeyDown(KeyCode.F7))
            {
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                float now = Time.unscaledTime;
                if (shift)
                {
                    // 车库/普通场景：Shift+F7
                    _poseIndex = (_poseIndex + 1) % Poses.Length; _lastState = "";
                    _lastF7Down = -100f;
                    try { Plugin.L.LogInfo("[cargirl] pose=" + _poseIndex + " " + Poses[_poseIndex].name); } catch { }
                }
                else if (now - _lastF7Down < 0.32f)
                {
                    // 双击 F7：F5 摄影棚等场景里 Shift 状态会被游戏吞掉，用双击换姿势；
                    // 第一下会切显隐，这里还原，保证双击只换姿势。
                    _wantVisible = _wantBeforeF7;
                    _poseIndex = (_poseIndex + 1) % Poses.Length; _lastState = "";
                    _lastF7Down = -100f;
                    try { Plugin.L.LogInfo("[cargirl] pose=" + _poseIndex + " " + Poses[_poseIndex].name + " (double-F7)"); } catch { }
                }
                else
                {
                    _lastF7Down = now;
                    _wantBeforeF7 = _wantVisible;
                    _wantVisible = !_wantVisible;
                    try { Plugin.L.LogInfo("[cargirl] visible=" + _wantVisible); } catch { }
                }
            }

            string scene = "";
            try { scene = SceneManager.GetActiveScene().name ?? ""; } catch { }
            bool garage = scene.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0;
            bool playable = IsPlayableScene(scene);
            var ct = PlayerCarTransform();
            if (!playable || !_wantVisible || (ct == null && !garage))
            {
                SetVisible(false);
                string st = "off:garage=" + garage + ":playable=" + playable + ":car=" + (ct != null) + ":scene=" + scene;
                if (st != _lastState && Time.unscaledTime > _logNext) { _logNext = Time.unscaledTime + 2f; _lastState = st; try { Plugin.L.LogInfo("[cargirl] " + st); } catch { } }
                return;
            }
            if (!EnsureInit()) return;
            EnsureRoot();
            if (_root == null) return;

            Camera cam = FindCam();
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;

            if (ct == null)
            {
                // 车库暂时没车：用站姿放在镜头前地毯上（仅此兜底情况用镜头）
                var fm = GetPoseModel(Poses[0].file);
                if (fm == null || cam == null) { SetVisible(false); return; }
                if (_applied != fm) { _mf.sharedMesh = fm.mesh; _mr.sharedMaterials = fm.mats; _applied = fm; }
                Vector3 cf = Flat(cam.transform.forward);
                Vector3 fp = camPos + cf * 3.2f;
                float gy = camPos.y - 1.25f;
                try { RaycastHit hit; if (Physics.Raycast(new Vector3(fp.x, camPos.y + 1.0f, fp.z), Vector3.down, out hit, 30f)) gy = hit.point.y; } catch { }
                fp.y = gy + Plugin.YOffset.Value;
                _root.transform.position = fp;
                _root.transform.localScale = Vector3.one * Mathf.Max(0.1f, Plugin.Scale.Value);
                Vector3 fdir = Flat(camPos - fp);
                _root.transform.rotation = Quaternion.LookRotation(fdir, Vector3.up);
                SetVisible(true);
                string stf = "on-fallback(no car):" + scene + ":pos=" + fp.x.ToString("F2") + "," + fp.y.ToString("F2") + "," + fp.z.ToString("F2");
                if (stf != _lastState && Time.unscaledTime > _logNext) { _logNext = Time.unscaledTime + 2f; _lastState = stf; try { Plugin.L.LogInfo("[cargirl] " + stf); } catch { } }
                return;
            }

            if (_poseIndex < 0) _poseIndex = Mathf.Clamp(Plugin.Pose.Value, 0, Poses.Length - 1);
            PoseDef pd = Poses[_poseIndex];
            var model = GetPoseModel(pd.file);
            if (model == null) { SetVisible(false); return; }
            if (_applied != model) { _mf.sharedMesh = model.mesh; _mr.sharedMaterials = model.mats; _applied = model; }

            Vector3 carPos = ct.position;
            Vector3 fwd = Flat(ct.forward);
            Vector3 right = Flat(Vector3.Cross(Vector3.up, fwd));
            // 车库/白棚里车可能被瞬移（F5 摄影模式车会到 y≈1201 的摄影棚）；驾驶地图里车会一直移动。
            // 位置跳变 >4m / 高度变 >1.5m，或非车库场景每 0.6s，就重新找地面。
            bool floorNeed = !_floorSet
                || Mathf.Abs(carPos.y - _lastFloorPos.y) > 1.5f
                || (carPos - _lastFloorPos).sqrMagnitude > 16f
                || (!garage && Time.unscaledTime - _lastFloorAt > 0.6f);
            if (floorNeed)
            {
                _floorSet = true;
                _floorY = FindFloor(carPos, right, fwd);
                _lastFloorPos = carPos;
                _lastFloorAt = Time.unscaledTime;
                if (Mathf.Abs(_floorY - _lastFloorLogY) > 0.1f)
                {
                    _lastFloorLogY = _floorY;
                    try { Plugin.L.LogInfo("[cargirl] floorY=" + _floorY.ToString("F2") + " (carY=" + carPos.y.ToString("F2") + ", scene=" + scene + ")"); } catch { }
                }
            }

            // 车体局部锚点：位置固定在车上，不随镜头移动
            Vector3 anchor = carPos + right * pd.right + fwd * pd.forward;
            float groundY = _floorY;
            float y = groundY;
            float hitRel = 0f;
            if (pd.useSurface)
            {
                // 180SX 的车辆碰撞体是简化盒（且被 AI_LOCATION_COLLIDER 盖住），不贴真实机盖/后备箱；
                // 用实测的发动机盖/后备箱顶相对车根的高度；面朝右侧外沿，腿垂到车外。
                hitRel = pd.surfaceRel;
                float surface = carPos.y + pd.surfaceRel;
                y = surface - pd.buttHeight;
            }
            if (!_diagLogged) LogDiag(ct);

            anchor.y = y + Plugin.YOffset.Value;
            _root.transform.position = anchor;
            _root.transform.localScale = Vector3.one * Mathf.Max(0.1f, Plugin.Scale.Value);
            if (Plugin.FaceCamera.Value)
            {
                Vector3 fdir = Flat(camPos - anchor);
                _root.transform.rotation = Quaternion.LookRotation(fdir, Vector3.up);
            }
            else
            {
                Vector3 fdir = Quaternion.AngleAxis(pd.yaw, Vector3.up) * fwd;
                _root.transform.rotation = Quaternion.LookRotation(fdir, Vector3.up);
            }
            SetVisible(true);

            string st2 = "on:scene=" + scene + ":pose=" + _poseIndex + "(" + pd.name + "):pos=" + anchor.x.ToString("F2") + "," + anchor.y.ToString("F2") + "," + anchor.z.ToString("F2") + ":car=" + carPos.x.ToString("F2") + "," + carPos.y.ToString("F2") + "," + carPos.z.ToString("F2") + ":floor=" + _floorY.ToString("F2") + ":cam=" + camPos.x.ToString("F2") + "," + camPos.y.ToString("F2") + "," + camPos.z.ToString("F2") + ":hitRel=" + hitRel.ToString("F2") + ":yaw=" + _root.transform.eulerAngles.y.ToString("F0") + ":mrVis=" + _mr.isVisible;
            if (st2 != _lastState && Time.unscaledTime > _logNext)
            {
                _logNext = Time.unscaledTime + 2f; _lastState = st2;
                try { Plugin.L.LogInfo("[cargirl] " + st2); } catch { }
            }
        }
    }
}
