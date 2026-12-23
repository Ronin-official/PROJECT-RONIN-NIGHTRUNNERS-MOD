using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AzureSky;

namespace Ronin.Sunset
{
    /// <summary>
    /// 永久日落（v0.4）：直接写 AzureSkyManager 的时间与太阳高度。
    /// 不做天空盒替换（游戏没打包内置 skybox shader）。
    /// </summary>
    [BepInPlugin(Guid, "NR Permanent Sunset", "0.4.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrpermanentsunset";
        public static BepInEx.Logging.ManualLogSource L;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> TimeProgression;
        public static ConfigEntry<float> SunElevation;
        public static ConfigEntry<bool> Verbose;
        public static ConfigEntry<float> RayleighR, RayleighG, RayleighB;
        public static ConfigEntry<float> MieR, MieG, MieB;
        public static ConfigEntry<float> TransR, TransG, TransB;
        public static ConfigEntry<float> Scattering, Exposure;
        public static ConfigEntry<float> SunX, SunY, SunZ;
        public static ConfigEntry<float> CloudR, CloudG, CloudB;
        public static ConfigEntry<float> Cloud2R, Cloud2G, Cloud2B;
        public static ConfigEntry<float> CloudDensity;
        public static ConfigEntry<string> ReloadKey;
        public static ConfigEntry<float> SunIntensity, SunSize;
        public static ConfigEntry<bool> TintScene;
        public static ConfigEntry<float> FogR, FogG, FogB;
        public static ConfigEntry<float> AmbR, AmbG, AmbB;
        public static ConfigEntry<float> FogDensity;
        internal static BepInEx.Configuration.ConfigFile CFG;

        public override void Load()
        {
            L = Log;
            CFG = Config;
            Enabled  = Config.Bind("Sunset", "Enabled", true, "启动后是否固定为日落");
            TimeProgression = Config.Bind("Sunset", "TimeProgression", 18.2f, "Azure 时间（0-24 小时）");
            SunElevation    = Config.Bind("Sunset", "SunElevation", 6f, "太阳高度（度，0=地平线）");
            Verbose  = Config.Bind("Sunset", "Verbose", true, "把当前值写日志");
            RayleighR = Config.Bind("Colors", "RayleighR", 0.22f, "");
            RayleighG = Config.Bind("Colors", "RayleighG", 0.18f, "");
            RayleighB = Config.Bind("Colors", "RayleighB", 0.20f, "");
            MieR = Config.Bind("Colors", "MieR", 0.45f, "");
            MieG = Config.Bind("Colors", "MieG", 0.34f, "");
            MieB = Config.Bind("Colors", "MieB", 0.26f, "");
            TransR = Config.Bind("Colors", "TransmittanceR", 0.35f, "");
            TransG = Config.Bind("Colors", "TransmittanceG", 0.30f, "");
            TransB = Config.Bind("Colors", "TransmittanceB", 0.28f, "");
            Scattering = Config.Bind("Look", "ScatteringIntensity", 0.30f, "散射强度");
            Exposure = Config.Bind("Look", "Exposure", 1.00f, "天空曝光");
            SunX = Config.Bind("Look", "SunDirX", 0.65f, "太阳方向 X");
            SunY = Config.Bind("Look", "SunDirY", 0.20f, "太阳方向 Y（越小越低）");
            SunZ = Config.Bind("Look", "SunDirZ", -0.72f, "太阳方向 Z");
            CloudR = Config.Bind("Clouds", "Color1R", 0.95f, "火烧云主色 R");
            CloudG = Config.Bind("Clouds", "Color1G", 0.52f, "火烧云主色 G");
            CloudB = Config.Bind("Clouds", "Color1B", 0.30f, "火烧云主色 B");
            Cloud2R = Config.Bind("Clouds", "Color2R", 0.85f, "云底暗部 R");
            Cloud2G = Config.Bind("Clouds", "Color2G", 0.26f, "云底暗部 G");
            Cloud2B = Config.Bind("Clouds", "Color2B", 0.22f, "云底暗部 B");
            CloudDensity = Config.Bind("Clouds", "Density", 0.25f, "云量 0-1");
            ReloadKey = Config.Bind("Sunset", "ReloadKey", "F9", "热重载配置（改完 cfg 按一下生效；F11 与 UV 导出冲突）");
            SunIntensity = Config.Bind("Sun", "Intensity", 0.15f, "太阳亮度（最影响过曝）");
            SunSize = Config.Bind("Sun", "Size", 0.8f, "太阳大小");
            TintScene = Config.Bind("Scene", "TintFogAndAmbient", true, "给雾/环绕光染成暖色（模组地图靠这个）");
            FogR = Config.Bind("Scene", "FogR", 0.42f, "");
            FogG = Config.Bind("Scene", "FogG", 0.20f, "");
            FogB = Config.Bind("Scene", "FogB", 0.14f, "");
            AmbR = Config.Bind("Scene", "AmbientR", 0.36f, "");
            AmbG = Config.Bind("Scene", "AmbientG", 0.20f, "");
            AmbB = Config.Bind("Scene", "AmbientB", 0.15f, "");
            FogDensity = Config.Bind("Scene", "FogDensity", 0.004f, "雾密度（0 = 不动）");

            try
            {
                Harmony h = new Harmony(Guid);
                h.CreateClassProcessor(typeof(Driver)).Patch();
                h.CreateClassProcessor(typeof(AzureUpdatePostfix)).Patch();
            }
            catch (Exception e) { L.LogError(e); }
        }
    }


    /// <summary>挂在 Azure 自己的 Update 之后写，保证是渲染前最后一次赋值</summary>
    [HarmonyPatch(typeof(AzureSkyManager), "Update")]
    internal static class AzureUpdatePostfix
    {
        internal static int _pushed;
        internal static bool _loggedUniform;
        private static float _nextLog;

        private static void Postfix(AzureSkyManager __instance)
        {
            try
            {
                SunsetState.TickState();
                if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
                if (__instance == null) return;

                try { __instance.m_timeProgression = Plugin.TimeProgression.Value; } catch { }
                try
                {
                    var tc = __instance.timeController;
                    if (tc != null) tc.timeline = Plugin.TimeProgression.Value;
                }
                catch { }

                // 直接把太阳压到低角度：Azure 的散射是按太阳方向算的
                try
                {
                    float elev = Plugin.SunElevation.Value;
                    var q = Quaternion.Euler(elev, 200f, 0f);
                    try { if (__instance.sunTransform != null) __instance.sunTransform.rotation = q; } catch { }
                    try { if (__instance.directionalLight != null) __instance.directionalLight.transform.rotation = q; } catch { }
                    try { __instance.m_sunElevation = elev; } catch { }
                    try { __instance.m_sunSimpleRotation = q; } catch { }
                }
                catch { }

                // 内部方法：把当前时间求值后的参数推到 shader
                try
                {
                    var mi = AccessTools.Method(typeof(AzureSkyManager), "UpdateShaderUniforms");
                    if (mi != null) { mi.Invoke(__instance, null); _pushed++; }
                    else
                    {
                        var mi2 = AccessTools.Method(typeof(AzureSkyManager), "SetMaterialsShader");
                        if (mi2 != null) { mi2.Invoke(__instance, null); _pushed++; }
                    }
                }
                catch { }

                // 覆盖全局参数（另有 onPreRender 兜底）
                SunsetCore.WriteGlobals();
                // 再覆盖一次：Azure 很可能用的是全局 shader 参数（不是材质属性）
                try
                {
                    Shader.SetGlobalColor("_Azure_RayleighColor", new Color(Plugin.RayleighR.Value, Plugin.RayleighG.Value, Plugin.RayleighB.Value));
                    Shader.SetGlobalColor("_Azure_MieColor", new Color(Plugin.MieR.Value, Plugin.MieG.Value, Plugin.MieB.Value));
                    Shader.SetGlobalColor("_Azure_TransmittanceColor", new Color(Plugin.TransR.Value, Plugin.TransG.Value, Plugin.TransB.Value));
                    Shader.SetGlobalFloat("_Azure_ScatteringIntensity", Plugin.Scattering.Value);
                    Shader.SetGlobalFloat("_Azure_Exposure", Plugin.Exposure.Value);
                    var dir = new Vector4(Plugin.SunX.Value, Plugin.SunY.Value, Plugin.SunZ.Value, 0f);
                    Shader.SetGlobalVector("_Azure_SunDirection", dir);

                    if (!_loggedUniform)
                    {
                        _loggedUniform = true;
                        Plugin.L?.LogInfo("[sunset] wrote GLOBAL uniforms (rayleigh/mie/transm/scattering/exposure/sunDir)");
                    }
                }
                catch { }
            }
            catch { }

            try
            {
                if (Time.unscaledTime >= _nextLog)
                {
                    _nextLog = Time.unscaledTime + 5f;
                    Plugin.L?.LogInfo("[sunset] push attempts=" + _pushed);
                }
            }
            catch { }
        }
    }


    internal static class SunsetCore
    {
        static bool _saved, _wasOn;
        static Color _fogC, _ambC;
        static bool _fogOn;
        static float _fogDens, _ambInt;
        static UnityEngine.Rendering.AmbientMode _ambMode;

        internal static void WriteGlobals()
        {
            try
            {
                if (Plugin.Enabled == null || !Plugin.Enabled.Value) return;
                Shader.SetGlobalColor("_Azure_RayleighColor", new Color(Plugin.RayleighR.Value, Plugin.RayleighG.Value, Plugin.RayleighB.Value));
                Shader.SetGlobalColor("_Azure_MieColor", new Color(Plugin.MieR.Value, Plugin.MieG.Value, Plugin.MieB.Value));
                Shader.SetGlobalColor("_Azure_TransmittanceColor", new Color(Plugin.TransR.Value, Plugin.TransG.Value, Plugin.TransB.Value));
                Shader.SetGlobalFloat("_Azure_ScatteringIntensity", Plugin.Scattering.Value);
                Shader.SetGlobalFloat("_Azure_Exposure", Plugin.Exposure.Value);
                Shader.SetGlobalVector("_Azure_SunDirection", new Vector4(Plugin.SunX.Value, Plugin.SunY.Value, Plugin.SunZ.Value, 0f));
                Shader.SetGlobalFloat("_Azure_SunTextureIntensity", Plugin.SunIntensity.Value);
                Shader.SetGlobalFloat("_Azure_SunTextureSize", Plugin.SunSize.Value);

                if (Plugin.TintScene.Value)
                {
                    var fog = new Color(Plugin.FogR.Value, Plugin.FogG.Value, Plugin.FogB.Value);
                    RenderSettings.fogColor = fog;
                    if (Plugin.FogDensity.Value > 0f)
                    {
                        RenderSettings.fog = true;
                        RenderSettings.fogMode = FogMode.ExponentialSquared;
                        RenderSettings.fogDensity = Plugin.FogDensity.Value;
                    }
                    RenderSettings.ambientLight = new Color(Plugin.AmbR.Value, Plugin.AmbG.Value, Plugin.AmbB.Value);
                    RenderSettings.ambientIntensity = 0.9f;
                }

                var c1 = new Color(Plugin.CloudR.Value, Plugin.CloudG.Value, Plugin.CloudB.Value);
                var c2 = new Color(Plugin.Cloud2R.Value, Plugin.Cloud2G.Value, Plugin.Cloud2B.Value);
                Shader.SetGlobalColor("_Azure_DynamicCloudColor1", c1);
                Shader.SetGlobalColor("_Azure_DynamicCloudColor2", c2);
                Shader.SetGlobalFloat("_Azure_DynamicCloudDensity", Plugin.CloudDensity.Value);
                Shader.SetGlobalColor("_Azure_StaticCloudColor", c1);
                Shader.SetGlobalColor("_Azure_StaticLowCloudColor", c1);
                Shader.SetGlobalColor("_Azure_StaticHigCloudColor", c2);
            }
            catch { }
        }
    }


    internal static class SunsetState
    {
        static bool _saved, _wasOn;
        static Color _fogC, _ambC;
        static bool _fogOn;
        static float _fogDens, _ambInt;
        static UnityEngine.Rendering.AmbientMode _ambMode;

        internal static void TickState()
        {
            try
            {
                bool on = Plugin.Enabled != null && Plugin.Enabled.Value;
                if (on && !_wasOn)
                {
                    _wasOn = true;
                    if (!_saved)
                    {
                        _saved = true;
                        _fogC = RenderSettings.fogColor;
                        _fogOn = RenderSettings.fog;
                        _fogDens = RenderSettings.fogDensity;
                        _ambC = RenderSettings.ambientLight;
                        _ambInt = RenderSettings.ambientIntensity;
                        _ambMode = RenderSettings.ambientMode;
                    }
                }
                else if (!on && _wasOn)
                {
                    _wasOn = false;
                    if (_saved)
                    {
                        RenderSettings.fogColor = _fogC;
                        RenderSettings.fog = _fogOn;
                        RenderSettings.fogDensity = _fogDens;
                        RenderSettings.ambientLight = _ambC;
                        RenderSettings.ambientIntensity = _ambInt;
                        RenderSettings.ambientMode = _ambMode;
                        DynamicGI.UpdateEnvironment();
                        Plugin.L?.LogInfo("[sunset] OFF - fog/ambient restored");
                    }
                }
            }
            catch { }
        }
    }

    internal class SunsetLate : MonoBehaviour
    {
        void LateUpdate()
        {
            SunsetCore.WriteGlobals();
        }
    }

    [HarmonyPatch(typeof(RCC_CarControllerV3), "FixedUpdate")]
    internal static class Driver
    {
        static bool _init;
        static KeyCode _reloadKey = KeyCode.F9;
        static AzureSkyManager _mgr;
        static float _nextFind;
        static float _nextLog;
        static bool _hadValues;

        static void Postfix()
        {
            try
            {
                if (!_init)
                {
                    _init = true;
                    try { EnsureHost(); } catch { }
                    try { _reloadKey = (KeyCode)Enum.Parse(typeof(KeyCode), Plugin.ReloadKey.Value, true); } catch { }
                    
                }

                if (Input.GetKeyDown(_reloadKey))
                {
                    try
                    {
                        Plugin.CFG.Reload();
                        Plugin.L?.LogInfo("[sunset] config reloaded rayleigh=" + Plugin.RayleighG.Value.ToString("0.00") +
                                          " mie=" + Plugin.MieR.Value.ToString("0.00") +
                                          " scatter=" + Plugin.Scattering.Value.ToString("0.00") +
                                          " expo=" + Plugin.Exposure.Value.ToString("0.00") +
                                          " cloud=" + Plugin.CloudDensity.Value.ToString("0.00"));
                    }
                    catch (Exception e) { Plugin.L?.LogWarning("[sunset] reload failed: " + e.Message); }
                }

                if (_mgr == null && Time.unscaledTime >= _nextFind)
                {
                    _nextFind = Time.unscaledTime + 5f;
                    var all = Resources.FindObjectsOfTypeAll<AzureSkyManager>();
                    if (all != null && all.Length > 0)
                    {
                        _mgr = all[0];
                        Plugin.L?.LogInfo("[sunset] manager found: " + all.Length);
                        LogState("found");
                    }
                }
                if (_mgr == null) return;

                if (Plugin.Verbose != null && Plugin.Verbose.Value && Time.unscaledTime >= _nextLog)
                {
                    _nextLog = Time.unscaledTime + 5f;
                    LogState("tick");
                }

                if (!Plugin.Enabled.Value) return;

                try { _mgr.m_timeProgression = Plugin.TimeProgression.Value; } catch { }
                try { _mgr.m_sunElevation = Plugin.SunElevation.Value; } catch { }
            }
            catch { }
        }



        internal static void DumpSkyMaterial()
        {
            try
            {
                var mat = RenderSettings.skybox;
                if (mat == null) { Plugin.L?.LogWarning("[sunset] skybox material is null"); return; }
                var sh = mat.shader;
                if (sh == null) { Plugin.L?.LogWarning("[sunset] skybox shader is null"); return; }
                Plugin.L?.LogInfo("[sunset] === skybox material: " + mat.name + " / shader " + sh.name);
                int n = sh.GetPropertyCount();
                Plugin.L?.LogInfo("[sunset] property count = " + n);
                for (int i = 0; i < n && i < 120; i++)
                {
                    string pname = "?";
                    try { pname = sh.GetPropertyName(i); } catch { }
                    string t = "?";
                    try { t = sh.GetPropertyType(i).ToString(); } catch { }
                    string v = "";
                    try
                    {
                        if (mat.HasProperty(pname))
                        {
                            if (t.IndexOf("Float", StringComparison.OrdinalIgnoreCase) >= 0) v = mat.GetFloat(pname).ToString("0.000");
                            else if (t.IndexOf("Color", StringComparison.OrdinalIgnoreCase) >= 0) { var c = mat.GetColor(pname); v = c.r.ToString("0.00") + "," + c.g.ToString("0.00") + "," + c.b.ToString("0.00"); }
                            else if (t.IndexOf("Vector", StringComparison.OrdinalIgnoreCase) >= 0) { var q = mat.GetVector(pname); v = q.x.ToString("0.00") + "," + q.y.ToString("0.00") + "," + q.z.ToString("0.00"); }
                        }
                    }
                    catch { }
                    Plugin.L?.LogInfo("[sunset]  " + i + "  " + pname + "  [" + t + "]  " + v);
                }
            }
            catch (Exception e) { Plugin.L?.LogWarning("[sunset] dump sky failed: " + e.Message); }
        }

        static GameObject _host;
        static void EnsureHost()
        {
            if (_host != null) return;
            _host = new GameObject("RoninSunsetLate");
            UnityEngine.Object.DontDestroyOnLoad(_host);
            _host.hideFlags = HideFlags.HideAndDontSave;
            _host.AddComponent<SunsetLate>();
            Plugin.L?.LogInfo("[sunset] LateUpdate host created");
        }

        static void LogState(string tag)
        {
            try
            {
                float t = -999f, e = -999f;
                try { t = _mgr.m_timeProgression; } catch { }
                try { e = _mgr.m_sunElevation; } catch { }
                Plugin.L?.LogInfo("[sunset] " + tag + " timeProg=" + t.ToString("0.00") + " sunElev=" + e.ToString("0.00") +
                                  " target=(" + Plugin.TimeProgression.Value.ToString("0.00") + "," + Plugin.SunElevation.Value.ToString("0.00") + ")");
            }
            catch { }
        }
    }
}
