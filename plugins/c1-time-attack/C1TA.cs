using System;
using System.Globalization;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace Ronin.C1TA
{
    /// <summary>
    /// UI language shared with Ronin Menu UI. The F3 menu button writes
    /// BepInEx\config\ronin.language.txt ("zh" / "en") and calls MenuApi.SetLanguage.
    /// </summary>
    internal static class Loc
    {
        internal static bool En;
        static bool _loaded;

        static string FilePath
        {
            get
            {
                try { return System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "config", "ronin.language.txt"); }
                catch { return null; }
            }
        }

        internal static void Load()
        {
            _loaded = true;
            try
            {
                string p = FilePath;
                if (!string.IsNullOrEmpty(p) && System.IO.File.Exists(p))
                    En = (System.IO.File.ReadAllText(p) ?? "").Trim().ToLowerInvariant().StartsWith("en");
            }
            catch { En = false; }
        }

        internal static bool IsEn { get { if (!_loaded) Load(); return En; } }

        internal static void Set(string lang)
        {
            En = !string.IsNullOrEmpty(lang) && lang.Trim().ToLowerInvariant().StartsWith("en");
            _loaded = true;
        }

        internal static string T(string cn, string en) { return IsEn ? (en ?? cn) : cn; }

        internal static string CarKind(string kind)
        {
            if (!IsEn) return kind;
            switch ((kind ?? "").Trim())
            {
                case "模组车": return "Custom";
                case "原厂车": return "Stock";
                case "未知": return "Unknown";
                case "未知车辆": return "Unknown car";
                default: return kind;
            }
        }

        internal static string CarName(string name)
        {
            if (IsEn && (name ?? "").Trim() == "未知车辆") return "Unknown car";
            return name;
        }
    }

    /// <summary>
    /// NR C1 Time Attack — C1 地图自由跑圈计时（BepInEx 6 / IL2CPP）。
    ///
    /// 每帧 tick 的宿主不用 GodConstant.Update：D:\NR3312 里装了 AZX 原生框架，
    /// AZX 在原生层用 MinHook detour 了 GodConstant.Update，Harmony 再往同一个函数入口
    /// 写 detour 会崩（同仓库 nr-engheat328 / nr-music328 / nr-uv2 都已踩过这个坑）。
    /// 这里沿用已在当前游戏里验证可用的 AZX-safe 方案：自建 PlanetJem.Debugging.ImguiDrawer
    /// 实例 + 只 patch ImguiDrawer.OnGUI（Time.frameCount 去重），兜底再挂
    /// PlanetJem.Audio.MusicPlayer.Update 作为第二 tick 源。两个来源共用 frameCount 去重。
    /// </summary>
    [BepInPlugin(Guid, "NR C1 Time Attack", Version)]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.c1ta";
        public const string Version = "1.9.8";

        public static BepInEx.Logging.ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> Mode;
        internal static ConfigEntry<string> StartPos;
        internal static ConfigEntry<string> StartForward;
        internal static ConfigEntry<float> BestNormalSec;
        internal static ConfigEntry<float> BestFlyingSec;
        internal static ConfigEntry<float> MinLapSec;
        internal static ConfigEntry<bool> DebugLog;
        internal static ConfigEntry<bool> HudPreview;
        internal static ConfigEntry<bool> AutoTeleportOnEnter;
        internal static ConfigEntry<bool> LockStartLines;
        internal static ConfigEntry<bool> AutoReturnOnReset;
        internal static ConfigEntry<string> Loop;
        internal static ConfigEntry<string> InnerStartPos;
        internal static ConfigEntry<string> InnerStartForward;

        // 可选调参项（需求列表之外的附加配置，均有合理默认值）
        internal static ConfigEntry<string> StartMode;
        internal static ConfigEntry<string> MapRootName;
        internal static ConfigEntry<string> StartLocal;
        internal static ConfigEntry<string> StartLocalForward;
        internal static ConfigEntry<string> HotlapStartLocal;
        internal static ConfigEntry<float> GateHalfWidth;
        internal static ConfigEntry<float> AutoRescanSec;
        internal static ConfigEntry<float> GateRadius;
        internal static ConfigEntry<float> GateHeight;
        internal static ConfigEntry<float> MinSpeed;
        internal static ConfigEntry<string> HudMode;
        internal static ConfigEntry<bool> StartMarker;
        internal static ConfigEntry<bool> HistoryFile;
        internal static ConfigEntry<bool> FlashStart;
        internal static ConfigEntry<string> FlashKey;
        internal static ConfigEntry<bool> PhoneMessage;
        internal static ConfigEntry<string> CaptureKey;
        internal static ConfigEntry<string> ResetKey;

        public override void Load()
        {
            L = Log;
            try { Loc.Load(); } catch { }
            try { BindConfig(); } catch (Exception e) { L?.LogError("[c1ta] config bind: " + e); }
            try { State.Init(); } catch (Exception e) { L?.LogError("[c1ta] state init: " + e); }
            try { Hud.Reset(); } catch (Exception e) { L?.LogError("[c1ta] hud init: " + e); }
            try { TickHost.Install(); } catch (Exception e) { L?.LogError("[c1ta] tick install: " + e); }

            try
            {
                L.LogInfo("[c1ta] NR C1 Time Attack " + Version + " loaded"
                    + " | lang=" + (Loc.IsEn ? "en" : "zh")
                    + " | tick=PlanetJem.Debugging.ImguiDrawer.OnGUI (AZX-safe, GodConstant.Update untouched)"
                    + " | keys: " + State.CaptureKey + "=set start line " + State.ResetKey + "=reset"
                    + " | mode=" + Plugin.Mode.Value
                    + " | hud=" + Cfg.Str(Plugin.HudMode, "native")
                    + " | marker=" + Cfg.Bool(Plugin.StartMarker, true)
                    + " | history=" + Cfg.Bool(Plugin.HistoryFile, true)
                    + " | flashStart=" + Cfg.Bool(Plugin.FlashStart, true)
                    + "(" + State.KeyName(State.FlashKey) + ")"
                    + " | phone=" + Cfg.Bool(Plugin.PhoneMessage, true)
                    + " | startMode=" + (State.UseAcMode ? "ac(AC C1 outer loop line)" : "manual")
                    + " | startSet=" + State.StartSet
                    + " | lapsFile=" + History.Path
                    + " | cfg=" + Config.ConfigFilePath);
                if (!State.StartSet)
                {
                    if (State.UseAcMode)
                        L.LogInfo("[c1ta] 起跑线来源 = ac：进入 C1 地图（找地图根 " + Cfg.Str(Plugin.MapRootName, "RoninFukuokaRoam") + "）后，自动用 AC 原版 C1 起终点线数据换算世界坐标；"
                            + "找不到地图根时可开车到起跑线（车头朝行车方向）按 " + State.CaptureKey + " 手动取点（会切到 manual 模式）。"
                            + " startLocal=" + Fmt.Vec3(State.LocalStart) + " startLocalForward=" + Fmt.Vec3(State.LocalFwd)
                            + " gateHalfWidth=" + State.GateHalfWidth.ToString("0.0", CultureInfo.InvariantCulture));
                    else
                        L.LogInfo("[c1ta] 起跑线来源 = manual 且未设置：进游戏后把车开到起跑线（车头朝行车方向）按 " + State.CaptureKey + " 取点，坐标会写入配置。");
                }
                if (Cfg.Bool(Plugin.FlashStart, true))
                    L.LogInfo("[c1ta] 起跑方式：闪大灯起跑（" + State.KeyName(State.FlashKey) + "）。"
                        + "普通圈=线上闪灯立即计时；飞行圈=闪灯后待发车，第一次穿起终点线开始计时。FlashStart=false 可回退到旧逻辑（穿线自动起跑）。");
            }
            catch (Exception e) { L?.LogError("[c1ta] load log: " + e); }
        }

        void BindConfig()
        {
            Enabled = Config.Bind("C1TA", "Enabled", true,
                "启用 C1 计时赛（HUD + 计时）。false = 完全不显示、不处理按键。");
            Mode = Config.Bind("C1TA", "Mode", "normal",
                "计时模式：normal = 普通圈（每次穿过起跑线完成一圈并记录），flying = 飞行圈（先跑一圈出场圈/OUT LAP，之后每一圈才计成绩）。游戏内进 C1TA 菜单页按 0 切换并写回这里（F5 快捷键已删除）。");
            StartPos = Config.Bind("C1TA", "StartPos", "",
                "manual 模式起跑线中心坐标 \"x,y,z\"。默认留空 = 未设置；开车到起跑线按 CaptureStartKey（默认 Insert）会自动写入当前车位置。");
            StartForward = Config.Bind("C1TA", "StartForward", "",
                "manual 模式起跑线前向（平面法向）\"x,y,z\"，只看水平分量。默认留空 = 未设置；取点时会取车头朝向的水平投影写入。");
            BestNormalSec = Config.Bind("C1TA", "BestNormalSec", -1f,
                "普通模式最佳成绩（秒，-1 = 无）。完圈时自动写入。");
            BestFlyingSec = Config.Bind("C1TA", "BestFlyingSec", -1f,
                "飞行圈模式最佳成绩（秒，-1 = 无）。只记录有效飞行圈。");
            MinLapSec = Config.Bind("C1TA", "MinLapSec", 15f,
                "最小有效圈时长/穿线间隔（秒）。两次穿线间隔小于该值视为抖动/倒车压线，忽略这次穿线。");
            DebugLog = Config.Bind("C1TA", "DebugLog", false,
                "详细日志：每次穿线的侧值/横向距离/高度差/速度、场景名、玩家车状态。完圈日志始终输出。");
            HudPreview = Config.Bind("C1TA", "HudPreview", false,
                "调试用：不进入 C1 也能显示一份模拟 HUD（用于检查左上角排版）；正常游玩请保持 false，改完重启游戏。");
            AutoTeleportOnEnter = Config.Bind("C1TA", "AutoTeleportOnEnter", true,
                "进入 C1（切图/换车再进图/出车库）后，如果车不在起跑线附近，自动放到起跑线后 8m、面朝行车方向；false = 不自动传，自己开过去。");
            LockStartLines = Config.Bind("C1TA", "LockStartLines", true,
                "把两条起跑线钉死在 C1（外环 122.373,786.283,-1180.201 / 内环 122.373,786.283,-1188.000）；true 时 Insert 取点和 StartPos 配置都不会再移动起点，启动时自动把配置校正回固定值。只有改成 false 才允许重新取点/改起点。");
            AutoReturnOnReset = Config.Bind("C1TA", "AutoReturnOnReset", true,
                "C1 撞车/掉出赛道/按回安全点·回地图起点/被传到停车场出生点(地图原点)后，自动回到【当前环】起跑线后 8m（不切环、不自动起跑，按 L 闪灯重跑）；拍照模式期间先不传，退出拍照后再回。false = 关闭自动回起点。");
            Loop = Config.Bind("C1TA", "Loop", "outer",
                "当前环：outer = 外环（右幅 +X），inner = 内环（左幅 -X）。地图菜单 C1TA 页按 1/2 会写回这里；内外环各自独立记录与分段闸门。");
            InnerStartPos = Config.Bind("C1TA", "InnerStartPos", "122.373,786.283,-1188.000",
                "内环起跑线中心（世界坐标）。默认取左幅车道中心（外环起点左侧约 7.8m）。按 Insert 只会改当前环的起点。");
            InnerStartForward = Config.Bind("C1TA", "InnerStartForward", "-0.992,0,0.125",
                "内环起跑线行车前向（水平）；与外环相反，沿左幅车道 -X 方向。");

            StartMode = Config.Bind("C1TA", "StartMode", "ac",
                "起跑线来源：ac = 用 AC 原版 C1 外环起终点线数据（AC 世界坐标，经地图根 RoninFukuokaRoam 变换到世界坐标，自动、无需取点）；manual = 用 StartPos/StartForward（游戏内取点）。按取点键会写回 manual。");
            MapRootName = Config.Bind("C1TA", "MapRootName", "RoninFukuokaRoam",
                "[可选] ac 模式：C1 地图根 GameObject 名称（Ronin.FukuokaRoam 创建，默认 RoninFukuokaRoam）。找不到它 = 地图未加载。");
            StartLocal = Config.Bind("C1TA", "StartLocal", "126.35,-14.62,-1188.00",
                "[可选] ac 模式：网格坐标下的 C1 起终点线中心（AC_TIME_0 门中心）。网格坐标 = AC 世界坐标 - AC_PIT_0(-2030.645,16.063,864.829)；"
                + "该值对应 AC 世界 (-1904.30,-1.09,-287.24)。运行时 startWorld = 地图根.position + 地图根.rotation * StartLocal。");
            StartLocalForward = Config.Bind("C1TA", "StartLocalForward", "-0.9931,0,0.1170",
                "[可选] ac 模式：网格坐标下的行车前向（水平，AC 原版 ideal_line.ai 起点附近切线）。运行时再乘地图根旋转并水平归一化。");
            HotlapStartLocal = Config.Bind("C1TA", "HotlapStartLocal", "289.704,-17.005,-1687.066",
                "[可选] ac 模式：AC 圈速挑战赛(TA/Hotlap)发车点（AC_HOTLAP_START_0）的网格坐标。"
                + "该值对应 AC 世界 (-1740.94,-0.94,-822.24)，沿赛道距 AC_TIME_0 计时线约 638m；"
                + "飞行圈传送与闪灯判定使用它。");
            GateHalfWidth = Config.Bind("C1TA", "GateHalfWidth", 12f,
                "[可选] ac 模式：起终点线判定半宽（米）。穿线点横向偏离线中心超过该值不算过线（C1 路宽约 20m，12 较稳）。");
            GateRadius = Config.Bind("C1TA", "GateRadius", 40f,
                "[可选] manual 模式：起跑线判定半径（米，水平方向）：穿线点离起跑点的横向距离超过它不算过线。");
            GateHeight = Config.Bind("C1TA", "GateHeight", 12f,
                "[可选] 起跑线判定高度差（米）：防止高架/下层道路共用同一平面坐标时串线。");
            MinSpeed = Config.Bind("C1TA", "MinSpeed", 5f,
                "[可选] 最小穿线速度（米/秒）：低速蠕动/停车压线不算过线。");
            AutoRescanSec = Config.Bind("C1TA", "AutoRescanSec", 1f,
                "[可选] ac 模式：地图未加载/地图根丢失时，重新查找 RoninFukuokaRoam 的最小间隔（秒）。找到后每帧校验存活与变换。");
            HudMode = Config.Bind("C1TA", "HudMode", "native",
                "HUD 实现：native = 用游戏原生 StatusBanner 横幅显示过线成绩（默认，不再自绘 HUD）；imgui = 用旧的自绘 HUD（TMPro，拿不到字体时回退 IMGUI）。native 调用失败时会自动回退自绘 HUD。");
            StartMarker = Config.Bind("C1TA", "StartMarker", true,
                "[可选] 在起终点线世界位置放一个 mapIcon（TIME_TRIAL 小地图/大地图标记）；false = 不显示。mapIcon 不可用时回退为世界光柱。");
            HistoryFile = Config.Bind("C1TA", "HistoryFile", true,
                "[可选] 每次过线把圈速追加到 BepInEx\\C1TA\\laps.txt（含 OUT LAP / 计时开始 / 忽略的过短穿越）。");
            FlashStart = Config.Bind("C1TA", "FlashStart", true,
                "闪大灯起跑：true = 普通圈在起终点线附近闪灯立即开始计时，飞行圈闪灯后待发车、第一次穿线才开始计时；false = 旧逻辑（穿线自动起跑/OUT LAP）。");
            FlashKey = Config.Bind("C1TA", "FlashKey", "L",
                "[可选] 闪大灯起跑的按键（UnityEngine.KeyCode 名，默认 L = 游戏闪大灯键）。");
            PhoneMessage = Config.Bind("C1TA", "PhoneMessage", true,
                "[可选] 每完成一圈向游戏手机发一条消息（PhoneController.SendText，发件人 C1 TIME ATTACK）；关闭则只走原生横幅+历史文件。");
            CaptureKey = Config.Bind("C1TA", "CaptureStartKey", "Insert",
                "[可选] 取起跑点的按键（把当前车位置/车头朝向写成起跑线，并切到 manual 模式）。默认 Insert。");
            ResetKey = Config.Bind("C1TA", "ResetKey", "End",
                "[可选] 重置当前会话的按键（清当前圈/出场圈/圈数，保留最佳成绩）。默认 End。");
        }
    }

    // ------------------------------------------------------------------ 小工具

    internal static class Cfg
    {
        internal static bool Bool(BepInEx.Configuration.ConfigEntry<bool> e, bool def)
        {
            try { return e != null ? e.Value : def; } catch { return def; }
        }

        internal static float Float(BepInEx.Configuration.ConfigEntry<float> e, float def)
        {
            try { return e != null ? e.Value : def; } catch { return def; }
        }

        internal static string Str(BepInEx.Configuration.ConfigEntry<string> e, string def)
        {
            try { return e != null ? e.Value : def; } catch { return def; }
        }
    }

    internal static class Fmt
    {
        internal const string NoTime = "--:--.---";

        internal static string Sec(float t)
        {
            if (t < 0f) return NoTime;
            int m = (int)(t / 60f);
            float s = t - m * 60f;
            if (m > 595) return NoTime;
            return m.ToString("00", CultureInfo.InvariantCulture) + ":"
                 + s.ToString("00.000", CultureInfo.InvariantCulture);
        }

        internal static string Vec3(Vector3 v)
        {
            return v.x.ToString("F3", CultureInfo.InvariantCulture) + ","
                 + v.y.ToString("F3", CultureInfo.InvariantCulture) + ","
                 + v.z.ToString("F3", CultureInfo.InvariantCulture);
        }

        /// <summary>湾岸街机风格时间：03'19"195。</summary>
        internal static string Wmmt(float t)
        {
            if (t < 0f) return "--'--\"---";
            int total = (int)Math.Floor(t * 1000f + 0.0001f);
            if (total < 0) total = 0;
            int ms = total % 1000;
            int s = (total / 1000) % 60;
            int m = total / 60000;
            if (m > 99) return "--'--\"---";
            return m.ToString("00", CultureInfo.InvariantCulture) + "'"
                 + s.ToString("00", CultureInfo.InvariantCulture) + "\""
                 + ms.ToString("000", CultureInfo.InvariantCulture);
        }

        /// <summary>湾岸街机风格差值：(+00'00"123) / (-00'00"002) / (±00'00"000)。</summary>
        internal static string DeltaWmmt(float d, bool hasBaseline)
        {
            if (!hasBaseline) return "(--'--\"---)";
            int sign = 0;
            if (d < -0.0005f) sign = -1;
            else if (d > 0.0005f) sign = 1;
            int total = (int)Math.Floor(Math.Abs(d) * 1000f + 0.5f);
            int ms = total % 1000;
            int s = (total / 1000) % 60;
            int m = total / 60000;
            string sg = sign < 0 ? "-" : (sign > 0 ? "+" : "±");
            return "(" + sg + m.ToString("00", CultureInfo.InvariantCulture) + "'"
                 + s.ToString("00", CultureInfo.InvariantCulture) + "\""
                 + ms.ToString("000", CultureInfo.InvariantCulture) + ")";
        }
    }

    // ------------------------------------------------------------------ 状态机

    internal static class State
    {
        internal enum TaMode { Normal = 0, Flying = 1 }

        internal static TaMode Mode = TaMode.Normal;

        internal static bool StartSet;
        internal static bool LoopInner;              // false=外环(默认) true=内环
        internal static Vector3 OuterStart = new Vector3(122.373f, 786.283f, -1180.201f);
        internal static Vector3 OuterFwd = new Vector3(0.992f, 0f, -0.125f);
        internal static Vector3 InnerStart = new Vector3(122.373f, 786.283f, -1188.000f);
        internal static Vector3 InnerFwd = new Vector3(-0.992f, 0f, 0.125f);
        internal static bool Finished;               // 完赛结果停留：计时已停，HUD 显示上一圈四段
        internal static Vector3 Start;
        internal static Quaternion RootRot = Quaternion.identity;
        internal static Vector3 Fwd = Vector3.forward;

        internal static bool UseAcMode = true;      // StartMode = ac（运行时开关；取点后变 false 直到重启）
        internal static bool AcStart;               // 当前起跑线来自 AC C1 固定起终点线数据
        internal static string StartSource = "";    // "ac" / "manual" / ""（HUD/日志用）

        // ac 模式数据（网格/AC 本地坐标，运行时经地图根变换到世界坐标）
        // 网格坐标 = AC 世界坐标 - AC_PIT_0(-2030.645,16.063,864.829)
        internal static Vector3 LocalStart = new Vector3(126.35f, -14.62f, -1188.00f);
        internal static Vector3 LocalFwd = new Vector3(-0.9931f, 0f, 0.1170f);
        internal static Vector3 LocalHotlap = new Vector3(289.704f, -17.005f, -1687.066f);
        internal static Vector3 HotlapWorld = Vector3.zero;   // AC_HOTLAP_START_0 世界坐标（地图根变换后）
        internal static float GateHalfWidth = 12f;

        internal static bool Timing;      // 当前有效圈/飞行圈正在计时
        internal static bool WaitStartCross; // 闪灯时车在起跑线后方：计时已跑，等第一次正向穿线才正式开始计圈
        internal static bool OutLap;      // 飞行圈模式的出场圈正在计时
        internal static bool Armed;       // 闪大灯起跑：飞行圈"待发车"（等第一次穿线开始计时）
        internal static bool FlashStart = true;  // 闪大灯起跑开关（配置）
        internal static bool HudPreviewOn = false;
        internal static bool AutoTeleportOnEnterOn = true;
        internal static bool LockStartLinesOn = true;
        internal static bool AutoReturnOnResetOn = true;
        internal static readonly Vector3 PinnedOuterStart = new Vector3(122.373f, 786.283f, -1180.201f);
        internal static readonly Vector3 PinnedOuterFwd = new Vector3(0.992f, 0f, -0.125f);
        internal static readonly Vector3 PinnedInnerStart = new Vector3(122.373f, 786.283f, -1188.000f);
        internal static readonly Vector3 PinnedInnerFwd = new Vector3(-0.992f, 0f, 0.125f);
        internal static KeyCode FlashKey = KeyCode.L;
        internal static float LapStart;   // Time.time
        internal static float OutStart;   // Time.time
        internal static int Laps;
        internal static float Last = -1f;
        internal static float BestNormal = -1f;
        internal static float BestFlying = -1f;

        internal static float MinLapSec = 15f;
        internal static float ManualGateRadius = 40f;
        internal static float ManualGateHeight = 12f;
        internal static float GateRadius = 40f;   // 当前生效（ac 模式 = GateHalfWidth）
        internal static float GateHeight = 12f;   // 当前生效
        internal static float MinSpeed = 5f;

        internal static KeyCode CaptureKey = KeyCode.Insert;
        internal static KeyCode ResetKey = KeyCode.End;

        internal static string MsgCn = "";
        internal static string MsgEn = "";
        internal static float MsgUntil = -1f;
        internal static string MsgNow
        {
            get { return (Loc.IsEn && !string.IsNullOrEmpty(MsgEn)) ? MsgEn : MsgCn; }
        }

        internal static void Init()
        {
            Mode = ParseMode(Cfg.Str(Plugin.Mode, "normal"));
            MinLapSec = Mathf.Max(1f, Cfg.Float(Plugin.MinLapSec, 15f));
            ManualGateRadius = Mathf.Max(1f, Cfg.Float(Plugin.GateRadius, 40f));
            ManualGateHeight = Mathf.Max(0f, Cfg.Float(Plugin.GateHeight, 12f));
            GateRadius = ManualGateRadius;
            GateHeight = ManualGateHeight;
            MinSpeed = Mathf.Max(0f, Cfg.Float(Plugin.MinSpeed, 5f));

            CaptureKey = ParseKey(Cfg.Str(Plugin.CaptureKey, "Insert"), KeyCode.Insert);
            ResetKey = ParseKey(Cfg.Str(Plugin.ResetKey, "End"), KeyCode.End);
            FlashKey = ParseKey(Cfg.Str(Plugin.FlashKey, "L"), KeyCode.L);
            FlashStart = Cfg.Bool(Plugin.FlashStart, true);
            HudPreviewOn = Cfg.Bool(Plugin.HudPreview, false);
            AutoTeleportOnEnterOn = Cfg.Bool(Plugin.AutoTeleportOnEnter, true);
            LockStartLinesOn = Cfg.Bool(Plugin.LockStartLines, true);
            AutoReturnOnResetOn = Cfg.Bool(Plugin.AutoReturnOnReset, true);

            BestNormal = Cfg.Float(Plugin.BestNormalSec, -1f);
            if (BestNormal < 0f) BestNormal = -1f;
            BestFlying = Cfg.Float(Plugin.BestFlyingSec, -1f);
            if (BestFlying < 0f) BestFlying = -1f;

            // ac 模式数据（配置覆盖默认的 AC 原版 C1 起终点线；网格坐标 = AC 世界坐标 - AC_PIT_0）
            Vector3 ls, lf;
            if (ParseVec3(Cfg.Str(Plugin.StartLocal, "126.35,-14.62,-1188.00"), out ls))
                LocalStart = ls;
            else
                try { Plugin.L?.LogWarning("[c1ta] StartLocal 解析失败，使用内置 AC C1 坐标 " + Fmt.Vec3(LocalStart)); } catch { }
            if (ParseVec3(Cfg.Str(Plugin.StartLocalForward, "-0.9931,0,0.1170"), out lf) && lf.sqrMagnitude > 0.0001f)
                LocalFwd = lf.normalized;
            else
                try { Plugin.L?.LogWarning("[c1ta] StartLocalForward 解析失败，使用内置前向 " + Fmt.Vec3(LocalFwd)); } catch { }
            GateHalfWidth = Mathf.Max(1f, Cfg.Float(Plugin.GateHalfWidth, 12f));
            Vector3 hl;
            if (ParseVec3(Cfg.Str(Plugin.HotlapStartLocal, "289.704,-17.005,-1687.066"), out hl))
                LocalHotlap = hl;

            // 当前环：outer（默认）/ inner
            string lps = (Cfg.Str(Plugin.Loop, "outer") ?? "outer").Trim().ToLowerInvariant();
            LoopInner = lps.Contains("inner") || lps.Contains("内");
            Finished = false;

            // StartMode: ac（默认，含旧版 "auto" 兼容）/ manual
            // 2026-12-18：起点线钉死在 C1；LockStartLines=true 时忽略 AC 自动线和配置漂移。
            string sm = (Cfg.Str(Plugin.StartMode, "ac") ?? "ac").Trim().ToLowerInvariant();
            UseAcMode = LockStartLinesOn ? false : (sm != "manual");
            StartSet = false;
            AcStart = false;
            StartSource = "";
            if (!UseAcMode) LoadStartFromConfig();
            try { Records.LoopInner = LoopInner; Records.Load(); Sectors.ValidateOnLoad(); }
            catch (Exception e) { try { Plugin.L?.LogWarning("[c1ta] records init: " + e.GetBaseException().Message); } catch { } }
        }

        internal static void LoadStartFromConfig()
        {
            StartSet = false;
            AcStart = false;
            StartSource = "";

            if (LockStartLinesOn)
            {
                OuterStart = PinnedOuterStart;
                OuterFwd = PinnedOuterFwd;
                InnerStart = PinnedInnerStart;
                InnerFwd = PinnedInnerFwd;
                // 配置若被改过/漂了，直接校正回钉死的值
                try
                {
                    if (Plugin.StartPos != null && Cfg.Str(Plugin.StartPos, "") != Fmt.Vec3(PinnedOuterStart)) Plugin.StartPos.Value = Fmt.Vec3(PinnedOuterStart);
                    if (Plugin.StartForward != null && Cfg.Str(Plugin.StartForward, "") != Fmt.Vec3(PinnedOuterFwd)) Plugin.StartForward.Value = Fmt.Vec3(PinnedOuterFwd);
                    if (Plugin.InnerStartPos != null && Cfg.Str(Plugin.InnerStartPos, "") != Fmt.Vec3(PinnedInnerStart)) Plugin.InnerStartPos.Value = Fmt.Vec3(PinnedInnerStart);
                    if (Plugin.InnerStartForward != null && Cfg.Str(Plugin.InnerStartForward, "") != Fmt.Vec3(PinnedInnerFwd)) Plugin.InnerStartForward.Value = Fmt.Vec3(PinnedInnerFwd);
                    if (Plugin.StartMode != null && Cfg.Str(Plugin.StartMode, "") != "manual") Plugin.StartMode.Value = "manual";
                }
                catch { }
                if (LoopInner) { Start = InnerStart; Fwd = InnerFwd; }
                else { Start = OuterStart; Fwd = OuterFwd; }
                StartSet = true;
                StartSource = "manual";
                GateRadius = ManualGateRadius;
                GateHeight = ManualGateHeight;
                try { Plugin.L?.LogInfo("[c1ta] start lines PINNED: outer=" + Fmt.Vec3(OuterStart) + " inner=" + Fmt.Vec3(InnerStart) + " (LockStartLines=true; Insert/StartPos/StartMode ignored)"); } catch { }
                return;
            }

            Vector3 op, of;
            if (!ParseVec3(Cfg.Str(Plugin.StartPos, "122.373,786.283,-1180.201"), out op)) op = new Vector3(122.373f, 786.283f, -1180.201f);
            if (!ParseVec3(Cfg.Str(Plugin.StartForward, "0.992,0,-0.125"), out of) || of.sqrMagnitude < 0.0001f) of = new Vector3(0.992f, 0f, -0.125f);
            of.y = 0f;
            OuterStart = op;
            OuterFwd = of.normalized;

            Vector3 ip, iff;
            if (!ParseVec3(Cfg.Str(Plugin.InnerStartPos, "122.373,786.283,-1188.000"), out ip)) ip = new Vector3(122.373f, 786.283f, -1188.0f);
            if (!ParseVec3(Cfg.Str(Plugin.InnerStartForward, "-0.992,0,0.125"), out iff) || iff.sqrMagnitude < 0.0001f) iff = new Vector3(-0.992f, 0f, 0.125f);
            iff.y = 0f;
            InnerStart = ip;
            InnerFwd = iff.normalized;

            if (LoopInner) { Start = InnerStart; Fwd = InnerFwd; }
            else { Start = OuterStart; Fwd = OuterFwd; }
            StartSet = true;
            StartSource = "manual";
            GateRadius = ManualGateRadius;
            GateHeight = ManualGateHeight;
        }

        /// <summary>切内环/外环：换起跑线、换记录/分段文件（内环 records_inner.txt，外环 records.txt），清当前状态。</summary>
        internal static void SetLoop(bool inner)
        {
            LoopInner = inner;
            try { if (Plugin.Loop != null) Plugin.Loop.Value = inner ? "inner" : "outer"; } catch { }
            Start = inner ? InnerStart : OuterStart;
            Fwd = inner ? InnerFwd : OuterFwd;
            StartSet = true;
            AcStart = false;
            StartSource = "manual";
            UseAcMode = false;
            GateRadius = ManualGateRadius;
            GateHeight = ManualGateHeight;
            Timing = false;
            WaitStartCross = false;
            OutLap = false;
            Armed = false;
            Finished = false;
            Laps = 0;
            Last = -1f;
            LapStart = 0f;
            OutStart = 0f;
            Crossing.ResetPrev();
            try { Records.ReloadForLoop(inner); } catch { }
            try { Sectors.ClearLapMemory(); } catch { }
            try { Sectors.ValidateOnLoad(); } catch { }
            try { Plugin.L?.LogInfo("[c1ta] loop -> " + (inner ? "内环" : "外环") + " start=" + Fmt.Vec3(Start) + " fwd=" + Fmt.Vec3(Fwd)); } catch { }
        }

        internal static void ApplyCaptured(Vector3 p, Vector3 f)
        {
            if (LockStartLinesOn)
            {
                try { Plugin.L?.LogWarning("[c1ta] capture ignored: start lines are PINNED (LockStartLines=true)"); } catch { }
                Say("起点线已钉死在 C1（内环/外环固定），不再改动", "Start lines are locked in C1", 3f);
                return;
            }
            WaitStartCross = false;
            Finished = false;
            UseAcMode = false;
            AcStart = false;
            StartSource = "manual";
            Start = p;
            Fwd = f;
            StartSet = true;
            GateRadius = ManualGateRadius;
            GateHeight = ManualGateHeight;
            if (LoopInner)
            {
                InnerStart = p; InnerFwd = f;
                try { if (Plugin.InnerStartPos != null) Plugin.InnerStartPos.Value = Fmt.Vec3(p); } catch { }
                try { if (Plugin.InnerStartForward != null) Plugin.InnerStartForward.Value = Fmt.Vec3(f); } catch { }
            }
            else
            {
                OuterStart = p; OuterFwd = f;
                try { if (Plugin.StartPos != null) Plugin.StartPos.Value = Fmt.Vec3(p); } catch { }
                try { if (Plugin.StartForward != null) Plugin.StartForward.Value = Fmt.Vec3(f); } catch { }
            }
            try { if (Plugin.StartMode != null) Plugin.StartMode.Value = "manual"; } catch { }
            Crossing.ResetPrev();
            try { Sectors.OnStartChanged(p); } catch { }
        }

        /// <summary>ac 模式下地图根就绪：把 AC 本地起终点线换算成世界坐标覆盖起跑线。</summary>
        internal static void ApplyAcStart(Vector3 worldStart, Vector3 worldFwd)
        {
            if (LockStartLinesOn)
            {
                try { Plugin.L?.LogWarning("[c1ta] AC start ignored: start lines are PINNED (LockStartLines=true)"); } catch { }
                return;
            }
            WaitStartCross = false;
            Finished = false;
            Start = worldStart;
            Fwd = worldFwd;
            StartSet = true;
            UseAcMode = true;
            AcStart = true;
            StartSource = "ac";
            GateRadius = GateHalfWidth;
            GateHeight = ManualGateHeight;
            Crossing.ResetPrev();
            try { Sectors.OnStartChanged(worldStart); } catch { }
        }

        /// <summary>地图根丢失/未加载时的清理；保持 ac 模式等待地图重新加载。</summary>
        internal static void ClearAcStart()
        {
            if (AcStart) StartSet = false;
            AcStart = false;
            StartSource = "";
            GateRadius = ManualGateRadius;
            GateHeight = ManualGateHeight;
            Crossing.ResetPrev();
        }

        internal static void Say(string cn, string en, float sec = 3f)
        {
            MsgCn = cn ?? "";
            MsgEn = en ?? "";
            MsgUntil = Time.time + sec;
        }

        internal static void ToggleMode()
        {
            Mode = Mode == TaMode.Normal ? TaMode.Flying : TaMode.Normal;
            try { if (Plugin.Mode != null) Plugin.Mode.Value = Mode == TaMode.Flying ? "flying" : "normal"; } catch { }
            ResetSession();

            if (Mode == TaMode.Flying)
            {
                if (FlashStart)
                    Say("模式：飞行圈（闪大灯待发车 → 第一次穿过起终点线开始计时）",
                        "Mode: FLYING (flash to arm, first line crossing starts timing)", 4f);
                else
                    Say("模式：飞行圈（第一圈 OUT LAP 不计成绩，之后每圈计成绩）",
                        "Mode: FLYING (out lap first, then flying laps are scored)", 4f);
            }
            else
            {
                if (FlashStart)
                    Say("模式：普通圈（在起终点线闪大灯立即计时，之后每次穿线完圈）",
                        "Mode: NORMAL (flash at the line to start, each crossing completes a lap)", 4f);
                else
                    Say("模式：普通圈（每次穿过起跑线完成一圈并记录）",
                        "Mode: NORMAL (each line crossing completes a lap)", 4f);
            }
            Hud.BannerInfo("C1 TIME ATTACK", Mode == TaMode.Flying ? Loc.T("模式: 飞行圈", "Mode: FLYING") : Loc.T("模式: 普通圈", "Mode: NORMAL"));

            try { Plugin.L?.LogInfo("[c1ta] mode -> " + (Mode == TaMode.Flying ? "flying" : "normal")); } catch { }
        }

        internal static void ResetSession()
        {
            Timing = false;
            WaitStartCross = false;
            Finished = false;
            OutLap = false;
            Armed = false;
            Laps = 0;
            Last = -1f;
            Crossing.ResetPrev();
            try { Sectors.AbortLap(); } catch { }
        }

        internal static void CancelLap()
        {
            Timing = false;
            WaitStartCross = false;
            Finished = false;
            OutLap = false;
            Armed = false;
            Crossing.ResetPrev();
            try { Sectors.AbortLap(); } catch { }
        }

        internal static float BestForMode()
        {
            return Mode == TaMode.Flying ? BestFlying : BestNormal;
        }

        internal static string KeyName(KeyCode k)
        {
            try { return k.ToString(); } catch { return "?"; }
        }

        static TaMode ParseMode(string s)
        {
            string v = (s ?? "").Trim().ToLowerInvariant();
            if (v == "flying" || v == "fly" || v == "飞行圈") return TaMode.Flying;
            if (v.Length > 0 && v != "normal" && v != "普通" && v != "普通圈")
            {
                try { Plugin.L?.LogWarning("[c1ta] 未知 Mode=\"" + s + "\"，按 normal 处理"); } catch { }
            }
            return TaMode.Normal;
        }

        static KeyCode ParseKey(string s, KeyCode def)
        {
            string v = (s ?? "").Trim();
            if (v.Length == 0) return def;
            KeyCode k;
            if (Enum.TryParse<KeyCode>(v, true, out k) && k != KeyCode.None) return k;
            try { Plugin.L?.LogWarning("[c1ta] 无法解析按键 \"" + s + "\"，使用 " + def); } catch { }
            return def;
        }

        static bool ParseVec3(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string t = (s ?? "").Trim();
            if (t.Length == 0) return false;
            string[] parts = t.Split(',');
            if (parts.Length < 3) return false;
            float x, y, z;
            if (!float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return false;
            if (!float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return false;
            if (!float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z)) return false;
            v = new Vector3(x, y, z);
            return true;
        }
    }

    // ------------------------------------------------------------------ AC C1 固定起终点线（AC 原版 C1 外环数据 + 地图根变换）

    /// <summary>
    /// C1 地图导出时没有做坐标平移：NR C1Map 的 .bin 网格坐标范围就是 AC 世界坐标范围。
    /// Ronin.FukuokaRoam 插件把地图挂在名为 "RoninFukuokaRoam" 的地图根下，
    /// 运行时：世界坐标 = 地图根.position + 地图根.rotation * 网格坐标。
    ///
    /// 因此不再扫 collider（coll.bin 里的 AC_TIME_* 只是原点 8 顶点占位盒，位置是假的），
    /// 直接用 AC 原版 C1 外环（c1_out.kn5）的起终点线数据：
    ///   StartLocal        = AC_TIME_0 门中心（网格坐标 = AC 世界坐标 - AC_PIT_0）默认 (126.35,-17.15,-1152.07)
    ///   StartLocalForward = 起点附近行车切线（AC ideal_line.ai，网格坐标，水平）默认 (-1.0,0,-0.0053)
    /// 每帧（或节流）找地图根；找到后换算：
    ///   startWorld   = root.position + root.rotation * StartLocal
    ///   forwardWorld = horizontalNormalize(root.rotation * StartLocalForward)
    /// 地图根丢失/未加载时清空起跑线并等待（HUD 显示“地图未加载/等待 RoninFukuokaRoam”）；
    /// 地图根 position/rotation 变化（地图重建）时自动重算。
    /// </summary>
    internal static class AcLine
    {
        const string DefaultRootName = "RoninFukuokaRoam";

        // 可在配置里改（默认 RoninFukuokaRoam），方便地图根命名变化时不用重编译
        static string RootName
        {
            get { return Cfg.Str(Plugin.MapRootName, DefaultRootName); }
        }

        static GameObject _root;
        static Vector3 _rootPos;
        static Quaternion _rootRot = Quaternion.identity;
        static bool _active;
        static float _nextLookup;
        static bool _loggedFound;
        static float _errT;

        internal static bool Active { get { return _active; } }

        static string _folderCache;
        static float _folderNext;
        static bool _buildCache;
        static float _buildNext;

        static Type FindMenuApiType()
        {
            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = null;
                    try { t = asm.GetType("Ronin.FukuokaRoam.MenuApi", false); } catch { }
                    if (t != null) return t;
                }
            }
            catch { }
            return null;
        }

        /// <summary>FukuokaRoam 是否正在建图（MenuApi.Building）。建图中不显示 HUD、也不自动传车。</summary>
        internal static bool IsMapBuilding()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _buildNext) return _buildCache;
                _buildNext = now + 0.2f;
                bool b = false;
                Type t = FindMenuApiType();
                if (t != null)
                {
                    PropertyInfo pi = t.GetProperty("Building", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (pi != null)
                    {
                        object v = pi.GetValue(null, null);
                        if (v is bool) b = (bool)v;
                    }
                }
                _buildCache = b;
                return b;
            }
            catch { _buildCache = false; return false; }
        }

        static Type _menuUiType;
        static PropertyInfo _menuOpenProp;
        static bool _menuOpenCache;
        static float _menuOpenNext;

        /// <summary>
        /// Ronin Menu UI（F3 地图菜单）当前是否打开（反射读 Ronin.MenuUI.Menu.IsOpen，找不到就按关闭处理）。
        /// 菜单开着时不要自动传车/自动回起点：地图加载过程中留在菜单里会把车放到尚未有碰撞的起点并持续下坠；
        /// 等菜单关闭后再执行自动放置。Menu UI 选图后也会自动关菜单（SwitchMap）。
        /// </summary>
        internal static bool IsMenuOpen()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _menuOpenNext) return _menuOpenCache;
                _menuOpenNext = now + 0.1f;
                if (_menuOpenProp == null)
                {
                    if (_menuUiType == null)
                    {
                        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                        {
                            try
                            {
                                if (!asm.GetName().Name.Equals("Ronin.MenuUI", StringComparison.OrdinalIgnoreCase)) continue;
                                _menuUiType = asm.GetType("Ronin.MenuUI.Menu", false);
                                if (_menuUiType != null) break;
                            }
                            catch { }
                        }
                    }
                    if (_menuUiType != null)
                        _menuOpenProp = _menuUiType.GetProperty("IsOpen", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                }
                if (_menuOpenProp != null)
                    _menuOpenCache = Convert.ToBoolean(_menuOpenProp.GetValue(null, null));
            }
            catch { }
            return _menuOpenCache;
        }

        /// <summary>当前加载的是哪张地图（读 Ronin.FukuokaRoam MenuApi.CurrentFolder）；读不到返回 null。</summary>
        internal static string CurrentMapFolder()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _folderNext) return _folderCache;
                _folderNext = now + 0.5f;
                Type t = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { t = asm.GetType("Ronin.FukuokaRoam.MenuApi", false); } catch { }
                    if (t != null) break;
                }
                if (t == null) { _folderCache = null; return null; }
                object v = null;
                // Real FukuokaRoam exposes `public static string CurrentFolder { get; }`.
                // Type.GetMethod("CurrentFolder") does NOT return a property getter -> it used to stay null,
                // making IsC1Map() fall back to true on Fukuoka/Kobe/Prologue (C1TA ran everywhere).
                PropertyInfo pi = t.GetProperty("CurrentFolder", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (pi != null && pi.CanRead)
                {
                    v = pi.GetValue(null, null);
                }
                else
                {
                    MethodInfo mi = t.GetMethod("CurrentFolder", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (mi != null) v = mi.Invoke(null, null);
                }
                _folderCache = v != null ? Convert.ToString(v) : null;
                return _folderCache;
            }
            catch { _folderCache = null; return null; }
        }

        /// <summary>当前地图是否 C1（只有 C1 才允许 AC 起跑线/传送）。</summary>
        internal static bool IsC1Map()
        {
            // PrologueMap（AZX 的东京 C1 扩展，F12）不经过 FukuokaRoam 的 MapFolder：切过去后
            // MapFolder 仍是 C1Map，C1TA 会误以为还在 C1，显示 TA 并把车传到 C1 起跑线。
            // 检测 PrologueMap 自己的世界根对象；存在则明确不是 C1Map。
            if (IsPrologueMapActive()) return false;
            string f = CurrentMapFolder();
            if (string.IsNullOrEmpty(f) || f == "?") return false;   // 无法判断时不要启用 C1TA（避免在福冈/阪神误触发）
            return f.IndexOf("C1", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool _prologueCache;
        static float _prologueNext;
        static bool _prologueWasLogged;

        /// <summary>PrologueMap 是否正在显示（GameObject 名字来自 PrologueMapCore.dll 字符串）。</summary>
        internal static bool IsPrologueMapActive()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _prologueNext) return _prologueCache;
                _prologueNext = now + 0.2f;
                bool a = false;
                try
                {
                    a = GameObject.Find("PrologueMap_WorldRoot") != null
                        || GameObject.Find("Prologue_C1_Root") != null
                        || GameObject.Find("Prologue_GarageInt_Root") != null;
                }
                catch { }
                _prologueCache = a;
                if (a != _prologueWasLogged)
                {
                    _prologueWasLogged = a;
                    try { Plugin.L?.LogInfo("[c1ta] PrologueMap active=" + a + " -> C1TA " + (a ? "disabled" : "may run")); } catch { }
                }
                return a;
            }
            catch { return false; }
        }

        static bool _c1NowCache;
        static float _c1NowNext;

        /// <summary>
        /// 现在是否真的在 C1 里开车（C1Map + RoninFukuokaRoam 根已加载 + 不在车库/主菜单）。
        /// 仅用于 C1TA HUD/标记/计时的显示开关：车库或别的地图里完全隐藏。
        /// </summary>
        internal static bool IsC1Now()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _c1NowNext) return _c1NowCache;
                _c1NowNext = now + 0.25f;
                bool ok = false;
                if (IsC1Map())
                {
                    GameObject root = null;
                    try { root = GameObject.Find(Cfg.Str(Plugin.MapRootName, "RoninFukuokaRoam")); } catch { }
                    if (root != null && root.activeInHierarchy)
                    {
                        string sc = "";
                        try { sc = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
                        bool inGarage = sc.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool inMenu = sc.IndexOf("MainMenu", StringComparison.OrdinalIgnoreCase) >= 0;
                        ok = !inGarage && !inMenu && sc.Length > 0 && !IsMapBuilding();
                    }
                }
                _c1NowCache = ok;
                return ok;
            }
            catch { _c1NowCache = false; return false; }
        }

        // ===== v1.9.7：通知 FukuokaRoam 忽略 C1TA 的传送 =====
        // Fukuoka 的“浮动原点(水平)”会把 >300m 的水平跳跃当成飘移，把整张地图根搬到车边
        // → 地图局部坐标全变，固定世界坐标的起点/闸门就会跟着车跑（用户看到的“起点跟随车”）。
        // 每次 C1TA 传送后：设 _ignoreJumpUntil、直接改 _prevPos=落点、_lastSafe=落点、_rescueCd、并刷新碰撞裁剪。
        static Type _roamType;
        static FieldInfo _rfPrev, _rfIgnore, _rfLastSafe, _rfRescueCd, _rfCullNext, _rfAirTime, _rfAnchorPos, _rfAnchorSet;
        static MethodInfo _rmCull;
        static bool _roamResolved;
        static bool _roamFieldsReady;
        static float _rootWarnNext;

        static void ResolveRoamReflection()
        {
            if (_roamResolved) return;
            _roamResolved = true;
            try
            {
                const BindingFlags BF = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type tt = null;
                    try { tt = asm.GetType("Ronin.FukuokaRoam.Roam", false); } catch { }
                    if (tt != null) { _roamType = tt; break; }
                }
                if (_roamType == null)
                {
                    // 兜底：按字段名在所有已加载类型里找（命名空间变了也能找到）
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type[] ts = null;
                        try { ts = asm.GetTypes(); } catch (ReflectionTypeLoadException re) { ts = re.Types; } catch { }
                        if (ts == null) continue;
                        foreach (Type tt in ts)
                        {
                            try
                            {
                                if (tt != null && tt.GetField("_ignoreJumpUntil", BF) != null && tt.GetField("_prevPos", BF) != null)
                                { _roamType = tt; break; }
                            }
                            catch { }
                        }
                        if (_roamType != null) break;
                    }
                }
                if (_roamType == null)
                {
                    try { Plugin.L?.LogWarning("[c1ta] fukuoka teleport-notify: Roam type not found (root shift protection unavailable)"); } catch { }
                    return;
                }
                _rfPrev = _roamType.GetField("_prevPos", BF);
                _rfIgnore = _roamType.GetField("_ignoreJumpUntil", BF);
                _rfLastSafe = _roamType.GetField("_lastSafe", BF);
                _rfRescueCd = _roamType.GetField("_rescueCd", BF);
                _rfCullNext = _roamType.GetField("_cullNext", BF);
                _rfAirTime = _roamType.GetField("_airTime", BF);
                _rfAnchorPos = _roamType.GetField("_anchorPos", BF);
                _rfAnchorSet = _roamType.GetField("_anchorSet", BF);
                _rmCull = _roamType.GetMethod("CullTick", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                _roamFieldsReady = _rfPrev != null && _rfIgnore != null;
                if (!_roamFieldsReady)
                {
                    try { Plugin.L?.LogWarning("[c1ta] fukuoka teleport-notify: Roam fields not found on " + _roamType.FullName); } catch { }
                }
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[c1ta] fukuoka teleport-notify resolve failed: " + e.GetBaseException().Message); } catch { }
            }
        }

        // ===== v1.9.8：地图根看门狗 =====
        // Fukuoka 自己的“回地图起点/回安全点/F5”或任何 >300m 传送不会通知 C1TA；
        // 它会把整张地图根搬走（浮动原点(水平)），固定世界坐标的起点/闸门就“跟车”了。
        // 这里在 C1 里记录初始根位置，每帧发现根移动就立刻搬回并修正 Fukuoka 的安全点/锚点。
        static Vector3 _wdRoot;
        static bool _wdSet;

        internal static void WatchRoot(RCC_CarControllerV3 car)
        {
            try
            {
                Transform root = null;
                try { GameObject go = GameObject.Find(Cfg.Str(Plugin.MapRootName, "RoninFukuokaRoam")); if (go != null) root = go.transform; } catch { }
                if (root == null || car == null || !IsC1Now()) { _wdSet = false; return; }
                Vector3 cur = root.position;
                if (!_wdSet)
                {
                    _wdSet = true;
                    _wdRoot = cur;
                    try { Plugin.L?.LogInfo("[c1ta] root watchdog anchor=" + Fmt.Vec3(cur)); } catch { }
                    return;
                }
                Vector3 d = cur - _wdRoot;
                if (d.sqrMagnitude > 0.0025f)
                {
                    try { root.position = _wdRoot; } catch { }
                    Vector3 cp = Vector3.zero;
                    try { cp = car.transform.position; } catch { }
                    ResolveRoamReflection();
                    try
                    {
                        if (_rfLastSafe != null) { Vector3 ls = (Vector3)_rfLastSafe.GetValue(null); _rfLastSafe.SetValue(null, ls - d); }
                        if (_rfAnchorPos != null) { Vector3 ap = (Vector3)_rfAnchorPos.GetValue(null); _rfAnchorPos.SetValue(null, ap - d); }
                        if (_rfIgnore != null) _rfIgnore.SetValue(null, Time.unscaledTime + 4f);
                        if (_rfPrev != null) _rfPrev.SetValue(null, cp);
                    }
                    catch { }
                    try { Plugin.L?.LogWarning("[c1ta] root watchdog: Fukuoka moved map root by " + Fmt.Vec3(d) + " (" + Fmt.Vec3(cur) + " -> " + Fmt.Vec3(_wdRoot) + ") -> RESTORED; car=" + Fmt.Vec3(cp)); } catch { }
                    try { NotifyFukuokaTeleport(cp); } catch { }
                }
            }
            catch { }
        }
        /// <summary>每次 C1TA 传送到位后调用：让 Fukuoka 把这次跳跃当“自己人”，不搬地图根、不误救援。</summary>
        internal static void NotifyFukuokaTeleport(Vector3 pos)
        {
            try
            {
                ResolveRoamReflection();
                if (!_roamFieldsReady) return;
                float now = Time.unscaledTime;
                if (_rfIgnore != null) _rfIgnore.SetValue(null, now + 4f);
                if (_rfPrev != null) _rfPrev.SetValue(null, pos);
                if (_rfLastSafe != null) _rfLastSafe.SetValue(null, pos + new Vector3(0f, 1.5f, 0f));
                if (_rfRescueCd != null) _rfRescueCd.SetValue(null, now + 3f);
                if (_rfAirTime != null) _rfAirTime.SetValue(null, 0f);
                if (_rfCullNext != null) _rfCullNext.SetValue(null, 0f);
                if (_rmCull != null) { try { _rmCull.Invoke(null, null); } catch { } }
                Vector3 rp = Vector3.zero;
                try { GameObject r = GameObject.Find(Cfg.Str(Plugin.MapRootName, "RoninFukuokaRoam")); if (r != null) rp = r.transform.position; } catch { }
                try { Plugin.L?.LogInfo("[c1ta] fukuoka teleport-notify: onTeleport set prevPos/lastSafe=" + Fmt.Vec3(pos) + " ignoreJump=4s cull=now; mapRoot=" + Fmt.Vec3(rp)); } catch { }
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[c1ta] fukuoka teleport-notify failed: " + e.GetBaseException().Message); } catch { }
            }
        }

        /// <summary>每帧调用（仅 ac 模式且检测到玩家车时）。</summary>
        internal static void Tick()
        {
            try
            {
                bool alive = false;
                try { alive = _root != null && _root.gameObject != null; } catch { }

                if (alive)
                {
                    if (!IsC1Map())
                    {
                        if (_active)
                        {
                            _active = false;
                            State.ClearAcStart();
                            State.CancelLap();
                            try { Plugin.L?.LogInfo("[c1ta] 当前地图不是 C1（" + CurrentMapFolder() + "），AC 起跑线/计时暂停"); } catch { }
                        }
                        return;
                    }
                    bool hierActive = false;
                    try { hierActive = _root.activeInHierarchy; } catch { }
                    if (hierActive)
                    {
                        Transform t = _root.transform;
                        Vector3 p = t.position;
                        Quaternion r = t.rotation;
                        if (!_active || p != _rootPos || r != _rootRot)
                        {
                            _rootPos = p;
                            _rootRot = r;
                            bool wasActive = _active;
                            Recompute(!wasActive);
                            if (wasActive && (State.Timing || State.OutLap || State.Armed))
                            {
                                State.CancelLap();
                                State.Say("地图重建，起跑线已更新，当前圈已取消",
                                    "Map rebuilt - start line updated, current lap cancelled", 3f);
                                try { Plugin.L?.LogInfo("[c1ta] map root transform changed -> AC line recomputed, current lap cancelled"); } catch { }
                            }
                        }
                        return;
                    }
                }

                // 地图根不存在 / 未激活：清理并等待
                if (_active)
                {
                    _active = false;
                    State.ClearAcStart();
                    State.CancelLap();
                    try
                    {
                        Plugin.L?.LogInfo("[c1ta] 地图根 " + RootName + " 丢失/卸载，起跑线暂停，等待地图重新加载…");
                    }
                    catch { }
                }

                float now = Time.unscaledTime;
                if (now < _nextLookup) return;
                _nextLookup = now + Mathf.Max(0.25f, Cfg.Float(Plugin.AutoRescanSec, 1f));

                GameObject root = null;
                try { root = GameObject.Find(RootName); } catch { }
                if (root == null || root.gameObject == null) return;

                _root = root;
                Transform rootT = null;
                try { rootT = root.transform; } catch { }
                if (rootT == null) return;
                _rootPos = rootT.position;
                _rootRot = rootT.rotation;
                Recompute(true);
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _errT)
                {
                    _errT = Time.unscaledTime + 10f;
                    try { Plugin.L?.LogWarning("[c1ta] ac line: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        /// <summary>用当前地图根重新计算起跑线世界坐标（游戏 FloatingOrigin 平移后世界坐标会变）。</summary>
        internal static void Refresh()
        {
            try { if (_root != null) Recompute(false); } catch { }
        }

        /// <summary>手动取点后停用 ac 固定线（直到重启游戏/改回 StartMode=ac）。</summary>
        internal static void Deactivate()
        {
            _active = false;
            _root = null;
            _nextLookup = 0f;
        }

        static void Recompute(bool firstDiscovery)
        {
            Transform t = _root.transform;
            Vector3 startWorld = t.position + t.rotation * State.LocalStart;
            Vector3 fwdWorld = t.rotation * State.LocalFwd;
            fwdWorld.y = 0f;
            if (fwdWorld.sqrMagnitude < 0.0001f) fwdWorld = Vector3.forward;
            fwdWorld = fwdWorld.normalized;

            State.ApplyAcStart(startWorld, fwdWorld);
            try { State.HotlapWorld = t.position + t.rotation * State.LocalHotlap; } catch { }
            try { State.RootRot = t.rotation; } catch { }
            _active = true;

            bool dbg = Plugin.DebugLog != null && Plugin.DebugLog.Value;
            if (firstDiscovery || !_loggedFound || dbg)
            {
                _loggedFound = true;
                try
                {
                    string scale = "?";
                    try { scale = Fmt.Vec3(t.lossyScale); } catch { }
                    string rot = "?";
                    try { rot = Fmt.Vec3(t.eulerAngles); } catch { }
                    Plugin.L?.LogInfo("[c1ta] AC line ready (map root " + RootName + "):"
                        + " root.pos=" + Fmt.Vec3(t.position)
                        + " root.euler=" + rot
                        + " root.scale=" + scale
                        + " startLocal=" + Fmt.Vec3(State.LocalStart)
                        + " startWorld=" + Fmt.Vec3(startWorld)
                        + " forwardWorld=" + Fmt.Vec3(fwdWorld)
                        + " gateHalfWidth=" + State.GateHalfWidth.ToString("F1", CultureInfo.InvariantCulture) + "m"
                        + " | 若 root=(0,800,0) 预期 startWorld≈(126.35,785.38,-1188.00)");
                }
                catch { }
                State.Say("起跑线: AC C1 环状线（自动）", "Start line: AC C1 Outer Loop (auto)", 5f);
            }
        }
    }

    // ------------------------------------------------------------------ 圈速历史文件（BepInEx\C1TA\laps.txt）

    /// <summary>
    /// 每次过线追加一行：`2026-12-13 23:44:38 | C1 | normal | LAP 3 | 04:13.864 | BEST`
    /// label：START（会话第一次穿线，无圈时）/ IGNORED（&lt;MinLapSec）/ OUT LAP / LAP n
    /// </summary>
    internal static class History
    {
        static string _path;
        static bool _loggedPath;
        static float _warnT;

        internal static string Path
        {
            get
            {
                if (_path != null) return _path;
                string root = null;
                try { root = BepInEx.Paths.BepInExRootPath; } catch { }
                if (string.IsNullOrEmpty(root))
                {
                    try { root = System.IO.Path.Combine(Application.dataPath, "..", "BepInEx"); } catch { }
                }
                if (string.IsNullOrEmpty(root)) root = "BepInEx";
                try { _path = System.IO.Path.Combine(root, "C1TA", "laps.txt"); }
                catch { _path = "BepInEx\\C1TA\\laps.txt"; }
                return _path;
            }
        }

        internal static void Append(string mode, string label, float sec, bool best)
        {
            if (!Cfg.Bool(Plugin.HistoryFile, true)) return;
            try
            {
                string path = Path;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);

                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " | C1 | " + mode + " | " + label + " | " + Fmt.Sec(sec)
                    + " | " + (best ? "BEST" : "");
                System.IO.File.AppendAllText(path, line + Environment.NewLine);

                if (!_loggedPath)
                {
                    _loggedPath = true;
                    try { Plugin.L?.LogInfo("[c1ta] lap history -> " + path); } catch { }
                }
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _warnT)
                {
                    _warnT = Time.unscaledTime + 30f;
                    try { Plugin.L?.LogWarning("[c1ta] history append failed: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        internal static void AppendLap(string mode, string label, float sec, bool best, CarIdentity car, float[] sectors, bool nosUsed)
        {
            if (!Cfg.Bool(Plugin.HistoryFile, true)) return;
            try
            {
                string path = Path;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);

                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + " | C1 | " + (State.LoopInner ? "inner" : "outer") + " | " + mode + " | " + label + " | " + Fmt.Sec(sec)
                    + " | " + (best ? "BEST" : "");
                if (car != null)
                {
                    line += " | car=" + CarIdentity.Safe(car.Name)
                        + " | key=" + car.Key
                        + " | " + car.Kind
                        + " | hp=" + car.Hp
                        + " | weight=" + car.Weight + "kg"
                        + " | " + car.Drive + " | " + car.Engine
                        + " | nos=" + (nosUsed ? "used" : (car.HasNos ? "equipped-unused" : "none"));
                }
                if (sectors != null && sectors.Length >= 4)
                {
                    line += " | sectors=" + Fmt.Sec(sectors[0] > 0f ? sectors[0] : -1f)
                        + "," + Fmt.Sec(sectors[1] > 0f ? sectors[1] : -1f)
                        + "," + Fmt.Sec(sectors[2] > 0f ? sectors[2] : -1f)
                        + "," + Fmt.Sec(sectors[3] > 0f ? sectors[3] : -1f);
                }
                System.IO.File.AppendAllText(path, line + Environment.NewLine);

                if (!_loggedPath)
                {
                    _loggedPath = true;
                    try { Plugin.L?.LogInfo("[c1ta] lap history -> " + path); } catch { }
                }
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _warnT)
                {
                    _warnT = Time.unscaledTime + 30f;
                    try { Plugin.L?.LogWarning("[c1ta] history append failed: " + e.GetBaseException().Message); } catch { }
                }
            }
        }
    }

    // ------------------------------------------------------------------ 手机消息（每圈成绩发到游戏手机）

    /// <summary>
    /// 每完成一圈向游戏手机的消息列表插入一条短信：
    ///   sender = "C1 TIME ATTACK"，body = "LAP 3 · 04:13.864（BEST）"
    ///
    /// 用的是游戏原生 public static API：
    ///   PlanetJem.Phone.PhoneController.SendText(string text, string sender, bool notify, PlanetJem.Phone.PhoneTextType type)
    /// SendText 内部创建 PhoneText(sender, body, type) → AddText 到手机消息列表（texts_）；
    /// notify=true 时再触发手机图标/Toast 通知（受游戏自身 IsNotificationBlocked 等 UI 状态影响）。
    /// 不需要 Harmony patch，也不会和 AZX/其它插件抢 native 函数。
    ///
    /// 失败（手机控制器未就绪/被游戏逻辑拦截）时：告警并回退——圈时仍会走原生 StatusBanner + laps.txt。
    /// </summary>
    internal static class PhoneNotify
    {
        static float _warnT;
        static bool _loggedOk;
        static bool _loggedFail;

        internal static void SendLapResult(int lap, float sec, bool best, bool flying, CarIdentity ci, float carBest, bool nosUsed)
        {
            if (!Cfg.Bool(Plugin.PhoneMessage, true)) return;
            try
            {
                string sender = "C1 TIME ATTACK";
                bool en = Loc.IsEn;
                string body = "LAP " + lap + " · " + Fmt.Sec(sec) + (best ? (en ? " (NEW CAR BEST)" : "（刷新本车最佳）") : "");
                if (ci != null)
                {
                    if (!best && carBest > 0f) body += (en ? " · car best " : " · 本车最佳 ") + Fmt.Sec(carBest);
                    else if (best) body += (en ? " · car best " : " · 本车最佳 ") + Fmt.Sec(carBest > 0f ? carBest : sec);
                    body += " · " + ci.Hp + " HP";
                    body += " · " + (en
                        ? (!ci.HasNos ? "NOS: not installed" : (nosUsed ? "NOS: used" : "NOS: unused"))
                        : (!ci.HasNos ? "氮气 未装备" : (nosUsed ? "氮气 已使用" : "氮气 未使用")));
                }
                bool dbg = Plugin.DebugLog != null && Plugin.DebugLog.Value;
                int before = dbg ? CountTexts() : -1;
                PlanetJem.Phone.PhoneController.SendText(body, sender, true, PlanetJem.Phone.PhoneTextType.Generic);

                if (!_loggedOk)
                {
                    _loggedOk = true;
                    try { Plugin.L?.LogInfo("[c1ta] phone message API = PhoneController.SendText(...) 可用；例: " + sender + " / " + body); } catch { }
                }
                if (dbg)
                {
                    int after = CountTexts();
                    try
                    {
                        Plugin.L.LogInfo("[c1ta] phone texts_ before=" + before + " after=" + after
                            + (after > before ? " (inserted)" : " (未增加，可能手机未就绪/被拦截)"));
                    }
                    catch { }
                }
            }
            catch (Exception e)
            {
                if (!_loggedFail)
                {
                    _loggedFail = true;
                    try { Plugin.L?.LogWarning("[c1ta] 手机消息发送失败（已回退原生横幅+laps.txt）: " + e.GetBaseException().Message); } catch { }
                }
                else if (Time.unscaledTime >= _warnT)
                {
                    _warnT = Time.unscaledTime + 60f;
                    try { Plugin.L?.LogWarning("[c1ta] 手机消息仍未发出: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        /// <summary>闪灯起跑时发一条：当前车型最佳记录 + 马力 + 氮气状态。</summary>
        internal static void SendStartInfo(CarIdentity ci, float carBest, bool flying)
        {
            if (!Cfg.Bool(Plugin.PhoneMessage, true)) return;
            if (ci == null) return;
            try
            {
                string sender = "C1 TIME ATTACK";
                bool en = Loc.IsEn;
                string bestTxt = carBest > 0f ? Fmt.Sec(carBest) : (en ? "none" : "暂无");
                string nos = en ? (!ci.HasNos ? "NOS: not installed" : "NOS: unused") : (!ci.HasNos ? "氮气 未装备" : "氮气 未使用");
                string body = (en ? "Car best " : "当前车型最佳 ") + bestTxt + " · " + ci.Hp + " HP · " + nos
                    + " · " + (en ? (flying ? "FLYING — ready to start" : "NORMAL — ready to start") : (flying ? "飞行圈起跑准备" : "普通圈起跑准备"));
                PlanetJem.Phone.PhoneController.SendText(body, sender, true, PlanetJem.Phone.PhoneTextType.Generic);
                bool dbg = Plugin.DebugLog != null && Plugin.DebugLog.Value;
                if (dbg)
                {
                    try { Plugin.L.LogInfo("[c1ta] phone start info: " + body); } catch { }
                }
            }
            catch { }
        }

        internal static void SendOffTrack(float elapsed)
        {
            if (!Cfg.Bool(Plugin.PhoneMessage, true)) return;
            try
            {
                bool en = Loc.IsEn;
                string body = en ? "OFF TRACK · timing ended (lap not counted)" : "冲出赛道 · 计时结束（未记圈）";
                if (elapsed > 0f) body += (en ? " · this run " : " · 本次 ") + Fmt.Sec(elapsed);
                body += en ? " · back to the start line, flash L to retry" : " · 回到起跑线重新闪灯";
                PlanetJem.Phone.PhoneController.SendText(body, "C1 TIME ATTACK", true, PlanetJem.Phone.PhoneTextType.Generic);
            }
            catch { }
        }

        /// <summary>调试用：手机消息列表条数（PhoneController.instance_.texts_）。</summary>
        static int CountTexts()
        {
            try
            {
                PlanetJem.Phone.PhoneController phone = PlanetJem.Phone.PhoneController.instance_;
                if (phone == null) return -1;
                var texts = phone.texts_;
                if (texts == null) return -1;
                return texts.Count;
            }
            catch { return -999; }
        }
    }

    // ------------------------------------------------------------------ 起终点线世界标记（mapIcon / 光柱兜底）

    /// <summary>
    /// 在 startWorld + (0,1,0) 生成一个挂 mapIcon 的 GameObject：
    ///   mapIconType = mapIcon.MapIconType.TIME_TRIAL，mapIcon_name = "C1 TA 起终点"
    /// 然后调用 refreshMapIcons()，并让场景里所有 MinimapPoiDisplay.BuildIcons() 重建图标。
    /// mapIcon 不可用（TryGetMinimapSprite=false / 创建异常）时回退为世界里的低调光柱（URP Unlit）。
    /// 地图卸载/重建时由 Logic 每帧 Sync(StartSet) 销毁/重建。
    /// </summary>
    internal static class StartMarker
    {
        static string MarkerName { get { return Loc.T("C1 TA 起终点", "C1 TA START/FINISH"); } }

        static GameObject _go;
        static mapIcon _icon;
        static GameObject _pillar;
        static GameObject _line;
        static Vector3 _lastPos;
        static bool _hasPos;
        static float _nextTry;
        static float _warnT;
        static bool _loggedCreate;
        static bool _loggedFallback;
        static bool _pillarMode;

        internal static void Sync(bool active, Vector3 worldStart)
        {
            try
            {
                if (!Cfg.Bool(Plugin.StartMarker, true) || !active)
                {
                    Clear();
                    return;
                }

                Vector3 pos = worldStart + new Vector3(0f, 1f, 0f);

                bool alive = false;
                try { alive = _go != null && _go.gameObject != null; } catch { }
                if (alive)
                {
                    if (!_hasPos || (pos - _lastPos).sqrMagnitude > 0.25f)
                    {
                        _hasPos = true;
                        _lastPos = pos;
                        try { _go.transform.position = pos; } catch { }
                        if (_pillar != null && _pillar.gameObject != null)
                            try { _pillar.transform.position = pos + new Vector3(0f, 4f, 0f); } catch { }
                        MoveGroundBar(pos);
                    }
                    return;
                }

                // mapIcon 不可用、已回退光柱：保持光柱，不反复重建 mapIcon
                bool pillarAlive = false;
                try { pillarAlive = _pillar != null && _pillar.gameObject != null; } catch { }
                if (_pillarMode && pillarAlive)
                {
                    if (!_hasPos || (pos - _lastPos).sqrMagnitude > 0.25f)
                    {
                        _hasPos = true;
                        _lastPos = pos;
                        try { _pillar.transform.position = pos + new Vector3(0f, 4f, 0f); } catch { }
                        MoveGroundBar(pos);
                    }
                    return;
                }

                if (Time.unscaledTime < _nextTry) return;
                _nextTry = Time.unscaledTime + 1f;
                Create(pos);
            }
            catch (Exception e) { Warn("marker sync: " + e.GetBaseException().Message); }
        }

        internal static void Clear()
        {
            try
            {
                if (_go != null && _go.gameObject != null) UnityEngine.Object.Destroy(_go);
            }
            catch { }
            try
            {
                if (_pillar != null && _pillar.gameObject != null) UnityEngine.Object.Destroy(_pillar);
            }
            catch { }
            try
            {
                if (_line != null && _line.gameObject != null) UnityEngine.Object.Destroy(_line);
            }
            catch { }
            _go = null;
            _icon = null;
            _pillar = null;
            _line = null;
            _hasPos = false;
            _pillarMode = false;
        }

        static void Create(Vector3 pos)
        {
            bool iconOk = false;
            try
            {
                GameObject go = new GameObject("RoninC1TA_StartMarker");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.transform.position = pos;
                go.SetActive(false); // 先写字段，再激活以触发 mapIcon.Awake
                mapIcon icon = go.AddComponent<mapIcon>();
                icon.mapIconType = mapIcon.MapIconType.TIME_TRIAL;
                try { icon.mapIcon_name = MarkerName; } catch { }
                go.SetActive(true);

                _go = go;
                _icon = icon;
                _hasPos = true;
                _lastPos = pos;

                try { icon.refreshMapIcons(); } catch (Exception e) { Warn("refreshMapIcons: " + e.GetBaseException().Message); }
                RefreshMinimapDisplays();

                try
                {
                    Sprite sp;
                    iconOk = icon.TryGetMinimapSprite(out sp) && sp != null;
                }
                catch (Exception e)
                {
                    iconOk = false;
                    Warn("TryGetMinimapSprite: " + e.GetBaseException().Message);
                }
            }
            catch (Exception e)
            {
                Warn("mapIcon create: " + e.GetBaseException().Message);
                iconOk = false;
            }

            if (!iconOk)
            {
                // mapIcon 不可用：销毁图标对象，改用低调光柱
                try
                {
                    if (_go != null && _go.gameObject != null) UnityEngine.Object.Destroy(_go);
                }
                catch { }
                _go = null;
                _icon = null;
                _pillarMode = true;
                CreatePillar(pos);
                if (!_loggedFallback)
                {
                    _loggedFallback = true;
                    Warn("[c1ta] mapIcon(TIME_TRIAL) 不可用，改用世界光柱标记");
                }
                return;
            }

            _pillarMode = false;
            bool miniOk = TryFindOurMinimapMarker();
            if (!miniOk)
            {
                // mapIcon 未进入小地图标记列表（有些 type 只在大地图显示）：额外放一个低调世界光柱
                _pillarMode = true;
                CreatePillar(pos);
                if (!_loggedFallback)
                {
                    _loggedFallback = true;
                    try { Plugin.L?.LogWarning("[c1ta] mapIcon 未检测到小地图标记（可能仅大地图显示），追加世界光柱作为世界内标记"); } catch { }
                }
            }

            if (!_loggedCreate)
            {
                _loggedCreate = true;
                try
                {
                    Plugin.L?.LogInfo("[c1ta] start marker created (mapIcon TIME_TRIAL) at " + Fmt.Vec3(pos)
                        + " minimapMarker=" + miniOk);
                }
                catch { }
            }
        }

        static void MoveGroundBar(Vector3 pillarPos)
        {
            try
            {
                if (_line == null || _line.gameObject == null) return;
                Vector3 fwd = State.Fwd; fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                fwd.Normalize();
                _line.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                _line.transform.position = new Vector3(pillarPos.x, pillarPos.y - 1.80f, pillarPos.z);
            }
            catch { }
        }

        static void CreateGroundBar(Vector3 pos)
        {
            if (_line != null && _line.gameObject != null) return;
            try
            {
                GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bar.name = "RoninC1TA_StartBar";
                UnityEngine.Object.DontDestroyOnLoad(bar);
                bar.transform.localScale = new Vector3(8.6f, 0.06f, 0.38f);
                Collider col = bar.GetComponent<Collider>();
                if (col != null) UnityEngine.Object.Destroy(col);
                Renderer r = bar.GetComponent<Renderer>();
                Shader sh = null;
                try { sh = Shader.Find("Universal Render Pipeline/Unlit"); } catch { }
                if (r != null && sh != null)
                {
                    Material m = new Material(sh);
                    try { m.SetColor("_BaseColor", new Color(0.12f, 0.95f, 1f, 1f)); } catch { }
                    r.material = m;
                }
                _line = bar;
                MoveGroundBar(pos);
                try { Plugin.L?.LogInfo("[c1ta] start ground bar created at " + Fmt.Vec3(new Vector3(pos.x, pos.y - 1.8f, pos.z))); } catch { }
            }
            catch (Exception e) { Warn("start bar: " + e.GetBaseException().Message); }
        }

        static void CreatePillar(Vector3 pos)
        {
            if (_pillar != null && _pillar.gameObject != null) return;
            try
            {
                GameObject p = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                p.name = "RoninC1TA_StartPillar";
                UnityEngine.Object.DontDestroyOnLoad(p);
                p.transform.position = pos + new Vector3(0f, 4f, 0f);
                p.transform.localScale = new Vector3(0.35f, 4f, 0.35f);

                Collider col = p.GetComponent<Collider>();
                if (col != null) UnityEngine.Object.Destroy(col);

                Renderer r = p.GetComponent<Renderer>();
                Shader sh = null;
                try { sh = Shader.Find("Universal Render Pipeline/Unlit"); } catch { }
                if (r != null && sh != null)
                {
                    Material m = new Material(sh);
                    try { m.SetColor("_BaseColor", new Color(0.25f, 0.85f, 1f, 1f)); } catch { }
                    r.material = m;
                }
                _pillar = p;
                CreateGroundBar(pos);
                try { Plugin.L?.LogInfo("[c1ta] start marker fallback pillar at " + Fmt.Vec3(pos)); } catch { }
            }
            catch (Exception e) { Warn("pillar create: " + e.GetBaseException().Message); }
        }

        static void RefreshMinimapDisplays()
        {
            try
            {
                var displays = Resources.FindObjectsOfTypeAll<PlanetJem.Roads.Locations.MinimapPoiDisplay>();
                if (displays == null) return;
                int n = 0;
                for (int i = 0; i < displays.Length; i++)
                {
                    var d = displays[i];
                    if (d == null || d.gameObject == null || !d.gameObject.activeInHierarchy) continue;
                    try { d.BuildIcons(); n++; } catch { }
                }
                if (n > 0 && Plugin.DebugLog != null && Plugin.DebugLog.Value)
                    try { Plugin.L.LogInfo("[c1ta] minimap POI BuildIcons x" + n); } catch { }
            }
            catch (Exception e) { Warn("BuildIcons: " + e.GetBaseException().Message); }
        }

        /// <summary>BuildIcons 之后确认我们的 mapIcon 是否真的进了某个 MinimapPoiDisplay 的标记列表。</summary>
        static bool TryFindOurMinimapMarker()
        {
            try
            {
                if (_icon == null) return false;
                var displays = Resources.FindObjectsOfTypeAll<PlanetJem.Roads.Locations.MinimapPoiDisplay>();
                if (displays == null) return false;
                for (int i = 0; i < displays.Length; i++)
                {
                    var d = displays[i];
                    if (d == null || d.gameObject == null || !d.gameObject.activeInHierarchy) continue;
                    var markers = d.poiMarkers_;
                    if (markers == null) continue;
                    for (int j = 0; j < markers.Count; j++)
                    {
                        var m = markers[j];
                        if (m == null) continue;
                        mapIcon src = null;
                        try { src = m.SourceIcon; } catch { }
                        if (src == null || src.gameObject == null) continue;
                        try
                        {
                            if (src.Pointer == _icon.Pointer) return true;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        static void Warn(string msg)
        {
            if (Time.unscaledTime < _warnT) return;
            _warnT = Time.unscaledTime + 10f;
            try { Plugin.L?.LogWarning("[c1ta] " + msg); } catch { }
        }
    }

    // ------------------------------------------------------------------ 平面穿线判定

    internal static class Crossing
    {
        // 一次穿线的最大速度上限（m/s）：超过视为传送/切场景，忽略
        const float MaxSpeed = 150f;
        // 两次穿线的最小间隔（即使 MinLapSec 配得很小也不允许连续抖动触发）
        const float MinCrossGap = 2f;

        static bool _hasPrev;
        static Vector3 _prevPos;
        static float _prevSide;
        static float _lastCross = -999f;

        internal static void ResetPrev()
        {
            _hasPrev = false;
            _lastCross = -999f;
        }

        internal static void Check(RCC_CarControllerV3 car, float now, float dt)
        {
            Vector3 pos = car.transform.position;
            float dx = pos.x - State.Start.x;
            float dz = pos.z - State.Start.z;
            float side = dx * State.Fwd.x + dz * State.Fwd.z;

            if (dt <= 0f || !_hasPrev)
            {
                _prevPos = pos;
                _prevSide = side;
                _hasPrev = true;
                return;
            }

            Vector3 delta = new Vector3(pos.x - _prevPos.x, pos.y - _prevPos.y, pos.z - _prevPos.z);
            float step = delta.magnitude;
            float speed = step / dt;
            float along = delta.x * State.Fwd.x + delta.z * State.Fwd.z;

            // 正向穿线：上一帧在负侧、这一帧到正侧；反向穿线：上一帧在正侧、这一帧到负侧（倒车回起点）
            bool fwd = _prevSide < 0f && side >= 0f && along > 0.01f;
            bool bwd = _prevSide > 0f && side <= 0f && along < -0.01f;

            bool fwdOk = fwd && speed <= MaxSpeed && speed >= (State.WaitStartCross ? 0.8f : State.MinSpeed);
            bool bwdOk = bwd && speed <= MaxSpeed && speed >= 0.3f;
            if (fwdOk || bwdOk)
            {
                // 横向距离 & 高度差：只认起跑线附近的穿线（避免同一无限平面在别处被穿）
                float lx = dx - side * State.Fwd.x;
                float lz = dz - side * State.Fwd.z;
                float lateral = (float)Math.Sqrt(lx * lx + lz * lz);
                float dy = Mathf.Abs(pos.y - State.Start.y);
                bool inGate = lateral <= State.GateRadius && dy <= State.GateHeight;

                if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                {
                    try
                    {
                        Plugin.L.LogInfo("[c1ta] cross side " + _prevSide.ToString("F2", CultureInfo.InvariantCulture)
                            + " -> " + side.ToString("F2", CultureInfo.InvariantCulture)
                            + (bwd ? " [BACKWARD]" : "")
                            + " lateral=" + lateral.ToString("F1", CultureInfo.InvariantCulture)
                            + " dy=" + dy.ToString("F1", CultureInfo.InvariantCulture)
                            + " speed=" + speed.ToString("F1", CultureInfo.InvariantCulture)
                            + " inGate=" + inGate);
                    }
                    catch { }
                }

                if (inGate)
                {
                    if (bwd)
                    {
                        // 倒车回起点：取消当前圈，回到“等正向穿线正式起跑”状态；马上再向前穿线即可（不等 2s）
                        _lastCross = -999f;
                        OnCrossBackward(now, car);
                    }
                    else if (State.WaitStartCross || (now - _lastCross) >= MinCrossGap)
                    {
                        // WaitStartCross 的“正式起跑”不受 2s 间隔限制：倒车回线后立刻再穿也能及时起跑
                        _lastCross = now;
                        OnCross(now, car);
                    }
                }
            }

            _prevPos = pos;
            _prevSide = side;
        }

        static void OnCrossBackward(float now, RCC_CarControllerV3 car)
        {
            try
            {
                if (State.Mode != State.TaMode.Normal) return;
                if (!State.Timing) return;
                State.WaitStartCross = true;
                State.LapStart = now;
                State.Laps = 0;
                State.Last = -1f;
                try { Sectors.AbortLap(); } catch { }
                State.Say("已倒回起跑线 · 向前穿线重新起跑", "Backed to start line - cross forward to restart", 2.5f);
                History.Append("normal", "BACK TO START", -1f, false);
                try { Plugin.L?.LogInfo("[c1ta] backward crossing at start -> reset to start-line wait (next forward crossing starts lap immediately)"); } catch { }
            }
            catch (Exception e) { try { Plugin.L?.LogWarning("[c1ta] backward cross: " + e.GetBaseException().Message); } catch { } }
        }

        static void OnCross(float now, RCC_CarControllerV3 car)
        {
            bool dbg = Plugin.DebugLog != null && Plugin.DebugLog.Value;
            string modeName = State.Mode == State.TaMode.Normal ? "normal" : "flying";
            bool flash = State.FlashStart;

            if (State.Mode == State.TaMode.Normal)
            {
                if (State.WaitStartCross)
                {
                    State.WaitStartCross = false;
                    State.Timing = true;
                    State.LapStart = now;
                    State.Laps = 0;
                    State.Last = -1f;
                    try { Sectors.BeginLap(car, now); } catch { }
                    State.Say("穿线起跑 · 正式计时开始", "Line crossed - official lap timing started", 2f);
                    History.Append("normal", "START", -1f, false);
                    try { Plugin.L?.LogInfo("[c1ta] line crossed -> official normal lap timing started at " + Fmt.Vec3(car.transform.position)); } catch { }
                    return;
                }
                if (!State.Timing)
                {
                    if (flash)
                    {
                        FlashRequired();
                        return;
                    }
                    // 旧逻辑（FlashStart=false）：第一次穿线开始计时
                    State.Timing = true;
                    State.LapStart = now;
                    try { Sectors.BeginLap(car, now); } catch { }
                    State.Say("计时开始", "Lap started", 1.5f);
                    Hud.BannerStart("TIME TRIAL", Loc.T("计时开始 · 普通圈", "Timing started · NORMAL"));
                    History.Append(modeName, "START", -1f, false);
                    if (dbg) try { Plugin.L.LogInfo("[c1ta] lap timing started"); } catch { }
                    return;
                }

                float t = now - State.LapStart;
                if (t < State.MinLapSec)
                {
                    Hud.BannerResult(Fmt.Sec(t), Loc.T("过短忽略 · 普通圈", "Too short — ignored · NORMAL"));
                    History.Append(modeName, "IGNORED", t, false);
                    if (dbg) try { Plugin.L.LogInfo("[c1ta] short lap ignored " + Fmt.Sec(t) + " (< MinLapSec)"); } catch { }
                    return;
                }
                CompleteLap(t, now, false, car);
                return;
            }

            // flying + 闪大灯起跑：闪灯待发车 → 第一次穿线才真正开始计时（没有 OUT LAP）
            if (flash)
            {
                if (!State.Timing)
                {
                    if (State.Armed)
                    {
                        State.Armed = false;
                        State.Timing = true;
                        State.LapStart = now;
                        try { Sectors.BeginLap(car, now); } catch { }
                        State.Laps = 0;
                        State.Last = -1f;
                        State.Say("计时开始（穿线起跑 · 飞行圈）", "Lap timing started (flying)", 2f);
                    Hud.BannerStart("TIME TRIAL", Loc.T("计时开始 · 飞行圈（穿线起跑）", "Timing started · FLYING (line crossing)"));
                        History.Append(modeName, "START", -1f, false);
                        if (dbg) try { Plugin.L.LogInfo("[c1ta] armed crossing -> flying timing started"); } catch { }
                        return;
                    }
                    FlashRequired();
                    return;
                }

                float tf = now - State.LapStart;
                if (tf < State.MinLapSec)
                {
                    Hud.BannerResult(Fmt.Sec(tf), Loc.T("过短忽略 · 飞行圈", "Too short — ignored · FLYING"));
                    History.Append(modeName, "IGNORED", tf, false);
                    if (dbg) try { Plugin.L.LogInfo("[c1ta] flying lap ignored " + Fmt.Sec(tf) + " (< MinLapSec)"); } catch { }
                    return;
                }
                CompleteLap(tf, now, true, car);
                return;
            }

            // 旧逻辑（FlashStart=false）：飞行圈第一次穿线开始 OUT LAP
            if (!State.Timing && !State.OutLap)
            {
                State.OutLap = true;
                State.OutStart = now;
                State.Say("OUT LAP 开始（本圈不计成绩）", "OUT LAP started (not scored)", 2f);
                Hud.BannerStart("TIME TRIAL", Loc.T("计时开始 · 飞行圈（OUT LAP）", "Timing started · FLYING (OUT LAP)"));
                History.Append(modeName, "START", -1f, false);
                if (dbg) try { Plugin.L.LogInfo("[c1ta] out lap started"); } catch { }
                return;
            }

            if (State.OutLap)
            {
                float t = now - State.OutStart;
                if (t < State.MinLapSec)
                {
                Hud.BannerResult(Fmt.Sec(t), Loc.T("过短忽略 · OUT LAP", "Too short — ignored · OUT LAP"));
                    History.Append(modeName, "IGNORED", t, false);
                    if (dbg) try { Plugin.L.LogInfo("[c1ta] out lap crossing ignored " + Fmt.Sec(t) + " (< MinLapSec)"); } catch { }
                    return;
                }
                State.OutLap = false;
                State.Timing = true;
                State.LapStart = now;
                try { Sectors.BeginLap(car, now); } catch { }
                State.Say("OUT LAP 完成 " + Fmt.Sec(t) + "，开始飞行圈", "Out lap " + Fmt.Sec(t) + " done - flying lap started", 2.5f);
                Hud.BannerResult(Fmt.Sec(t), Loc.T("OUT LAP · 不计成绩", "OUT LAP · not scored"));
                History.Append(modeName, "OUT LAP", t, false);
                try { Plugin.L?.LogInfo("[c1ta] out lap " + Fmt.Sec(t) + " (not scored)"); } catch { }
                return;
            }

            {
                float t = now - State.LapStart;
                if (t < State.MinLapSec)
                {
                    Hud.BannerResult(Fmt.Sec(t), Loc.T("过短忽略 · 飞行圈", "Too short — ignored · FLYING"));
                    History.Append(modeName, "IGNORED", t, false);
                    if (dbg) try { Plugin.L.LogInfo("[c1ta] flying lap ignored " + Fmt.Sec(t) + " (< MinLapSec)"); } catch { }
                    return;
                }
                CompleteLap(t, now, true, car);
            }
        }

        /// <summary>FlashStart 模式下未闪灯就过线：不开始计时，给提示。</summary>
        static void FlashRequired()
        {
            string key = State.KeyName(State.FlashKey);
            State.Say("先闪大灯起跑（" + key + "）", "Flash headlights to start (" + key + ")", 2.5f);
            Hud.BannerInfo("C1 TIME ATTACK", Loc.T("先闪大灯起跑（", "Flash headlights to start (") + key + ")");
            try { Plugin.L?.LogInfo("[c1ta] crossing ignored: flash-start required (" + key + ")"); } catch { }
        }

        static void CompleteLap(float t, float now, bool flying, RCC_CarControllerV3 car)
        {
            // 4 段计时：分段只作为分段成绩；完赛仍以完整一圈（穿过起终点线）为准
            float[] splits = null;
            bool nosUsed = false;
            try
            {
                splits = Sectors.FinishLap(t, now, car != null ? car.transform.position : State.Start);
                nosUsed = Sectors.NosUsed;
            }
            catch (Exception e) { try { Plugin.L?.LogWarning("[c1ta] sectors finish: " + e.GetBaseException().Message); } catch { } }
            if (splits == null) splits = new float[] { -1f, -1f, -1f, t };

            CarIdentity ci = null;
            try { ci = CarInfo.Current(car); } catch { }
            bool best = false;
            bool[] secBest = new bool[] { false, false, false, false };
            try { best = Records.ApplyLap(ci, flying, t, splits, nosUsed, out secBest); } catch { }

            // 保留旧的全场最佳配置（兼容旧版 / 日志用）；HUD 的“本车最佳”看 records.txt
            if (flying)
            {
                if (State.BestFlying < 0f || t < State.BestFlying)
                {
                    State.BestFlying = t;
                    try { if (Plugin.BestFlyingSec != null) Plugin.BestFlyingSec.Value = t; } catch { }
                }
            }
            else
            {
                if (State.BestNormal < 0f || t < State.BestNormal)
                {
                    State.BestNormal = t;
                    try { if (Plugin.BestNormalSec != null) Plugin.BestNormalSec.Value = t; } catch { }
                }
            }

            // 单圈 TA：跑完一整圈就停止计时（结果停留，不再自动开下一圈）
            State.Last = t;
            State.Laps++;
            State.Timing = false;
            State.WaitStartCross = false;
            State.OutLap = false;
            State.Armed = false;
            State.Finished = true;
            State.LapStart = 0f;

            string lapLabel = "LAP " + State.Laps;
            string secTxt = "";
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) secTxt += ",";
                secTxt += Fmt.Sec(splits[i] > 0f ? splits[i] : -1f);
            }
            string cn = flying
                ? ("飞行圈 " + State.Laps + " " + Fmt.Sec(t) + (best ? "  本车最佳！" : ""))
                : ("第 " + State.Laps + " 圈 " + Fmt.Sec(t) + (best ? "  本车最佳！" : ""));
            string en = "LAP " + State.Laps + " " + Fmt.Sec(t) + (best ? "  CAR BEST!" : "");
            State.Say(cn, en, 3f);
            Hud.BannerResult(Fmt.Sec(t), lapLabel + (flying ? Loc.T(" · 飞行圈", " · FLYING") : Loc.T(" · 普通圈", " · NORMAL")) + (best ? Loc.T(" · 本车最佳", " · CAR BEST") : ""));
            History.AppendLap(flying ? "flying" : "normal", lapLabel, t, best, ci, splits, nosUsed);
            try { PhoneNotify.SendLapResult(State.Laps, t, best, flying, ci, Records.BestFor(ci, flying), nosUsed); } catch { }

            try
            {
                Plugin.L?.LogInfo("[c1ta] " + (flying ? "FLYING LAP " : "LAP ") + State.Laps + " "
                    + Fmt.Sec(t) + (best ? " (CAR BEST)" : "") + " mode=" + (flying ? "flying" : "normal")
                    + " car=" + (ci != null ? ci.Key : "?") + " hp=" + (ci != null ? ci.Hp : 0)
                    + " nos=" + (nosUsed ? "used" : (ci != null && ci.HasNos ? "equipped-unused" : "none"))
                    + " sectors=" + secTxt
                    + " loop=" + (State.LoopInner ? "inner" : "outer")
                    + (Sectors.Calibrated ? "" : " (uncalibrated)"));
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ 每帧逻辑

    internal static class Logic
    {
        static float _noCar;
        static float _hudT;
        static float _sceneT;
        static float _errT;
        static string _scene = "";
        static bool _hudCleared = true;
        static string _lastLineState = "";
        static bool _prevTiming;
        static float _revealT0 = -99f;
        static bool _wasInC1;
        static float _c1EnterT;
        static bool _c1Placed;
        static float _autoHoldUntil;   // FukuokaRoam 刚加载有 8s 稳定期，会把 >150m 的车拉回地图出生点；守到稳定期结束
        static int _autoHoldRetries;
        static bool _returnPending;    // 撞车/回安全点/被传停车场后，延时回到当前环起跑线
        static float _returnAt = -1f;

        internal static void Warn(string msg)
        {
            try
            {
                if (Time.unscaledTime < _errT) return;
                _errT = Time.unscaledTime + 10f;
                Plugin.L?.LogWarning(msg);
            }
            catch { }
        }

        static bool _photoCache;
        static float _photoNext;

        /// <summary>游戏原生拍照模式（含时间轴拍照）中：HUD 隐藏。AZX PhotoStudio 是另一个白棚界面，如需隐藏请反馈。</summary>
        internal static bool IsPhotoMode()
        {
            try
            {
                float now = Time.unscaledTime;
                if (now < _photoNext) return _photoCache;
                _photoNext = now + 0.15f;
                bool a = false;
                try { a = PlanetJem.PhotoMode.PhotomodeController.IsActive || PlanetJem.PhotoMode.PhotomodeController.IsTimelineModeActive; } catch { }
                _photoCache = a;
                return a;
            }
            catch { return false; }
        }

        internal static void Tick()
        {
            try { TickInner(); }
            catch (Exception e) { Warn("[c1ta] tick: " + e.GetBaseException().Message); }
        }

        static bool _pvInit;

        static void PreviewTick()
        {
            if (!_pvInit)
            {
                _pvInit = true;
                State.StartSet = true;
                State.AcStart = false;
                State.Timing = true;
                State.Mode = State.TaMode.Normal;
                State.FlashStart = true;
                State.FlashKey = KeyCode.L;
                State.Last = 217.166f;
                Sectors.PreviewSet(new float[] { 45.123f, 65.456f, 82.789f, -1f },
                                   new float[] { 45.123f, 65.456f, 82.789f, 217.166f });
            }
            State.LapStart = Time.time - 217.164f;
            _prevTiming = true;
            _revealT0 = Time.unscaledTime - 2f;
            Hud.Prepare();
            Hud.Set(BuildHud(Time.time, null));
            Hud.SetBadges(BuildBadges(Time.time, null));
            Hud.SetAlpha(1f);
        }

        static void TickInner()
        {
            if (!Cfg.Bool(Plugin.Enabled, true))
            {
                if (!_hudCleared) { _hudCleared = true; Hud.Set(""); }
                StartMarker.Clear();
                return;
            }

            HandleKeys();

            if (State.HudPreviewOn)
            {
                PreviewTick();
                return;
            }

            RCC_CarControllerV3 car = PlayerCar();
            if (car == null)
            {
                _noCar += Time.deltaTime;
                if (_noCar > 1f)
                {
                    if (State.Timing || State.OutLap)
                    {
                        State.CancelLap();
                        State.Say("玩家车不在了，当前圈已取消", "Player car lost - current lap cancelled", 3f);
                        try { Plugin.L?.LogInfo("[c1ta] player car lost, current lap cancelled"); } catch { }
                    }
                    if (!_hudCleared) { _hudCleared = true; Hud.Set(""); }
                    StartMarker.Clear();
                }
                return;
            }
            _noCar = 0f;

            // v1.9.8：Fukuoka 自己回起点/被其它东西传送时也会搬地图根 → 每帧看守，搬回固定根
            try { AcLine.WatchRoot(car); } catch { }

            // 场景名（0.5s 一次）：切图时取消当前圈，同时给日志提供 C1 场景名
            if (Time.time >= _sceneT)
            {
                _sceneT = Time.time + 0.5f;
                string sn = "";
                try { sn = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
                if (sn != _scene)
                {
                    if (_scene.Length > 0 && (State.Timing || State.OutLap))
                    {
                        State.CancelLap();
                        State.Say("场景切换，当前圈已取消", "Scene changed - current lap cancelled", 3f);
                    }
                    _scene = sn;
                    if (Plugin.DebugLog != null && Plugin.DebugLog.Value)
                        try { Plugin.L.LogInfo("[c1ta] scene=" + sn); } catch { }
                }
            }

            // 只在“真的在 C1 开车”时显示 HUD / 标记 / 计圈（车库、主菜单、别的地图完全不显示）
            bool inC1 = State.HudPreviewOn || AcLine.IsC1Now();
            bool menuOpen = inC1 && AcLine.IsMenuOpen();
            if (!inC1 && (State.Timing || State.OutLap || State.Armed || State.WaitStartCross || State.Finished))
            {
                State.CancelLap();
                try { Sectors.AbortLap(); } catch { }
                try { Plugin.L?.LogInfo("[c1ta] not in C1 (scene=" + _scene + " folder=" + AcLine.CurrentMapFolder() + ") -> timing cancelled, HUD hidden"); } catch { }
            }

            // 进入 C1 开车：车若不在起跑线附近（换车/切图/出车库后通常在地图出生点），自动放到起跑线后 8m。
            if (inC1)
            {
                if (!_wasInC1)
                {
                    _wasInC1 = true;
                    _c1EnterT = Time.unscaledTime;
                    _c1Placed = false;
                    try { Plugin.L?.LogInfo("[c1ta] entered C1 driving; auto start placement armed"); } catch { }
                }
                if (!menuOpen)
                {
                if (!_c1Placed)
                {
                    if (!State.AutoTeleportOnEnterOn)
                    {
                        _c1Placed = true;
                    }
                    else if (State.StartSet && Time.unscaledTime - _c1EnterT >= 0.7f)
                    {
                        TryPlaceCarAtStart(car, false);
                    }
                }

                // FukuokaRoam 地图加载后 8 秒“稳定期”会把离地图出生点 >150m 的车拉回 (0,801.5,0)。
                // 我们在稳定期内把车放到起跑线后会被它拉回去（“起点又没了”）。
                // 守 10 秒：只要发现车又回到地图出生点，就立刻重新放回起跑线（Fukuoka 最多重试 5 次后放弃）。
                if (_autoHoldUntil > 0f)
                {
                    if (Time.unscaledTime > _autoHoldUntil)
                    {
                        _autoHoldUntil = 0f;
                        try { Plugin.L?.LogInfo("[c1ta] auto placement guard done (retries=" + _autoHoldRetries + ")"); } catch { }
                    }
                    else if (!State.Finished && car != null)
                    {
                        bool photoG = false;
                        try { photoG = IsPhotoMode(); } catch { }
                        if (photoG) { /* 拍照模式不抢车 */ }
                        else
                        {
                            Vector3 gp = car.transform.position;
                            float od = Mathf.Sqrt(gp.x * gp.x + gp.z * gp.z);
                            if (od < 200f && Mathf.Abs(gp.y - 800f) < 130f)
                            {
                                _autoHoldRetries++;
                                try { Plugin.L?.LogInfo("[c1ta] auto placement guard: car pulled back to map origin " + Fmt.Vec3(gp) + " -> re-place #" + _autoHoldRetries); } catch { }
                                TryPlaceCarAtStart(car, true);
                                // Fukuoka 稳定期最多拉 5 次；第 5 次后就不再抢，避免和用户手动回安全点互相拉扯
                                if (_autoHoldRetries >= 5)
                                {
                                    _autoHoldUntil = 0f;
                                    try { Plugin.L?.LogInfo("[c1ta] auto placement guard done (retries=5, max)"); } catch { }
                                }
                            }
                        }
                    }
                }
                }
            }
            else
            {
                _wasInC1 = false;
                _c1Placed = false;
                _autoHoldUntil = 0f;
                _returnPending = false;
            }

            // 自动回起点（不切环、不自动起跑；拍照模式期间不打断）：
            //  A. OFFTRACK/被救援传送（EndTimingOffTrack）→ 已经 armed；
            //  B. 初始化稳定后车被传回停车场/地图原点 (0,802,0)（回地图起点/回安全点/被游戏重置）→ 同样回当前环起跑线。
            //    必须等初始稳定期守卫结束(_autoHoldUntil<=0)后才判定，避免和 Fukuoka 首次重置互相拉扯。
            if (inC1 && State.AutoReturnOnResetOn && !menuOpen)
            {
                bool photoNow = false;
                try { photoNow = IsPhotoMode(); } catch { }
                if (!photoNow && car != null && State.AutoTeleportOnEnterOn && State.StartSet
                    && _c1Placed && _autoHoldUntil <= 0f && !_returnPending
                    && Time.unscaledTime - _c1EnterT > 2.0f)
                {
                    Vector3 rp = car.transform.position;
                    float od = Mathf.Sqrt(rp.x * rp.x + rp.z * rp.z);
                    if (od < 180f && Mathf.Abs(rp.y - 800f) < 130f)
                        ScheduleReturnToStart("parking spawn / map origin");
                }
                if (_returnPending && Time.unscaledTime >= _returnAt && car != null && !photoNow)
                {
                    _returnPending = false;
                    try { Plugin.L?.LogInfo("[c1ta] auto-return -> " + (State.LoopInner ? "内环" : "外环") + " start-8m (after off-track/parking spawn)"); } catch { }
                    TryPlaceCarAtStart(car, true);
                    State.Say("已回到 " + (State.LoopInner ? "内环" : "外环") + " 起跑线 · 按 L 闪灯重跑", "Returned to your loop start - press L to retry", 4f);
                }
            }

            Hud.Prepare();

            // ac 模式：找地图根 RoninFukuokaRoam，把 AC 原版 C1 起终点线换算成世界坐标（每帧校验根存活/变换）
            if (State.UseAcMode) AcLine.Tick();

            // 起终点线状态变化 → 原生横幅提示（只在状态切换时触发，避免刷屏）；随后同步世界标记
            string lineState = State.StartSet
                ? (State.StartSource.Length > 0 ? State.StartSource : "set")
                : (State.UseAcMode ? "ac-missing" : "manual-missing");
            if (lineState != _lastLineState)
            {
                _lastLineState = lineState;
                if (State.StartSet)
                    Hud.BannerInfo("C1 TIME ATTACK",
                        (State.AcStart ? Loc.T("起跑线: AC C1 环状线（自动）", "Start line: AC C1 loop (auto)") : Loc.T("起跑线: 手动取点", "Start line: manual capture"))
                        + (State.FlashStart ? Loc.T(" · 闪大灯起跑（", " · flash to start (") + State.KeyName(State.FlashKey) + ")" : ""));
                else if (State.UseAcMode)
                    Hud.BannerInfo("C1 TIME ATTACK", Loc.T("地图未加载/等待 RoninFukuokaRoam", "Map not loaded / waiting for RoninFukuokaRoam"));
                else
                    Hud.BannerInfo("C1 TIME ATTACK", Loc.T("未设置起跑点，请按 ", "Start line not set — press ") + State.KeyName(State.CaptureKey) + Loc.T(" 取点", " to capture"));
            }
            StartMarker.Sync(State.StartSet && inC1, State.Start);

            float now = Time.time;
            float dt = Time.deltaTime;
            if (State.StartSet && inC1) Crossing.Check(car, now, dt);
            if (State.Timing && !State.WaitStartCross && inC1)
            {
                Sectors.Tick(car, now);
                if (!string.IsNullOrEmpty(Sectors.OffTrackReason))
                    EndTimingOffTrack(Sectors.OffTrackReason, now, car);
            }
            else if (State.Timing && State.WaitStartCross)
            {
                try
                {
                    if (car.transform.position.y < State.Start.y - 38f)
                        EndTimingOffTrack("起跑阶段掉出赛道", now, car);
                }
                catch { }
            }

            // 闪灯起跑：从普通提示切到 FULL WMMT HUD，并从 0 渐入（与计时开始同一帧触发）
            bool timingNow = State.Timing;
            if (timingNow && !_prevTiming)
            {
                _revealT0 = Time.unscaledTime;
                _hudT = 1.0f;
            }
            _prevTiming = timingNow;

            bool photo = inC1 && IsPhotoMode();
            bool showHud = Hud.CustomActive && inC1 && !photo;
            _hudT += dt;
            if (_hudT >= 0.05f)
            {
                _hudT = 0f;
                if (showHud)
                {
                    Hud.Set(BuildHud(now, car));
                    Hud.SetBadges(BuildBadges(now, car));
                    _hudCleared = false;
                }
                else if (!_hudCleared)
                {
                    _hudCleared = true;
                    Hud.Set("");
                }
            }
            float hudAlpha = 1f;
            if (timingNow)
            {
                float k = Mathf.Clamp01((Time.unscaledTime - _revealT0) / 0.55f);
                hudAlpha = 1f - (1f - k) * (1f - k);
            }
            Hud.SetAlpha(hudAlpha);
        }

        static void ScheduleReturnToStart(string why)
        {
            try
            {
                if (!State.AutoReturnOnResetOn || !State.StartSet) return;
                _returnPending = true;
                _returnAt = Time.unscaledTime + 1.3f;
                try { Plugin.L?.LogInfo("[c1ta] auto-return armed (" + why + ") -> " + (State.LoopInner ? "内环" : "外环") + " start-8m; current loop unchanged"); } catch { }
            }
            catch { }
        }

        static void TryPlaceCarAtStart(RCC_CarControllerV3 car, bool force)
        {
            try
            {
                if (car == null || !State.StartSet) { _c1Placed = true; return; }
                Vector3 p = car.transform.position;
                float dx = p.x - State.Start.x;
                float dz = p.z - State.Start.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                if (dist <= 25f && !force)
                {
                    _c1Placed = true;
                    if (Time.unscaledTime >= _autoHoldUntil) { _autoHoldUntil = Time.unscaledTime + 10f; _autoHoldRetries = 0; }
                    try { Plugin.L?.LogInfo("[c1ta] entered C1; car already near start (" + dist.ToString("F0", CultureInfo.InvariantCulture) + "m)"); } catch { }
                    return;
                }

                Vector3 fwd = new Vector3(State.Fwd.x, 0f, State.Fwd.z);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                fwd.Normalize();
                Vector3 target = State.Start - fwd * 8f;
                target.y = State.Start.y;
                Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up);
                try { car.transform.position = target; car.transform.rotation = rot; } catch { }
                try
                {
                    Rigidbody rb = car.rigid;
                    if (rb != null)
                    {
                        rb.position = target;
                        rb.rotation = rot;
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                }
                catch { }
                AcLine.NotifyFukuokaTeleport(target);

                // v1.9.7：先告诉 Fukuoka 这是一次“自己人传送”，别把它当 >300m 飘移把地图根搬到车边
                AcLine.NotifyFukuokaTeleport(target);
                State.ResetSession();
                try { Sectors.AbortLap(); } catch { }
                Crossing.ResetPrev();
                _c1Placed = true;
                if (Time.unscaledTime >= _autoHoldUntil) { _autoHoldUntil = Time.unscaledTime + 10f; _autoHoldRetries = 0; }
                State.Say("已到 C1 起点 · 前方光柱处闪灯 L 起跑", "At C1 start - flash L at the pillar ahead", 4f);
                try { Plugin.L?.LogInfo("[c1ta] entered C1: car was " + dist.ToString("F0", CultureInfo.InvariantCulture) + "m from start -> teleported to start-8m at " + Fmt.Vec3(target)); } catch { }
            }
            catch (Exception e)
            {
                _c1Placed = true;
                try { Plugin.L?.LogWarning("[c1ta] auto start placement failed: " + e.GetBaseException().Message); } catch { }
            }
        }

        /// <summary>菜单 C1TA 页选环：设置内/外环（含独立 record 文件），并立刻把车放到对应起点后 8m。</summary>
        public static string SelectLoop(string which)
        {
            try
            {
                string w = (which ?? "").Trim().ToLowerInvariant();
                bool inner = w.Contains("inner") || w.Contains("内") || w == "1";
                _returnPending = false;
                State.SetLoop(inner);
                _wasInC1 = false;
                _c1Placed = false;
                if (AcLine.IsC1Now())
                {
                    RCC_CarControllerV3 car = PlayerCar();
                    if (car != null)
                    {
                        _wasInC1 = true;
                        TryPlaceCarAtStart(car, true);
                    return (inner ? Loc.T("内环", "INNER") : Loc.T("外环", "OUTER")) + Loc.T(" · 已传送到起跑线后 8m · 关菜单后按 L 闪灯起跑", " · teleported 8 m behind the start line · close the menu and flash L to start");
                }
            }
            return (inner ? Loc.T("内环", "INNER") : Loc.T("外环", "OUTER")) + Loc.T(" · 已选择 · 进入 C1 后自动传送到起跑线", " · selected · will teleport to the start line when you enter C1");
        }
        catch (Exception e) { return Loc.T("C1TA 选环失败: ", "C1TA loop select failed: ") + e.GetBaseException().Message; }
        }

        static void EndTimingOffTrack(string reason, float now, RCC_CarControllerV3 car)
        {
            try
            {
                if (!State.Timing && !State.WaitStartCross && !State.OutLap) return;
                float elapsed = State.Timing ? now - State.LapStart : 0f;
                Vector3 pos = Vector3.zero;
                try { if (car != null) pos = car.transform.position; } catch { }
                bool flying = State.Mode == State.TaMode.Flying;
                State.Timing = false;
                State.WaitStartCross = false;
                State.OutLap = false;
                State.Armed = false;
                State.Finished = false;
                State.LapStart = 0f;
                State.Laps = 0;
                State.Last = -1f;
                try { Sectors.AbortLap(); } catch { }
                State.Say("冲出赛道 · 计时结束（未记圈）— 回起跑线重新闪灯", "Off track - timing ended (lap not counted)", 5f);
                History.Append(flying ? "flying" : "normal", "OFFTRACK", elapsed, false);
                try { Plugin.L?.LogInfo("[c1ta] off-track (" + reason + ") -> timing ended at " + Fmt.Vec3(pos) + " elapsed=" + Fmt.Sec(elapsed)); } catch { }
                try { PhoneNotify.SendOffTrack(elapsed); } catch { }
                ScheduleReturnToStart("off-track: " + reason);
            }
            catch (Exception e) { Warn("[c1ta] offtrack: " + e.GetBaseException().Message); }
        }

        static void HandleKeys()
        {
            // 主键（可配置）：Insert=取点、End=重置、L=闪灯起跑。
            // 普通/飞行模式切换已整合到 C1TA 菜单页 0 键，F5 快捷键已删除（F5 留给 PhotoStudio/其他插件）。
            if (Input.GetKeyDown(State.CaptureKey)) CaptureStart();
            if (Input.GetKeyDown(State.ResetKey))
            {
                State.ResetSession();
                if (State.FlashStart)
                {
                    State.Say("已重置当前会话（最佳保留）—— 闪大灯重新起跑",
                        "Session reset (best kept) - flash to start again", 3f);
                    Hud.BannerInfo("C1 TIME ATTACK", Loc.T("会话已重置（最佳保留）· 闪大灯起跑", "Session reset (bests kept) · flash headlights to start"));
                }
                else
                {
                    State.Say("已重置当前会话（当前圈清空，最佳成绩保留）",
                        "Session reset (current lap cleared, best kept)", 3f);
                    Hud.BannerInfo("C1 TIME ATTACK", Loc.T("会话已重置（最佳保留）", "Session reset (bests kept)"));
                }
                try { Plugin.L?.LogInfo("[c1ta] session reset by key"); } catch { }
            }
            if (State.FlashStart && Input.GetKeyDown(State.FlashKey)) TryFlashStart();
        }

        static float _flashInfoT;

        static void FlashInfo(string cn, string en)
        {
            State.Say(cn, en, 3f);
            if (Time.unscaledTime >= _flashInfoT)
            {
                _flashInfoT = Time.unscaledTime + 2f;
                Hud.BannerInfo("C1 TIME ATTACK", Loc.IsEn ? en : cn);
            }
        }

        /// <summary>
        /// 闪灯允许范围：普通圈 = 起终点线前后 60m；飞行圈 = 线前 700m 内（side 负 = 还没过线）到线后 60m。
        /// 横向 GateRadius/25m、高度差 GateHeight/8m。
        /// </summary>
        static bool NearStartLine(RCC_CarControllerV3 car)
        {
            try
            {
                Vector3 pos = car.transform.position;
                float dx = pos.x - State.Start.x;
                float dz = pos.z - State.Start.z;
                float side = dx * State.Fwd.x + dz * State.Fwd.z;
                float lx = dx - side * State.Fwd.x;
                float lz = dz - side * State.Fwd.z;
                float lateral = (float)Math.Sqrt(lx * lx + lz * lz);
                float dy = Mathf.Abs(pos.y - State.Start.y);
                float latMax = Mathf.Max(State.GateRadius, 25f);
                float dyMax = Mathf.Max(State.GateHeight, 8f);
                bool nearLine = lateral <= latMax && side <= 60f && side >= -60f && dy <= dyMax;
                if (nearLine) return true;
                if (State.Mode == State.TaMode.Flying)
                {
                    // TA 发车点（AC_HOTLAP_START_0）附近 60m 内也允许闪灯
                    float hx = pos.x - State.HotlapWorld.x;
                    float hz = pos.z - State.HotlapWorld.z;
                    float hlat = (float)Math.Sqrt(hx * hx + hz * hz);
                    float hdy = Mathf.Abs(pos.y - State.HotlapWorld.y);
                    return hlat <= 60f && hdy <= Mathf.Max(State.GateHeight, 10f);
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>闪大灯起跑（普通圈立即计时；飞行圈进入待发车，等第一次穿线才算开始）。</summary>
        static void TryFlashStart()
        {
            try
            {
                if (!State.FlashStart) return;
                // 起跑只认“按闪灯键 (L)”，不读车灯开/关状态；拍照模式里不触发
                bool photoFs = false;
                try { photoFs = IsPhotoMode(); } catch { }
                if (photoFs)
                {
                    try { Plugin.L?.LogInfo("[c1ta] flash-start ignored in photo mode"); } catch { }
                    return;
                }
                // 只有 C1 地图（起跑线就绪）才响应闪灯；其它地图静默忽略
                if (!State.StartSet) return;
                try { if (!State.HudPreviewOn && !AcLine.IsC1Now()) return; } catch { }
                RCC_CarControllerV3 car = PlayerCar();
                if (car == null) return;

                if (State.Timing || State.OutLap)
                {
                    bool canRestart = State.Mode == State.TaMode.Normal && NearStartLine(car);
                    if (!canRestart)
                    {
                        FlashInfo("计时进行中：按 " + State.KeyName(State.ResetKey) + " 重置后可重新闪灯起跑",
                            "Timing already running");
                        return;
                    }
                    // 起跑阶段倒车回起点后直接再按 L：不用先按 End，立刻当重新起跑（计时归零、HUD/渐入照常）
                }
                if (State.Armed)
                {
                    FlashInfo("已待发车：向前穿过起终点线开始计时", "Armed: cross the start line to begin");
                    return;
                }
                if (!NearStartLine(car))
                {
                    string hint = State.Mode == State.TaMode.Flying
                        ? "请开到起终点线前 700m 内（建议起点前约 550m）再闪大灯，然后向前穿线开始计时"
                        : "请开到起终点线附近（前后 60m 内）再闪大灯起跑";
                    FlashInfo(hint, hint);
                    return;
                }

                float now = Time.time;
                bool wasFinished = State.Finished;
                State.ResetSession();
                try
                {
                    CarIdentity pci = CarInfo.Current(car);
                    float pbest = Records.BestFor(pci, State.Mode == State.TaMode.Flying);
                    PhoneNotify.SendStartInfo(pci, pbest, State.Mode == State.TaMode.Flying);
                }
                catch { }

                if (State.Mode == State.TaMode.Normal)
                {
                    float side = 0f;
                    try
                    {
                        Vector3 rel = car.transform.position - State.Start;
                        side = rel.x * State.Fwd.x + rel.z * State.Fwd.z;
                    }
                    catch { }
                    State.Timing = true;
                    State.LapStart = now;
                    // 刚完赛在终点线附近立刻再闪灯：直接开新圈（别把已在终点线前的车当“还没起跑”），
                    // 除非车已倒回起跑线后方（side<-0.5m）。
                    float waitThr = wasFinished ? -0.5f : 0.5f;
                    if (side < waitThr)
                    {
                        // 常见情况：停在光柱前（起跑线后方）闪灯。计时先跑、HUD 渐入；
                        // 第一次正向穿过起跑线只算“正式起跑”，不记圈；之后整圈才完赛。
                        State.WaitStartCross = true;
                        State.Laps = 0;
                        State.Last = -1f;
                        try { Sectors.AbortLap(); } catch { }
                        State.Say("闪灯起跑 OK · 驶过起跑线开始正式计圈", "Flash OK - cross the start line to start the lap", 3f);
                        History.Append("normal", "START", -1f, false);
                        try { Plugin.L?.LogInfo("[c1ta] flash start -> timer running; waiting line crossing to begin lap (side=" + side.ToString("F1", CultureInfo.InvariantCulture) + "m)"); } catch { }
                    }
                    else
                    {
                        State.WaitStartCross = false;
                        try { Sectors.BeginLap(car, now); } catch { }
                        State.Say("计时开始（闪灯起跑 · 普通圈）", "Lap timing started (flash start)", 2f);
                        Hud.BannerStart("TIME TRIAL", Loc.T("计时开始 · 普通圈（闪灯起跑）", "Timing started · NORMAL (flash start)"));
                        History.Append("normal", "START", -1f, false);
                        try { Plugin.L?.LogInfo("[c1ta] flash start -> timing started (normal) at " + Fmt.Vec3(car.transform.position)); } catch { }
                    }
                }
                else
                {
                    State.Armed = true;
                    State.Say("待发车：穿过起终点线开始计时（飞行圈）", "Armed: cross the start line to begin timing", 3f);
                    Hud.BannerInfo("C1 TIME ATTACK", Loc.T("待发车：穿过起终点线开始计时", "Armed — cross the start line to begin timing"));
                    try { Plugin.L?.LogInfo("[c1ta] flash start -> armed (flying), waiting for first line crossing"); } catch { }
                }
            }
            catch (Exception e) { Warn("[c1ta] flash start: " + e.GetBaseException().Message); }
        }

        static RCC_CarControllerV3 PlayerCar()
        {
            try
            {
                GodConstant gc = GodConstant.Instance;
                if (gc == null) return null;
                RCC_CarControllerV3 car = gc.playerCar;
                if (car == null) return null;
                if (car.gameObject == null) return null;
                return car;
            }
            catch { return null; }
        }

        static void CaptureStart()
        {
            if (State.LockStartLinesOn)
            {
                State.Say("起点线已钉死在 C1（内环/外环固定），Insert 不再改", "Start lines are locked in C1", 3f);
                try { Plugin.L?.LogWarning("[c1ta] capture refused: start lines are PINNED (LockStartLines=true)"); } catch { }
                return;
            }
            RCC_CarControllerV3 car = PlayerCar();
            if (car == null)
            {
                State.Say("找不到玩家车，无法取起跑点", "No player car - cannot capture start line", 3f);
                try { Plugin.L?.LogWarning("[c1ta] capture: no player car"); } catch { }
                return;
            }

            if (!State.HudPreviewOn && !AcLine.IsC1Now())
            {
                State.Say("只有在 C1 地图里才能取起跑点", "Start line can only be set inside C1", 3f);
                try { Plugin.L?.LogWarning("[c1ta] capture refused: not in C1"); } catch { }
                return;
            }

            Vector3 p = car.transform.position;
            Vector3 f = car.transform.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
            f = f.normalized;

            // 2026-12-17: 防止非 C1 场景（山路/车库）误按 Insert 把起跑线钉到别处。
            // 手动取点只允许在 AC C1 起跑线附近（300m 内）；否则拒绝，不改配置。
            try
            {
                if (State.StartSet && State.UseAcMode)
                {
                    float ddx = p.x - State.Start.x;
                    float ddz = p.z - State.Start.z;
                    float dist = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                    if (dist > 300f)
                    {
                        State.Say("离 C1 起跑线太远（" + dist.ToString("0") + "m）——请先切到 C1，到光柱附近再按 " + State.KeyName(State.CaptureKey) + " 取点",
                            "Too far from C1 start line (" + dist.ToString("0") + "m) - go to the C1 light pillar first", 5f);
                        Hud.BannerInfo("C1 TIME ATTACK", Loc.T("离 C1 起跑线太远（", "Too far from C1 start line (") + dist.ToString("0") + Loc.T("m），取点已拒绝", "m) — capture rejected"));
                        Plugin.L?.LogWarning("[c1ta] capture refused: too far from C1 start line (" + dist.ToString("0") + "m) pos=" + Fmt.Vec3(p));
                        return;
                    }
                }
            }
            catch { }

            State.ApplyCaptured(p, f);
            State.ResetSession();
            AcLine.Deactivate();

            State.Say("起跑点已记录 (" + Fmt.Vec3(p) + ")"
                + "  前向 (" + Fmt.Vec3(f) + ")  已切到 manual 模式",
                "Start line captured (" + Fmt.Vec3(p) + ") forward (" + Fmt.Vec3(f) + ") - StartMode=manual", 5f);
            Hud.BannerInfo("C1 TIME ATTACK", Loc.T("起跑点已记录（manual 模式）", "Start line captured (manual mode)"));

            try
            {
                string scene = "";
                try { scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name ?? ""; } catch { }
                string carName = "";
                try { carName = car.gameObject.name ?? ""; } catch { }
                Plugin.L.LogInfo("[c1ta] start line captured pos=" + Fmt.Vec3(p)
                    + " fwd=" + Fmt.Vec3(f) + " scene=" + scene + " car=" + carName
                    + " -> StartMode=manual（已写入配置，AC 自动线停用；要恢复 ac 请把 ronin.c1ta.cfg 的 StartMode 改回 ac 后重启游戏）");
            }
            catch { }
        }

        static string SectorCell(int idx, float t, float best)
        {
            string val;
            string col;
            if (t <= 0f) { val = Fmt.NoTime; col = "#5E7180"; }
            else if (best > 0f && t <= best + 0.0005f) { val = Fmt.Sec(t); col = "#7CFF8A"; }
            else if (best > 0f) { val = Fmt.Sec(t); col = "#FFD166"; }
            else { val = Fmt.Sec(t); col = "#FFFFFF"; }
            return "<color=#9FB4C4>S" + (idx + 1) + "</color> <color=" + col + ">" + val + "</color>";
        }

        static void AppendCarInfo(StringBuilder sb, CarIdentity ci)
        {
            if (ci == null)
            {
                sb.AppendLine("<size=22><color=#6E8394>" + Loc.T("车辆信息: 读取中…", "Car info: loading…") + "</color></size>");
                return;
            }
            string kind = Loc.CarKind(ci.Kind) + (ci.CarId.Length > 0 ? " " + ci.CarId : "");
            sb.Append("<size=24><color=#FFFFFF><b>").Append(Loc.CarName(ci.CleanName)).Append("</b></color>  <color=#FFD166>[").Append(CarIdentity.Safe(kind)).Append("]</color></size>");
            sb.AppendLine();
            string nos;
            if (!ci.HasNos) nos = "<color=#7E93A3>" + Loc.T("氮气 未装备", "NOS: not installed") + "</color>";
            else if (Sectors.NosUsed) nos = "<color=#FF8A65>" + Loc.T("氮气 本圈已使用", "NOS: used this lap") + "</color>";
            else nos = "<color=#8BE9FF>" + Loc.T("氮气 已装备 · 本圈未使用", "NOS: equipped · unused") + "</color>";
            sb.Append("<size=22><color=#D7E3EC>").Append(ci.Hp).Append(" HP  ·  ").Append(ci.Weight).Append(" kg  ·  ")
                .Append(CarIdentity.Safe(ci.Drive)).Append("  ·  ").Append(CarIdentity.Safe(ci.Engine)).Append("  ·  </color>").Append(nos).Append("</size>");
        }

        static string Dcol(float d, bool has)
        {
            if (!has || Math.Abs(d) < 0.0005f) return "#DCE6EE";
            return d < 0f ? "#7FD4FF" : "#FF6B6B";
        }

        static CarIdentity HudCar(RCC_CarControllerV3 car)
        {
            CarIdentity ci = null;
            try { ci = CarInfo.Current(car); } catch { }
            if (ci == null && Sectors.Preview) ci = CarInfo.PreviewIdentity();
            return ci;
        }

        static CarRecord HudRec(CarIdentity ci)
        {
            CarRecord rec = null;
            try { rec = Records.Find(ci); } catch { }
            if (rec == null && Sectors.Preview) rec = Records.PreviewRecord();
            return rec;
        }

        static void AppendCarBlock(StringBuilder sb, CarIdentity ci)
        {
            if (ci == null)
            {
                sb.AppendLine("<size=21><color=#7E93A3>" + Loc.T("车辆信息: 读取中…", "Car info: loading…") + "</color></size>");
                return;
            }
            string kind = Loc.CarKind(ci.Kind) + (ci.CarId.Length > 0 ? " " + ci.CarId : "");
            string nos;
            if (!ci.HasNos) nos = "<color=#8A9DAB>" + Loc.T("氮气 未装备", "NOS: not installed") + "</color>";
            else if (Sectors.NosUsed) nos = "<color=#FF6B6B>" + Loc.T("氮气 本圈已使用", "NOS: used this lap") + "</color>";
            else nos = "<color=#7FD4FF>" + Loc.T("氮气 未使用（已装备）", "NOS: unused (equipped)") + "</color>";
            sb.Append("<size=22><color=#FFFFFF>").Append(Loc.CarName(ci.CleanName)).Append("</color>  <color=#FFD166>[").Append(CarIdentity.Safe(kind)).Append("]</color></size>");
            sb.AppendLine();
            sb.Append("<size=20><color=#C9D6E0>").Append(ci.Hp).Append(" HP");
            if (ci.Weight > 0) sb.Append(" · ").Append(ci.Weight).Append(" kg");
            sb.Append(" · ").Append(CarIdentity.Safe(ci.Drive)).Append(" · ").Append(CarIdentity.Safe(ci.Engine)).Append(" · </color>").Append(nos).Append("</size>");
        }

        static string BuildHud(float now, RCC_CarControllerV3 car)
        {
            try { return BuildHudInner(now, car); }
            catch (Exception e)
            {
                Warn("[c1ta] HUD build: " + e.GetBaseException().Message);
                return "<size=24><color=#FFFFFF>C1 TIME ATTACK</color></size>\n<size=22><color=#FFD166>" + Loc.T("HUD 读取中…", "Loading HUD…") + "</color></size>";
            }
        }

        static string BuildHudInner(float now, RCC_CarControllerV3 car)
        {
            bool flying = State.Mode == State.TaMode.Flying;
            CarIdentity ci = HudCar(car);
            CarRecord rec = HudRec(ci);
            if (!State.StartSet) return BuildWaitingHud(ci);
            if (!State.Timing && State.Finished) return BuildWmmtPanel(now, ci, rec, flying, true);
            if (!State.Timing) return BuildReadyPrompt(now, ci, rec, flying);
            return BuildWmmtPanel(now, ci, rec, flying, false);
        }

        static string BuildWaitingHud(CarIdentity ci)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<size=28><color=#5FE5FF>C1 TIME ATTACK</color></size>   <size=22><color=#FFD166>" + Loc.T("等待地图 / 起跑线未就绪", "Waiting for map / start line…") + "</color></size>");
            sb.AppendLine("<size=22><color=#D7E3EC>" + Loc.T("进 C1 地图后找青色光柱 / 地面发光条；按 ", "Enter C1 and look for the cyan pillar / glowing strip; press ") + State.KeyName(State.CaptureKey) + Loc.T(" 可取当前车位当起点", " to capture your position as the start line") + "</color></size>");
            sb.AppendLine();
            AppendCarBlock(sb, ci);
            return sb.ToString();
        }

        static string BuildReadyPrompt(float now, CarIdentity ci, CarRecord rec, bool flying)
        {
            string modeTag = flying ? Loc.T("飞行圈", "FLYING") : Loc.T("普通圈", "NORMAL");
            float carBest = rec != null ? rec.Best(flying) : -1f;
            var sb = new StringBuilder();
            sb.Append("<size=28><color=#5FE5FF>C1 TIME ATTACK</color></size>   ");
            sb.Append("<size=23><color=#FFD166>").Append(State.LoopInner ? Loc.T("内环", "INNER") : Loc.T("外环", "OUTER")).Append(" · ").Append(modeTag).Append("</color></size>");
            sb.Append("  <color=#9FB4C4>· " + Loc.T("闪大灯", "flash headlights") + "</color> <color=#FFFFFF>").Append(State.KeyName(State.FlashKey)).Append("</color> <color=#9FB4C4>" + Loc.T("起跑 · ", "to start · ") + "")
              .Append(State.AcStart ? Loc.T("AC 起跑线", "AC start line") : Loc.T("手动起跑线", "manual start line")).Append("</color>");
            sb.AppendLine();
            sb.Append("<size=22><color=#9FB4C4>" + Loc.T("当前车型最佳", "CAR BEST") + "</color> <color=").Append(carBest > 0f ? "#7CFF8A" : "#6E8394").Append(">").Append(Fmt.Wmmt(carBest)).Append("</color>");
            if (State.OutLap) sb.Append("   <color=#FFD166>OUT LAP ").Append(Fmt.Wmmt(now - State.OutStart)).Append(Loc.T("（不计成绩）", " (not scored)") + "</color>");
            else if (State.Armed) sb.Append("   <color=#FFD166>" + Loc.T("待发车：向前穿过起终点线开始计时", "Armed: cross the start line to begin timing") + "</color>");
            else if (State.FlashStart) sb.Append("   <color=#FFD166>" + Loc.T("在起跑线附近闪大灯起跑 · End 重置", "Flash L near the start line to start · End resets") + "</color>");
            sb.AppendLine("</size>");
            sb.AppendLine();
            AppendCarBlock(sb, ci);
            if (State.MsgUntil > now && !string.IsNullOrEmpty(State.MsgNow))
                sb.AppendLine("\n<size=22><color=#FFD166>" + CarIdentity.Safe(State.MsgNow) + "</color></size>");
            return sb.ToString();
        }

        static string BuildWmmtPanel(float now, CarIdentity ci, CarRecord rec, bool flying, bool result)
        {
            float cur = result ? State.Last : (now - State.LapStart);
            float carBest = rec != null ? rec.Best(flying) : -1f;
            float[] bs = rec != null ? rec.BestSectors(flying) : CarRecord.NewSectors();
            bool hasBest = carBest > 0f;
            float dtot = cur - carBest;

            float[] row = (result && Sectors.HasLast) ? Sectors.LastSplits : Sectors.Current;
            var sb = new StringBuilder();
            sb.AppendLine("<size=22><color=#5FE5FF>C1 TIME ATTACK</color>  <color=#FFD166>"
                + (State.LoopInner ? Loc.T("内环", "INNER") : Loc.T("外环", "OUTER")) + " · " + (flying ? Loc.T("飞行圈", "FLYING") : Loc.T("普通圈", "NORMAL")) + (result ? Loc.T(" · 已完赛", " · FINISHED") : "")
                + "</color></size>");
            sb.AppendLine("<mark=#3D4A56FF><size=26>  TOTAL TIME  </size></mark>");
            sb.AppendLine("<size=52><color=#FFFFFF>" + Fmt.Wmmt(cur) + "</color></size>");
            sb.AppendLine("<size=24><color=" + Dcol(dtot, hasBest) + ">" + Fmt.DeltaWmmt(dtot, hasBest) + "</color></size>");
            sb.AppendLine();
            sb.AppendLine("<mark=#3D4A56FF><size=26>  SECTION TIME  </size></mark>");
            for (int i = 0; i < 4; i++)
            {
                float st = row[i];
                bool have = st > 0f;
                bool hbs = bs[i] > 0f;
                float dd = st - bs[i];
                string tt = have ? Fmt.Wmmt(st) : "--'--\"---";
                sb.Append("<mark=#0E131AEE><size=29>  " + (i + 1) + "   " + tt + "  </size></mark>");
                sb.AppendLine();
                sb.Append("<size=21>     <color=" + Dcol(dd, hbs && have) + ">" + Fmt.DeltaWmmt(have ? dd : 0f, hbs && have) + "</color></size>");
                sb.AppendLine();
            }
            if (!result && Sectors.HasLast)
            {
                sb.Append("<size=20><color=#9FB4C4>" + Loc.T("上圈 ", "LAST ") + "</color><color=#C9D6E0>");
                for (int i = 0; i < 4; i++)
                {
                    if (i > 0) sb.Append("  ");
                    sb.Append(Fmt.Wmmt(Sectors.LastSplits[i]));
                }
                sb.AppendLine("</color></size>");
            }
            if (result)
                sb.AppendLine("<size=22><color=#7CFF8A>" + Loc.T("已完赛 · 计时已停 · 在起点按 L 重新起跑 / End 重置", "FINISHED · timer stopped · press L at the start to go again / End resets") + "</color></size>");
            else if (State.WaitStartCross)
                sb.AppendLine("<size=22><color=#FFD166>" + Loc.T("闪灯/倒回起跑线后：驶过起跑线开始正式计圈（当前为预备时间）", "After flashing / backing to the line: cross the start line to begin the official lap (time shown is a pre-lap)") + "</color></size>");
            else if (State.Timing && Sectors.NextGate == 0 && Sectors.Current[0] <= 0f && Sectors.Current[1] <= 0f && Sectors.Current[2] <= 0f)
                sb.AppendLine("<size=20><color=#8FA5B5>" + Loc.T("分段：过 S1 / S2 / S3 闸门后逐段填入（S4 = 完赛）", "Sectors: S1 / S2 / S3 fill in as you pass each gate (S4 = finish)") + "</color></size>");
            sb.AppendLine();
            AppendCarBlock(sb, ci);
            if (State.MsgUntil > now && !string.IsNullOrEmpty(State.MsgNow))
                sb.AppendLine("\n<size=22><color=#FFD166>" + CarIdentity.Safe(State.MsgNow) + "</color></size>");
            return sb.ToString();
        }

        static string BuildBadges(float now, RCC_CarControllerV3 car)
        {
            if (!State.Timing && !State.Finished) return "";
            bool flying = State.Mode == State.TaMode.Flying;
            CarIdentity ci = HudCar(car);
            CarRecord rec = HudRec(ci);
            float carBest = rec != null ? rec.Best(flying) : -1f;
            float allBest = Sectors.Preview ? carBest : Records.OverallBest(flying);
            float last = State.Last;
            var sb = new StringBuilder();
            sb.AppendLine("<mark=#2FBF58FF><color=#FFFFFF><size=23> " + Loc.T("全部车型最佳", "ALL CARS BEST") + " </size></color></mark>  <size=30><color=#FFFFFF>" + Fmt.Wmmt(allBest) + "</color></size>");
            sb.AppendLine("<mark=#8A45C8FF><color=#FFFFFF><size=23> " + Loc.T("当前车型最佳", "THIS CAR BEST") + " </size></color></mark>  <size=30><color=#FFFFFF>" + Fmt.Wmmt(carBest) + "</color></size>");
            sb.Append("<mark=#F08A24FF><color=#FFFFFF><size=23> " + Loc.T("上圈成绩", "LAST LAP") + " </size></color></mark>  <size=30><color=#FFFFFF>" + Fmt.Wmmt(last) + "</color></size>");
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ HUD

    internal static class Hud
    {
        internal enum Backend { None = 0, Tmp = 1, ImGui = 2 }

        // CJK 覆盖检测样本（都是 HUD 会用到的字）
        const string CjkSample = "未设置起跑点请按模式普通飞行圈当前上最佳成绩圈数重置会话计时开始"
            + "起跑线自动未找到扫描中手动取丢失重新场景车辆不了已记切到等待"
            + "地图加载环状根宽半";

        static Backend _backend = Backend.None;
        static bool _prepared;
        static int _prepareTries;
        static float _nextPrepare;
        static bool _useCjk = true;

        static GameObject _root;
        static GameObject _textGo;
        static TMPro.TextMeshProUGUI _tmp;
        static GameObject _badgesGo;
        static TMPro.TextMeshProUGUI _badgesTmp;
        static string _lastBadgesSet = "";
        static float _alpha = 1f;
        static TMPro.TMP_FontAsset _font;
        static Canvas _host;
        static bool _attached;
        static float _nextAttach;
        static int _attachTries;
        static string _lastSet = "";

        static Font _imFont;
        static GUIStyle _imStyle;
        static bool _imStyleReady;
        static bool _imFontTried;
        static string _text = "";

        static float _hudErrT;
        static bool _loggedBackend;
        static bool _loggedHost;

        // ---- 原生 StatusBanner 模式（默认）
        static bool _modeResolved;
        static bool _nativeMode;
        static float _nativeWarnT;
        static int _nativeFailCount;

        internal static bool UseCjk { get { return _useCjk; } }
        internal static bool HasText { get { return !string.IsNullOrEmpty(_text); } }

        /// <summary>当前是否由自绘 HUD 负责显示（HudMode=imgui 或 native 不可用回退）。</summary>
        internal static bool CustomActive { get { return _modeResolved && !_nativeMode; } }

        internal static string L(string cn, string en)
        {
            return (Loc.IsEn || !_useCjk) ? (en ?? cn) : cn;
        }

        internal static void Reset()
        {
            _backend = Backend.None;
            _prepared = false;
            _prepareTries = 0;
            _nextPrepare = 0f;
            _useCjk = true;
            _root = null;
            _textGo = null;
            _tmp = null;
            _badgesGo = null;
            _badgesTmp = null;
            _lastBadgesSet = "";
            _alpha = 1f;
            _font = null;
            _host = null;
            _attached = false;
            _attachTries = 0;
            _lastSet = "";
            _text = "";
            _modeResolved = false;
            _nativeMode = false;
            _nativeWarnT = 0f;
            _nativeFailCount = 0;
        }

        // -------- 后端选择 & 字体

        internal static void Prepare()
        {
            ResolveMode();
            if (_nativeMode) return; // 原生横幅模式：不创建任何自绘 HUD

            if (_prepared && _backend != Backend.None) return;
            if (_prepareTries >= 5) return;
            if (Time.unscaledTime < _nextPrepare) return;
            _prepareTries++;
            _nextPrepare = Time.unscaledTime + 3f;

            if (ResolveFont())
            {
                _backend = Backend.Tmp;
                _prepared = true;
                LogBackend("TMPro font=" + FontName() + " cjk=" + _useCjk);
                return;
            }

            EnsureImGuiFont();
            _backend = Backend.ImGui;
            _prepared = true;
            LogBackend("IMGUI (TMP font fallback) cjk=" + _useCjk);
        }

        static void ResolveMode()
        {
            if (_modeResolved) return;
            _modeResolved = true;
            string cfg = (Cfg.Str(Plugin.HudMode, "native") ?? "native").Trim().ToLowerInvariant();
            _nativeMode = cfg != "imgui";
            if (_nativeMode) LogBackend("NATIVE StatusBanner（游戏原生横幅）");
        }

        // -------- 原生横幅（PlanetJem.UI.StatusBanner）

        /// <summary>会话第一次穿线：显示 TIME TRIAL 开始横幅（StatusBannerId.TimeTrialStart）。</summary>
        internal static void BannerStart(string mainText, string subText)
        {
            BannerCore(mainText, subText, true);
        }

        /// <summary>每次过线成绩横幅（StatusBannerId.TimeTrialEnd）。</summary>
        internal static void BannerResult(string mainText, string subText)
        {
            BannerCore(mainText, subText, false);
        }

        /// <summary>状态提示横幅（StatusBannerId.Generic），例如起跑线就绪/地图未加载。</summary>
        internal static void BannerInfo(string mainText, string subText)
        {
            ResolveMode();
            if (!_nativeMode) return; // 自绘 HUD 模式下由常驻 HUD 行显示，不需要横幅
            try
            {
                if (PlanetJem.UI.StatusBanner.Instance == null)
                    throw new InvalidOperationException("StatusBanner.Instance is null");
                PlanetJem.UI.StatusBanner.Show(true, mainText, subText, PlanetJem.UI.StatusBannerId.Generic);
                _nativeFailCount = 0;
            }
            catch (Exception e)
            {
                // 状态提示横幅失败不算致命：不触发回退（成绩横幅失败两次才回退）
                if (Time.unscaledTime >= _nativeWarnT)
                {
                    _nativeWarnT = Time.unscaledTime + 5f;
                    try { Plugin.L?.LogWarning("[c1ta] StatusBanner 状态横幅调用失败: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        static void BannerCore(string mainText, string subText, bool startId)
        {
            ResolveMode();

            if (_nativeMode)
            {
                try
                {
                    if (PlanetJem.UI.StatusBanner.Instance == null)
                        throw new InvalidOperationException("StatusBanner.Instance is null");
                    PlanetJem.UI.StatusBanner.Show(true, mainText, subText,
                        startId ? PlanetJem.UI.StatusBannerId.TimeTrialStart
                                : PlanetJem.UI.StatusBannerId.TimeTrialEnd);
                    _nativeFailCount = 0;
                    return;
                }
                catch (Exception e) { NativeFail(e); }
            }

            // 回退：自绘 HUD 用临时消息行显示成绩
            State.Say(mainText + "   " + subText, mainText + "   " + subText, 3f);
        }

        static void NativeFail(Exception e)
        {
            _nativeFailCount++;
            if (_nativeFailCount < 2)
            {
                // 第一次失败先当作偶发（例如 UI 正在切换），下一条横幅再试；日志留痕
                if (Time.unscaledTime >= _nativeWarnT)
                {
                    _nativeWarnT = Time.unscaledTime + 5f;
                    try { Plugin.L?.LogWarning("[c1ta] StatusBanner 横幅调用失败（将重试一次）: " + e.GetBaseException().Message); } catch { }
                }
                return;
            }

            _nativeMode = false;
            _prepared = false;
            _backend = Backend.None;
            _prepareTries = 0;
            _nextPrepare = 0f;
            _loggedBackend = false; // 让回退后的自绘 HUD 后端日志可见

            if (Time.unscaledTime >= _nativeWarnT)
            {
                _nativeWarnT = Time.unscaledTime + 5f;
                try
                {
                    Plugin.L?.LogWarning("[c1ta] 原生 StatusBanner 不可用，回退自绘 HUD: "
                        + e.GetBaseException().Message);
                }
                catch { }
            }

            // 立刻准备自绘 HUD 并显示当前文本
            try { Prepare(); } catch { }
            try { Set(_text); } catch { }
        }

        static void LogBackend(string what)
        {
            if (_loggedBackend) return;
            _loggedBackend = true;
            try { Plugin.L?.LogInfo("[c1ta] HUD backend = " + what); } catch { }
        }

        static string FontName()
        {
            try { return _font != null ? (_font.name ?? "?") : "null"; } catch { return "?"; }
        }

        static bool HasCjk(TMPro.TMP_FontAsset f)
        {
            try { return f != null && f.HasCharacters(CjkSample); } catch { return false; }
        }

        static bool ResolveFont()
        {
            if (_font != null) return true;

            // 1) 游戏 HUD 已经在用的 TMP 字体（最稳，带材质/图集）
            try
            {
                var texts = Resources.FindObjectsOfTypeAll<TMPro.TMP_Text>();
                if (texts != null)
                {
                    for (int i = 0; i < texts.Length; i++)
                    {
                        TMPro.TMP_Text t = texts[i];
                        if (t == null) continue;
                        TMPro.TMP_FontAsset f = null;
                        try { f = t.font; } catch { }
                        if (f == null) continue;
                        if (HasCjk(f)) { _font = f; _useCjk = true; return true; }
                        if (_font == null) _font = f; // 先记一个拉丁字体候选
                    }
                }
            }
            catch { }

            // 2) 已加载的全部 TMP 字体资源里找支持中文的
            try
            {
                var fonts = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>();
                if (fonts != null)
                {
                    for (int i = 0; i < fonts.Length; i++)
                    {
                        TMPro.TMP_FontAsset f = fonts[i];
                        if (f == null) continue;
                        if (HasCjk(f)) { _font = f; _useCjk = true; return true; }
                        if (_font == null) _font = f;
                    }
                }
            }
            catch { }

            // 3) 用系统字体现场建动态 TMP 字体（中文优先）
            string[] families = new string[]
            {
                "Microsoft YaHei", "Microsoft YaHei UI", "SimHei",
                "Noto Sans CJK SC", "Noto Sans SC", "Arial Unicode MS"
            };
            for (int i = 0; i < families.Length; i++)
            {
                try
                {
                    TMPro.TMP_FontAsset fa = TMPro.TMP_FontAsset.CreateFontAsset(families[i], "Regular", 32);
                    if (fa != null) { _font = fa; _useCjk = true; return true; }
                }
                catch { }
            }

            // 4) Font.CreateDynamicFontFromOSFont -> TMP 动态字体
            try
            {
                Font os = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Microsoft YaHei", "SimHei", "Noto Sans CJK SC" }, 32);
                if (os != null)
                {
                    TMPro.TMP_FontAsset fa = TMPro.TMP_FontAsset.CreateFontAsset(os);
                    if (fa != null) { _font = fa; _useCjk = true; return true; }
                }
            }
            catch { }

            // 5) TMP 默认字体 / 任意已加载字体（可能没有中文，届时 HUD 用英文）
            try
            {
                TMPro.TMP_FontAsset fa = TMPro.TMP_Settings.defaultFontAsset;
                if (fa != null) { _font = fa; _useCjk = HasCjk(fa); return true; }
            }
            catch { }

            if (_font != null) { _useCjk = HasCjk(_font); return true; }
            return false;
        }

        static void EnsureImGuiFont()
        {
            if (_imFontTried) return;
            _imFontTried = true;
            try
            {
                _imFont = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Microsoft YaHei", "微软雅黑", "SimHei", "Noto Sans CJK SC", "Arial Unicode MS" }, 18);
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[c1ta] IMGUI 字体加载失败: " + e.GetBaseException().Message); } catch { }
            }
            _useCjk = _imFont != null;
        }

        // -------- 文本设置（逻辑侧 20Hz 调用）

        internal static void SetAlpha(float a)
        {
            try
            {
                a = Mathf.Clamp01(a);
                _alpha = a;
                if (_tmp != null && _tmp.gameObject != null) _tmp.alpha = a;
                if (_badgesTmp != null && _badgesTmp.gameObject != null) _badgesTmp.alpha = a;
            }
            catch { }
        }

        internal static void SetBadges(string text)
        {
            try
            {
                bool empty = string.IsNullOrEmpty(text);
                if (empty)
                {
                    if (_lastBadgesSet.Length != 0 || (_badgesGo != null && _badgesGo.activeSelf))
                    {
                        _lastBadgesSet = "";
                        if (_badgesTmp != null && _badgesTmp.gameObject != null)
                            try { _badgesTmp.text = ""; } catch { }
                        if (_badgesGo != null && _badgesGo.gameObject != null)
                            try { _badgesGo.SetActive(false); } catch { }
                    }
                    return;
                }
                if (_nativeMode) return;
                if (_badgesTmp == null || _badgesGo == null || _badgesGo.gameObject == null)
                {
                    if (!CreateTmp()) return;
                }
                if (_badgesTmp == null || _badgesGo == null) return;
                if (!string.Equals(_lastBadgesSet, text, StringComparison.Ordinal))
                {
                    _badgesTmp.text = text;
                    _lastBadgesSet = text;
                }
                if (!_badgesGo.activeSelf) _badgesGo.SetActive(true);
                _badgesTmp.alpha = _alpha;
                TryAttach();
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _hudErrT)
                {
                    _hudErrT = Time.unscaledTime + 10f;
                    try { Plugin.L?.LogWarning("[c1ta] HUD badges: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        internal static void Set(string text)
        {
            try
            {
                bool empty = string.IsNullOrEmpty(text);
                if (empty)
                {
                    if (_text.Length != 0)
                    {
                        _text = "";
                        if (_tmp != null && _tmp.gameObject != null)
                        {
                            try { _tmp.text = ""; } catch { }
                            if (_textGo != null && _textGo.gameObject != null)
                                try { _textGo.SetActive(false); } catch { }
                        }
                        _lastSet = "";
                    }
                    SetBadges("");
                    return;
                }

                _text = text;
                if (_nativeMode) return; // 原生横幅模式：不渲染自绘 HUD，只记下文本供回退时显示
                if (_backend == Backend.ImGui || _backend == Backend.None) return;

                if (_tmp == null || _tmp.gameObject == null)
                {
                    if (!CreateTmp())
                    {
                        _backend = Backend.ImGui;
                        EnsureImGuiFont();
                        LogBackend("IMGUI (TMP create failed)");
                        return;
                    }
                }

                if (_tmp != null && _tmp.gameObject != null)
                {
                    if (!string.Equals(_lastSet, text, StringComparison.Ordinal))
                    {
                        _tmp.text = text;
                        _lastSet = text;
                    }
                    if (_textGo != null && _textGo.gameObject != null && !_textGo.activeSelf)
                        _textGo.SetActive(true);
                    _tmp.alpha = _alpha;
                    TryAttach();
                }
            }
            catch (Exception e)
            {
                if (Time.unscaledTime >= _hudErrT)
                {
                    _hudErrT = Time.unscaledTime + 10f;
                    try { Plugin.L?.LogWarning("[c1ta] HUD: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        static bool CreateTmp()
        {
            try
            {
                if (_root == null || _root.gameObject == null)
                {
                    _root = new GameObject("RoninC1TA_HudCanvas");
                    UnityEngine.Object.DontDestroyOnLoad(_root);
                    // 先加 RectTransform 再加 Canvas（游戏自己的 UI 也是这个顺序）
                    _root.AddComponent<RectTransform>();
                    Canvas canvas = _root.AddComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = 32000;
                    // 直接设 Canvas.scaleFactor（CanvasScaler 在这个自建 Canvas 上没生效，实测仍为 1）。
                    canvas.scaleFactor = Mathf.Max(0.5f, Screen.height / 1080f);
                }

                if (_textGo == null || _textGo.gameObject == null)
                {
                    _textGo = new GameObject("RoninC1TA_HudText");
                    _textGo.transform.SetParent(_root.transform, false);
                    _textGo.AddComponent<RectTransform>();
                    _textGo.AddComponent<CanvasRenderer>();
                    _tmp = _textGo.AddComponent<TMPro.TextMeshProUGUI>();
                }

                RectTransform rt = _textGo.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0f, 1f);
                    rt.anchorMax = new Vector2(0f, 1f);
                    rt.pivot = new Vector2(0f, 1f);
                    rt.anchoredPosition = new Vector2(24f, -84f);
                    rt.sizeDelta = new Vector2(1220f, 780f);
                }

                _tmp.alignment = TMPro.TextAlignmentOptions.TopLeft;
                _tmp.fontSize = 24f;
                _tmp.color = Color.white;
                try { _tmp.richText = true; } catch { }
                try { _tmp.overflowMode = TMPro.TextOverflowModes.Overflow; } catch { }
                try { _tmp.lineSpacing = 2f; } catch { }
                try { _tmp.outlineWidth = 0.16f; _tmp.outlineColor = new Color32(0, 0, 0, 245); } catch { }
                try { _tmp.raycastTarget = false; } catch { }
                if (_font != null)
                {
                    _tmp.font = _font;
                    try { _tmp.fontSharedMaterial = _font.material; } catch { }
                }
                _tmp.text = "";
                _tmp.alpha = _alpha;
                _textGo.SetActive(false);

                if (_badgesGo == null || _badgesGo.gameObject == null)
                {
                    _badgesGo = new GameObject("RoninC1TA_HudBadges");
                    _badgesGo.transform.SetParent(_root.transform, false);
                    _badgesGo.AddComponent<RectTransform>();
                    _badgesGo.AddComponent<CanvasRenderer>();
                    _badgesTmp = _badgesGo.AddComponent<TMPro.TextMeshProUGUI>();
                }
                RectTransform brt = _badgesGo.GetComponent<RectTransform>();
                if (brt != null)
                {
                    brt.anchorMin = new Vector2(1f, 1f);
                    brt.anchorMax = new Vector2(1f, 1f);
                    brt.pivot = new Vector2(1f, 1f);
                    brt.anchoredPosition = new Vector2(-24f, -150f);
                    brt.sizeDelta = new Vector2(760f, 190f);
                }
                _badgesTmp.alignment = TMPro.TextAlignmentOptions.TopRight;
                _badgesTmp.fontSize = 24f;
                _badgesTmp.color = Color.white;
                try { _badgesTmp.richText = true; } catch { }
                try { _badgesTmp.overflowMode = TMPro.TextOverflowModes.Overflow; } catch { }
                try { _badgesTmp.lineSpacing = 2f; } catch { }
                try { _badgesTmp.outlineWidth = 0.16f; _badgesTmp.outlineColor = new Color32(0, 0, 0, 245); } catch { }
                try { _badgesTmp.raycastTarget = false; } catch { }
                if (_font != null)
                {
                    _badgesTmp.font = _font;
                    try { _badgesTmp.fontSharedMaterial = _font.material; } catch { }
                }
                _badgesTmp.text = "";
                _badgesTmp.alpha = _alpha;
                _badgesGo.SetActive(false);

                try { Plugin.L?.LogInfo("[c1ta] TMP HUD created (own canvas) font=" + FontName() + " cjk=" + _useCjk); } catch { }
                return true;
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[c1ta] TMP HUD create failed: " + e.GetBaseException().Message); } catch { }
                return false;
            }
        }

        static void TryAttach()
        {
            // 主 HUD 与右上记录条都固定在我们自己的 ScreenSpaceOverlay Canvas 上（sortingOrder=32000）。
            // 不再把文本搬到游戏 UIRoot/RoninLoadingUI：那些 Canvas 的矩形/缩放不稳定，进 C1 后会被裁掉/移出屏幕。
            if (!_loggedHost && _root != null)
            {
                _loggedHost = true;
                try { Canvas c8 = _root.GetComponent<Canvas>(); Plugin.L?.LogInfo("[c1ta] HUD on own overlay canvas (screen=" + Screen.width + "x" + Screen.height + " scale=" + (c8 != null ? c8.scaleFactor.ToString("F2", CultureInfo.InvariantCulture) : "?") + ")"); } catch { }
            }
            _attached = true;
        }

        // -------- IMGUI 兜底 HUD（在自建 ImguiDrawer 的 OnGUI 里画）

        internal static void DrawImGui()
        {
            if (_backend != Backend.ImGui) return;
            string text = _text;
            if (string.IsNullOrEmpty(text)) return;

            try
            {
                if (!_imStyleReady)
                {
                    _imStyleReady = true;
                    EnsureImGuiFont();
                    _imStyle = new GUIStyle(GUI.skin.label);
                    _imStyle.fontSize = 18;
                    _imStyle.alignment = TextAnchor.MiddleCenter;
                    _imStyle.wordWrap = false;
                    if (_imFont != null) _imStyle.font = _imFont;
                    _imStyle.normal.textColor = Color.white;
                }

                float w = Mathf.Min(Screen.width - 40f, 1600f);
                Rect r = new Rect((Screen.width - w) * 0.5f, 12f, w, 46f);
                GUI.Box(r, "");
                GUI.Label(r, text, _imStyle);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ tick 宿主（AZX-safe）

    internal static class TickHost
    {
        static GameObject _go;
        static PlanetJem.Debugging.ImguiDrawer _drawer;
        static int _lastTickFrame = -1;
        static int _nextInitTryFrame = -1;
        static int _lastInitTryFrame = -1;
        static bool _readyLogged;
        static bool _errLogged;

        internal static void Install()
        {
            try
            {
                Harmony.CreateAndPatchAll(typeof(ImguiTickPatch), Plugin.Guid);
                try { Plugin.L?.LogInfo("[c1ta] tick host: patched PlanetJem.Debugging.ImguiDrawer.OnGUI (AZX-safe; GodConstant.Update NOT patched)"); } catch { }
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogError("[c1ta] patch ImguiDrawer.OnGUI failed: " + e.GetBaseException().Message); } catch { }
            }

            try
            {
                Harmony.CreateAndPatchAll(typeof(MusicTickFallbackPatch), Plugin.Guid);
                try { Plugin.L?.LogInfo("[c1ta] tick fallback: patched PlanetJem.Audio.MusicPlayer.Update"); } catch { }
            }
            catch (Exception e)
            {
                try { Plugin.L?.LogWarning("[c1ta] patch MusicPlayer.Update failed: " + e.GetBaseException().Message); } catch { }
            }

            try { EnsureHost(); } catch { }
        }

        static void EnsureHost()
        {
            if (_drawer != null) return;
            try
            {
                int frame = Time.frameCount;
                if (frame < _nextInitTryFrame || frame == _lastInitTryFrame) return;
                _lastInitTryFrame = frame;

                _go = new GameObject("RoninC1TA_TickHost");
                UnityEngine.Object.DontDestroyOnLoad(_go);
                var comp = _go.AddComponent(Il2CppType.Of<PlanetJem.Debugging.ImguiDrawer>());
                _drawer = comp != null ? comp.TryCast<PlanetJem.Debugging.ImguiDrawer>() : null;
                if (_drawer != null)
                {
                    try { _drawer.enabled = true; } catch { }
                    if (!_readyLogged)
                    {
                        _readyLogged = true;
                        try { Plugin.L?.LogInfo("[c1ta] tick host ready: own ImguiDrawer (frameCount dedupe)"); } catch { }
                    }
                }
                else
                {
                    _nextInitTryFrame = frame + 300;
                }
            }
            catch (Exception e)
            {
                _nextInitTryFrame = Time.frameCount + 300;
                if (!_errLogged)
                {
                    _errLogged = true;
                    try { Plugin.L?.LogWarning("[c1ta] tick host create failed: " + e.GetBaseException().Message); } catch { }
                }
            }
        }

        internal static bool IsOurs(PlanetJem.Debugging.ImguiDrawer inst)
        {
            try { return inst != null && _drawer != null && inst.Pointer == _drawer.Pointer; }
            catch { return false; }
        }

        internal static void TickOnce()
        {
            try
            {
                if (_drawer == null) EnsureHost();
                int frame = Time.frameCount;
                if (frame == _lastTickFrame) return;
                _lastTickFrame = frame;
                Logic.Tick();
            }
            catch (Exception e) { Logic.Warn("[c1ta] tick host: " + e.GetBaseException().Message); }
        }
    }

    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    internal static class ImguiTickPatch
    {
        static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
        {
            try
            {
                bool ours = TickHost.IsOurs(__instance);
                TickHost.TickOnce();
                if (ours)
                {
                    Hud.DrawImGui();
                    return false; // 自建 drawer 没有向游戏注册绘制队列，跳过原生 OnGUI
                }
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlanetJem.Audio.MusicPlayer), "Update")]
    internal static class MusicTickFallbackPatch
    {
        static void Prefix()
        {
            try { TickHost.TickOnce(); } catch { }
        }
    }

    /// <summary>AC C1 Outer Loop 赛道线：从起终点线向后(反行车方向)每 5m 一个点，相对起点的本地偏移(dm)。</summary>
    internal static class Path
    {
        internal const float StepM = 5f;
        internal static readonly short[] BackDm = new short[]
        {
            
            1,4,-10,
            50,6,-10,
            100,9,-11,
            150,11,-12,
            200,13,-14,
            250,16,-16,
            300,18,-19,
            350,20,-23,
            400,22,-28,
            449,25,-34,
            499,27,-41,
            548,29,-50,
            597,31,-60,
            645,33,-71,
            694,35,-84,
            742,37,-98,
            789,39,-113,
            836,42,-130,
            882,44,-149,
            928,46,-170,
            972,48,-192,
            1016,50,-217,
            1058,52,-244,
            1099,54,-272,
            1139,56,-303,
            1177,58,-335,
            1213,59,-369,
            1248,60,-405,
            1282,60,-442,
            1313,61,-481,
            1343,61,-521,
            1371,61,-562,
            1398,61,-604,
            1423,61,-648,
            1446,61,-692,
            1468,61,-737,
            1488,60,-783,
            1506,60,-829,
            1523,60,-877,
            1537,60,-924,
            1550,60,-973,
            1561,60,-1021,
            1571,60,-1071,
            1579,60,-1120,
            1587,60,-1169,
            1594,60,-1219,
            1600,60,-1268,
            1605,59,-1318,
            1609,59,-1368,
            1613,58,-1418,
            1614,57,-1468,
            1615,55,-1518,
            1616,54,-1568,
            1616,53,-1618,
            1616,52,-1668,
            1616,51,-1718,
            1616,49,-1768,
            1616,48,-1818,
            1616,47,-1868,
            1616,46,-1918,
            1616,45,-1968,
            1616,44,-2018,
            1616,42,-2068,
            1616,41,-2118,
            1616,40,-2168,
            1616,39,-2218,
            1617,38,-2268,
            1617,36,-2318,
            1618,35,-2367,
            1618,33,-2417,
            1618,32,-2467,
            1619,30,-2517,
            1619,28,-2567,
            1620,26,-2617,
            1621,24,-2667,
            1621,23,-2717,
            1622,21,-2767,
            1623,19,-2817,
            1624,17,-2867,
            1625,15,-2917,
            1625,13,-2967,
            1626,11,-3017,
            1626,9,-3067,
            1626,7,-3117,
            1626,5,-3167,
            1625,3,-3217,
            1625,1,-3267,
            1625,-1,-3317,
            1625,-3,-3367,
            1624,-5,-3417,
            1624,-6,-3467,
            1625,-8,-3517,
            1625,-9,-3567,
            1625,-10,-3617,
            1625,-11,-3667,
            1626,-11,-3717,
            1626,-11,-3767,
            1626,-11,-3817,
            1626,-11,-3867,
            1626,-11,-3917,
            1626,-11,-3967,
            1625,-11,-4017,
            1625,-11,-4067,
            1624,-12,-4117,
            1624,-12,-4167,
            1624,-12,-4217,
            1624,-12,-4267,
            1624,-13,-4317,
            1624,-13,-4367,
            1624,-13,-4417,
            1624,-13,-4467,
            1624,-14,-4517,
            1624,-14,-4567,
            1623,-14,-4617,
            1623,-15,-4667,
            1623,-15,-4717,
            1623,-15,-4767,
            1623,-15,-4817,
            1623,-16,-4867,
            1624,-16,-4917,
            1624,-16,-4967,
            1625,-16,-5017,
            1625,-16,-5067,
            1626,-16,-5117,
            1626,-16,-5167,
            1627,-16,-5217,
            1628,-15,-5267,
            1628,-15,-5317,
            1629,-15,-5367,
            1629,-14,-5417,
            1630,-14,-5467,
            1630,-14,-5517,
            1631,-13,-5567,
            1632,-13,-5617,
            1632,-13,-5666,
            1633,-12,-5716,
            1633,-12,-5766,
            1634,-12,-5816,
            1634,-11,-5866,
            1635,-11,-5916,
            1635,-11,-5966
        
        };

        /// <summary>沿赛道线从起点向后(反行车方向) meters 米的本地偏移；无数据时返回向量式回退。</summary>
        internal static Vector3 LocalOffsetAtBack(float meters, Vector3 fallbackFwd)
        {
            int n = BackDm.Length / 3;
            if (n < 2) return -fallbackFwd * meters;
            if (meters <= 0f) meters = 0f;
            float maxM = (n - 1) * StepM;
            if (meters > maxM) meters = maxM;
            float t = meters / StepM;
            int i = Mathf.Clamp((int)t, 0, n - 2);
            float f = t - i;
            Vector3 a = new Vector3(BackDm[i*3] / 10f, BackDm[i*3+1] / 10f, BackDm[i*3+2] / 10f);
            Vector3 b = new Vector3(BackDm[(i+1)*3] / 10f, BackDm[(i+1)*3+1] / 10f, BackDm[(i+1)*3+2] / 10f);
            return Vector3.Lerp(a, b, f);
        }
    }

    /// <summary>供 Ronin Menu UI 调用的菜单 API（F3 地图页 "C1 计时赛模式" 那一行）。</summary>
    public static class MenuApi
    {
        /// <summary>UI language shared with Ronin Menu UI: "zh" or "en".</summary>
        public static string GetLanguage()
        {
            return Loc.IsEn ? "en" : "zh";
        }

        public static void SetLanguage(string lang)
        {
            try { Loc.Set(lang); Plugin.L?.LogInfo("[c1ta] language -> " + (Loc.IsEn ? "en" : "zh")); } catch { }
        }

        public static string GetModeText()
        {
            try { return State.Mode == State.TaMode.Normal ? Loc.T("普通圈", "Normal") : Loc.T("飞行圈", "Flying"); }
            catch { return Loc.T("未知", "Unknown"); }
        }

        public static string ToggleMode()
        {
            try { State.ToggleMode(); } catch { }
            return GetModeText();
        }

        public static string SetMode(string m)
        {
            try
            {
                bool fly = m != null && (m.ToLowerInvariant().StartsWith("f") || m.Contains("飞"));
                State.Mode = fly ? State.TaMode.Flying : State.TaMode.Normal;
                if (Plugin.Mode != null) Plugin.Mode.Value = fly ? "flying" : "normal";
            }
            catch { }
            return GetModeText();
        }

        public static string GetStatus()
        {
            string s = (State.LoopInner ? Loc.T("内环", "Inner") : Loc.T("外环", "Outer")) + " · " + (State.Mode == State.TaMode.Flying ? Loc.T("飞行圈", "Flying") : Loc.T("普通圈", "Normal"));
            if (State.Timing) s += State.WaitStartCross ? Loc.T(" · 待正式穿线", " · waiting for line") : Loc.T(" · 计时中", " · timing");
            else if (State.Finished) s += Loc.T(" · 已完赛", " · finished");
            return s;
        }

        public static string ToggleTaMode()
        {
            try
            {
                State.ToggleMode();
                return GetStatus();
            }
            catch (Exception e) { return Loc.T("切换模式失败: ", "Mode toggle failed: ") + e.GetBaseException().Message; }
        }

        /// <summary>菜单 C1TA 页：1=内环 2=外环。切换独立记录/分段，并立刻把车放到对应起跑线后 8m。</summary>
        public static string SelectLoop(string which)
        {
            return Logic.SelectLoop(which);
        }

        /// <summary>切换模式并把玩家车传送到起跑线：普通圈=起点，飞行圈=起点前 550m（仅 C1 地图有效）。</summary>
        public static string SetModeAndTeleport(string m)
        {
            try
            {
                bool fly = m != null && (m.ToLowerInvariant().StartsWith("f") || m.Contains("飞"));
                State.Mode = fly ? State.TaMode.Flying : State.TaMode.Normal;
                if (Plugin.Mode != null) Plugin.Mode.Value = fly ? "flying" : "normal";

                // 找地图根（每次都用当前实例，避免 FloatingOrigin/地图重定位后旧坐标过期）
                GameObject root = null;
                try { root = GameObject.Find(Cfg.Str(Plugin.MapRootName, "RoninFukuokaRoam")); } catch { }
                if (root == null) return Loc.T("当前不是 C1 地图（未找到地图根）", "Not in the C1 map (map root not found)");
                Transform rt = root.transform;

                GodConstant gc = GodConstant.Instance;
                RCC_CarControllerV3 car = gc != null ? gc.playerCar : null;
                if (car == null) return Loc.T("找不到玩家车", "Player car not found");

                // 普通圈 -> AC_TIME_0 起终点线；飞行圈 -> AC_HOTLAP_START_0 发车点（线前约 640m）
                Vector3 localPos = fly ? State.LocalHotlap : State.LocalStart;
                Vector3 localDir = fly ? (State.LocalStart - State.LocalHotlap) : State.LocalFwd;
                localDir.y = 0f;
                if (localDir.sqrMagnitude < 1e-4f) localDir = State.LocalFwd;
                localDir.Normalize();

                Vector3 target = rt.position + rt.rotation * localPos + new Vector3(0f, 0.5f, 0f);
                Vector3 dirWorld = rt.rotation * localDir;
                dirWorld.y = 0f;
                if (dirWorld.sqrMagnitude < 1e-4f) dirWorld = State.Fwd;
                dirWorld.Normalize();
                Quaternion rot = Quaternion.LookRotation(dirWorld, Vector3.up);

                try { car.transform.position = target; car.transform.rotation = rot; } catch { }
                try
                {
                    Rigidbody rb = car.rigid;
                    if (rb != null)
                    {
                        rb.position = target;
                        rb.rotation = rot;
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                }
                catch { }

                try
                {
                    State.Timing = false;
                    State.WaitStartCross = false;
                    State.OutLap = false;
                    State.Armed = false;
                    State.Laps = 0;
                    State.LapStart = 0f;
                    State.OutStart = 0f;
                    Crossing.ResetPrev();
                    try { Sectors.AbortLap(); } catch { }
                }
                catch { }

                try { Plugin.L?.LogInfo("[c1ta] teleport(T A start) -> " + Fmt.Vec3(target) + " mode=" + (fly ? "flying" : "normal")); } catch { }
                try { Hud.BannerInfo("C1 TIME ATTACK", fly ? Loc.T("已到 AC TA 发车点：闪大灯 L 后向前约 640m 穿过计时线开始计时", "At the AC TA start — flash L, then cross the timing line about 640 m ahead") : Loc.T("已到起终点线：闪大灯 L 起跑", "At the start/finish line — flash L to start")); } catch { }
                return fly
                    ? Loc.T("飞行圈：已传送到 AC 圈速挑战赛发车点（计时线前约 640m）——闪大灯 L 后穿过起终点线开始计时", "Flying: teleported to the AC TA start (~640 m before the timing line) — flash L, then cross the line to start")
                    : Loc.T("普通圈：已传送到 AC 起终点线——闪大灯 L 起跑", "Normal: teleported to the AC start/finish line — flash L to start");

            }
            catch (System.Exception e) { return Loc.T("传送失败: ", "Teleport failed: ") + e.Message; }
        }
    }

}
