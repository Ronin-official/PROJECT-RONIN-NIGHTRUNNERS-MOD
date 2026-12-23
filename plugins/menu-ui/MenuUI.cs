using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Ronin.MenuUI;

/// <summary>
/// 统一控制菜单：
///   F2 = 插件开关（数字键 1-9 / 0 翻页）
///   F3 = 地图切换（数字键 1-4：福冈/阪神/C1/卸载，8/9 回起点/安全点）
///   F4 = 天空切换（数字键 1-4：日落/阴天/白天/关闭）
/// 通过游戏自带的 ImguiDrawer.OnGUI 绘制，避免创建 MonoBehaviour 子类。
/// </summary>
[BepInPlugin(Guid, "Ronin Menu UI", "0.5.0")]
public class Plugin : BasePlugin
{
    public const string Guid = "ronin.menuui";
    public static ManualLogSource L;
    public static ConfigEntry<string> MenuKey;
    public static ConfigEntry<string> MapKey;
    public static ConfigEntry<string> SkyKey;

    public override void Load()
    {
        L = Log;
        try
        {
            MenuKey = Config.Bind("Keys", "MenuKey", "F2", "Main menu (plugin toggles)");
            MapKey = Config.Bind("Keys", "MapKey", "F3", "Map menu");
            SkyKey = Config.Bind("Keys", "SkyKey", "F4", "Sky menu");
            // 注意：不再 hook GodConstant.Update（AZX 用 MinHook 占了它，双 detour 会崩）。
            // 每帧输入改在 ImguiDrawer.OnGUI 的 Prefix 里驱动，见 OnGuiPatch。
            Harmony.CreateAndPatchAll(typeof(OnGuiPatch), Guid);
            L.LogInfo("[menuui] loaded: F2 plugins / F3 map (incl. C1TA page) / F4 sky");
        }
        catch (Exception e) { L.LogError("[menuui] load: " + e); }
    }

    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    internal static class OnGuiPatch
    {
        // OnGUI 一帧会因 Layout/Repaint/输入事件被调用多次，用 frameCount 保证 Tick 每帧只跑一次。
        static int _lastTickFrame = -1;

        static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
        {
            try
            {
                if (Menu.IsOurs(__instance))
                {
                    int frame = Time.frameCount;
                    if (frame != _lastTickFrame)
                    {
                        _lastTickFrame = frame;
                        Menu.Tick();
                    }
                    if (Menu.IsOpen) Menu.Draw();
                    return false;
                }
            }
            catch { }
            return true;
        }
    }
}

internal static class Menu
{
    const int PagePlugins = 0, PageMap = 1, PageSky = 2, PageC1TA = 3;

    // ---- UI language (zh / en), persisted in BepInEx\config\ronin.language.txt ----
    static string _lang = "zh";
    static string LangFile => Path.Combine(Paths.BepInExRootPath, "config", "ronin.language.txt");
    static bool En => string.Equals(_lang, "en", StringComparison.OrdinalIgnoreCase);
    static string L(string zh, string en) => En ? en : zh;

    static void LoadLanguage()
    {
        try
        {
            if (File.Exists(LangFile))
            {
                string s = (File.ReadAllText(LangFile) ?? "").Trim().ToLowerInvariant();
                _lang = s.StartsWith("en") ? "en" : "zh";
            }
        }
        catch { _lang = "zh"; }
    }

    static void SaveLanguage()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LangFile));
            File.WriteAllText(LangFile, _lang + Environment.NewLine);
            Plugin.L.LogInfo("[menuui] language saved: " + _lang + " -> " + LangFile);
        }
        catch (Exception e) { Plugin.L.LogWarning("[menuui] language save failed: " + e.Message); }
    }

    static void SyncC1TALanguage()
    {
        try { InvokeStatic("Ronin.C1TA", "Ronin.C1TA.MenuApi", "SetLanguage", _lang); } catch { }
    }

    static void ToggleLanguage()
    {
        _lang = En ? "zh" : "en";
        Plugin.L.LogInfo("[menuui] ToggleLanguage -> " + _lang);
        SaveLanguage();
        SyncC1TALanguage();
        _status = L("界面语言：中文", "UI language: English");
    }

    static GameObject _go;
    static PlanetJem.Debugging.ImguiDrawer _ui;
    static bool _inited;
    static bool _open;
    static int _page = PagePlugins;
    static int _plugPage;          // 0/1
    static string _status = "";
    static Font _font;
    static GUIStyle _row, _hdr, _small, _big, _tiny;
    static Texture2D _bg;
    static bool _bgTried;
    static bool _bgErrLogged;
    static GUIStyle _bgStyle;
    static int _bgMode = 4;
    static bool _bgOkLogged;

    static readonly (string File, string Zh, string En)[] Plugins =
    {
        ("ronin.nodirt.cfg",               "车身不沾灰", "No dirt"),
        ("ronin.nrnoplate.cfg",            "隐藏前车牌", "Hide front plate"),
        ("ronin.backfire338.cfg",          "排气回火", "Exhaust backfire"),
        ("ronin.downforce338.cfg",         "下压力", "Downforce"),
        ("ronin.nrengineheatskip.cfg",     "引擎过热跳过", "Skip engine heat"),
        ("ronin.nrparkcar.cfg",            "移除路边停车", "Remove parked cars"),
        ("ronin.nrpermanentsunset338.cfg", "天空模式", "Sky mode"),
        ("ronin.nrrealnameslite.cfg",      "真实车名", "Real car names"),
        ("ronin.nrwidetires.cfg",          "宽胎", "Wide tires"),
        ("ronin.optimizer.cfg",            "性能优化", "Optimizer"),
        ("ronin.nrsolorace.cfg",           "单人赛事", "Solo races"),
        ("ronin.nrnoattack.cfg",           "无遭遇攻击", "No random attacks"),
        ("ronin.nrlogbackup.cfg",          "日志备份", "Log backup"),
        ("ronin.nrrain.cfg",               "夜雨", "Night rain"),
    };

    static readonly (string Cfg, string Zh, string En)[] Maps =
    {
        ("ronin.fukuokaroam.fukuoka.cfg", "福冈 Wangan", "Fukuoka Wangan"),
        ("ronin.fukuokaroam.kobe.cfg",    "阪神高速", "Hanshin Expressway"),
        ("ronin.fukuokaroam.c1.cfg",      "C1 环状线", "C1 Shutoko Loop"),
    };

    static readonly (int Mode, string Zh, string En)[] Skies =
    {
        (1, "原版日落", "Vanilla sunset"),
        (2, "阴天", "Overcast"),
        (3, "白天", "Daytime"),
        (0, "关闭天空模式", "Sky mode off"),
    };

    static readonly string[] HotkeyHelp =
    {
        "Hotkeys outside menu: F6 night-rain panel   F9 reload rain   F10 paint UV   Numpad- load/unload map",
        "In menu (number keys): hide plate / downforce / engine heat / backfire / optimizer / sky / map start / safe point",
        "Map page: - or F6 -> C1TA page | C1TA page: 1=Inner 2=Outer 0=Normal/Flying (1/2 teleports to start)",
        "In menu: U = export paint UV; G = load/unload R35 shell (or use the bottom buttons)",
    };

    static string CfgDir => Path.Combine(Paths.BepInExRootPath, "config");
    static string GameRoot => Path.GetFullPath(Path.Combine(Paths.BepInExRootPath, ".."));

    // ---------------- 初始化 / 输入 ----------------
    public static bool IsOpen => _open;

    public static bool IsOurs(PlanetJem.Debugging.ImguiDrawer inst)
    {
        if (!_inited) Init();
        try { return inst != null && _ui != null && inst.Pointer == _ui.Pointer; }
        catch { return false; }
    }

    static void Init()
    {
        try
        {
            LoadLanguage();
            _go = new GameObject("RoninMenuUI");
            UnityEngine.Object.DontDestroyOnLoad(_go);
            var comp = _go.AddComponent(Il2CppType.Of<PlanetJem.Debugging.ImguiDrawer>());
            _ui = comp?.TryCast<PlanetJem.Debugging.ImguiDrawer>();
            _inited = _ui != null;
            Plugin.L.LogInfo("[menuui] ImguiDrawer created: " + _inited + " lang=" + _lang);
            SyncC1TALanguage();
        }
        catch (Exception e)
        {
            _inited = true;
            Plugin.L.LogError("[menuui] init: " + e);
        }
    }

    static KeyCode ParseKey(string s, KeyCode def)
    {
        try { return (KeyCode)Enum.Parse(typeof(KeyCode), s, true); } catch { return def; }
    }

        public static void Tick()
        {
            if (!_inited) Init();
            if (_ui == null) return;
            if (Input.GetKeyDown(ParseKey(Plugin.MenuKey.Value, KeyCode.F2))) OpenPage(PagePlugins);
        else if (Input.GetKeyDown(ParseKey(Plugin.MapKey.Value, KeyCode.F3))) OpenPage(PageMap);
        else if (Input.GetKeyDown(ParseKey(Plugin.SkyKey.Value, KeyCode.F4))) OpenPage(PageSky);

        if (!_open) return;
        for (int i = 1; i <= 9; i++)
            if (Input.GetKeyDown(KeyCode.Alpha0 + i)) { HandleNumber(i); break; }
        if (Input.GetKeyDown(KeyCode.Alpha0)) HandleNumber(0);
        if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.F6))
        {
            if (_page == PageMap) { _page = PageC1TA; _status = L("C1TA 页：1=内环 2=外环 0=普通/飞行圈，- 返回地图页", "C1TA page: 1=Inner 2=Outer 0=Normal/Flying, - returns to map page"); }
            else if (_page == PageC1TA) { _page = PageMap; _status = L("地图页：- 或 F6 翻到 C1TA 页", "Map page: - or F6 opens the C1TA page"); }
        }
        if (Input.GetKeyDown(KeyCode.U)) ExportUv();
        if (Input.GetKeyDown(KeyCode.G)) ToggleCarShell();
        if (Input.GetKeyDown(KeyCode.Escape)) CloseMenu();
    }

    static void OpenPage(int page)
    {
        if (_open && _page == page) { _open = false; }
        else { _open = true; _page = page; }
        try { Cursor.visible = _open; Cursor.lockState = _open ? CursorLockMode.None : CursorLockMode.Locked; } catch { }
    }

    static void HandleNumber(int n)
    {
        try
        {
            if (_page == PagePlugins)
            {
                if (n == 0) { _plugPage = _plugPage == 0 ? 1 : 0; return; }
                int idx = _plugPage * 9 + (n - 1);
                if (idx >= 0 && idx < Plugins.Length) TogglePlugin(Plugins[idx].File);
            }
            else if (_page == PageMap)
            {
                if (n >= 1 && n <= Maps.Length) SwitchMap(Maps[n - 1].Cfg);
                else if (n == 4) TogglePrologueMap();
                else if (n == 8) MapResetStart();
                else if (n == 9) MapQuickReset();
                else if (n == 0) MapUnload();
            }
            else if (_page == PageSky)
            {
                if (n >= 1 && n <= Skies.Length) SetSky(Skies[n - 1].Mode);
                else if (n == 0) SetSky(0);
            }
            else if (_page == PageC1TA)
            {
                if (n == 1) SelectC1Loop("inner");
                else if (n == 2) SelectC1Loop("outer");
                else if (n == 0) ToggleC1Mode();
            }
        }
        catch (Exception e) { Plugin.L.LogError("[menuui] key: " + e.Message); }
    }

    // ---------------- 配置 ----------------
    static (string section, string key, bool cur) FindEnabled(string path)
    {
        bool cur = false;
        try
        {
            if (!File.Exists(path)) return ("General", "Enabled", false);
            string section = "General";
            foreach (var line in File.ReadAllLines(path))
            {
                var t = line.Trim();
                if (t.StartsWith("[") && t.EndsWith("]")) { section = t.Substring(1, t.Length - 2); continue; }
                if (t.StartsWith("Enabled"))
                {
                    int eq = t.IndexOf('=');
                    if (eq > 0) { cur = t.Substring(eq + 1).Trim().Equals("true", StringComparison.OrdinalIgnoreCase); return (section, "Enabled", cur); }
                }
            }
            return (section, "Enabled", false);
        }
        catch { return ("General", "Enabled", false); }
    }

    static void TogglePlugin(string file)
    {
        try
        {
            var path = Path.Combine(CfgDir, file);
            var (section, key, cur) = FindEnabled(path);
            var cfg = new ConfigFile(path, true);
            var entry = cfg.Bind<bool>(section, key, true, "");
            entry.Value = !cur;
            cfg.Save();
            _status = file + " -> " + (entry.Value ? L("开启", "ON") : L("关闭", "OFF"));
        }
        catch (Exception e) { _status = L("切换失败: ", "Toggle failed: ") + e.Message; }
    }

    // ---------------- 地图 ----------------
    static Type FindType(string assemblyName, string typeName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!asm.GetName().Name.Equals(assemblyName, StringComparison.OrdinalIgnoreCase)) continue;
            var t = asm.GetType(typeName, false);
            if (t != null) return t;
        }
        return null;
    }

    static object InvokeStatic(string asm, string type, string method, params object[] args)
    {
        var t = FindType(asm, type);
        if (t == null) throw new Exception("Type not found: " + type);
        var m = t.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (m == null) throw new Exception("Method not found: " + method);
        return m.Invoke(null, args);
    }

    static void SwitchMap(string cfgFile)
    {
        try
        {
            var tpl = Path.Combine(CfgDir, cfgFile);
            var ret = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "Switch", tpl);
            _status = Convert.ToString(ret);
            Plugin.L.LogInfo("[menuui] SwitchMap: " + _status);
            // C1TA places the car at the start line once the map has built. Leaving this menu
            // open during that load could leave the car dropping through the map until the
            // menu got closed (Surano's report). Close it as soon as a map switch is accepted.
            if (_status != null && (_status.StartsWith("Switched to", StringComparison.OrdinalIgnoreCase)
                || _status.StartsWith("已切换", StringComparison.Ordinal)))
            {
                Plugin.L.LogInfo("[menuui] SwitchMap accepted -> closing map menu");
                CloseMenu();
            }
        }
        catch (Exception e) { _status = L("切图失败: ", "Map switch failed: ") + e.Message; Plugin.L.LogError("[menuui] map: " + e); }
    }

    static void MapResetStart()
    {
        try { var r = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "ResetStart"); _status = r != null && r.ToString().Contains("No map") ? L("未加载地图", "No map loaded") : L("已回到地图起点", "Back at map start"); }
        catch (Exception e) { _status = L("回起点失败: ", "Reset start failed: ") + e.Message; }
    }

    static void MapQuickReset()
    {
        try { var r = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "QuickReset"); _status = r != null && r.ToString().Contains("No map") ? L("未加载地图", "No map loaded") : L("已回到安全点", "Back at safe point"); }
        catch (Exception e) { _status = L("回安全点失败: ", "Safe point failed: ") + e.Message; }
    }

    /// <summary>序章地图（PrologueMap AZX 模组）：向其游戏窗口发送 F12 切换（Haruna <-> 东京 C1）；F5 是 PhotoStudio 白棚，F11 是 NightBoost 性能面板。</summary>
    static void TogglePrologueMap()
    {
        try
        {
            IntPtr hwnd = NativeMethods.FindWindowW("UnityWndClass", null);
            if (hwnd == IntPtr.Zero) hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) { _status = L("序章地图：找不到游戏窗口", "Prologue map: game window not found"); return; }
            IntPtr vk = new IntPtr(0x7B); // F12（F5=PhotoStudio 白棚，F11=NightBoost 面板）
            NativeMethods.PostMessageW(hwnd, 0x0100, vk, new IntPtr(0x00000001L));
            NativeMethods.PostMessageW(hwnd, 0x0101, vk, new IntPtr(unchecked((long)0xC0000001)));
            _status = L("序章地图：已发送 F12（榛名 <-> 东京 C1）", "Prologue map: F12 sent (Haruna <-> Tokyo C1)");
        }
        catch (Exception e) { _status = L("序章地图切换失败: ", "Prologue map toggle failed: ") + e.Message; }
    }

    static void MapUnload()
    {
        try { InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "Unload"); _status = L("地图已卸载", "Map unloaded"); }
        catch (Exception e) { _status = L("卸载失败: ", "Unload failed: ") + e.Message; }
    }

    // ---------------- 换壳（NR Car Shell） ----------------
    static void ToggleCarShell()
    {
        try
        {
            var ret = InvokeStatic("Ronin.CarShell", "Ronin.CarShell.Plugin", "ToggleShell");
            _status = Convert.ToString(ret);
        }
        catch (Exception e) { _status = L("换壳失败: ", "Shell toggle failed: ") + e.Message; }
    }

    // ---------------- UV 导出（整合 NR UV Export 2） ----------------
    static void ExportUv()
    {
        try
        {
            InvokeStatic("Ronin.NRUvExport2", "Ronin.UvExport2.Exporter", "Run");
            _status = L("UV 导出完成 -> <游戏目录>\\UVExport\\", "UV exported -> <game dir>\\UVExport\\");
        }
        catch (Exception e)
        {
            _status = L("UV 导出失败: ", "UV export failed: ") + e.Message + L("（装了 NR UV Export 2 吗？）", " (is NR UV Export 2 installed?)");
            try { Plugin.L.LogWarning("[menuui] uv export: " + e.Message); } catch { }
        }
    }

    // ---------------- 天空 ----------------
    static void SetSky(int mode)
    {
        try
        {
            var t = FindType("Ronin.NRPermanentSunset338", "Ronin.PermanentSunset338.SkyPatch");
            if (t == null) throw new Exception("Sky plugin type not found");
            var f = t.GetField("Mode", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            if (f == null) throw new Exception("Mode field not found");
            f.SetValue(null, Enum.ToObject(f.FieldType, mode));
            _status = L("天空模式 -> ", "Sky mode -> ") + (mode == 1 ? L("日落", "Sunset") : mode == 2 ? L("阴天", "Overcast") : mode == 3 ? L("白天", "Daytime") : L("关闭", "Off"));
        }
        catch (Exception e) { _status = "Sky switch failed: " + e.Message; Plugin.L.LogError("[menuui] sky: " + e); }
    }

    // ---------------- 绘制 ----------------
    static void EnsureBg()
    {
        if (_bgTried) return;
        _bgTried = true;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var s = asm.GetManifestResourceStream("Ronin.MenuUI.menu_bg.png");
            if (s == null) { Plugin.L.LogWarning("[menuui] 背景图资源未找到"); return; }
            var bytes = new byte[s.Length];
            int read = 0;
            while (read < bytes.Length)
            {
                int n = s.Read(bytes, read, bytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>(bytes);
            UnityEngine.ImageConversion.LoadImage(tex, arr);
            tex.wrapMode = TextureWrapMode.Clamp;
            _bg = tex;
            Plugin.L.LogInfo("[menuui] 背景图已加载 " + tex.width + "x" + tex.height);
        }
        catch (Exception e) { Plugin.L.LogWarning("[menuui] 背景图加载失败: " + e.Message); }
    }
    static void EnsureBgStyle()
    {
        if (_bgStyle != null || _bg == null) return;
        try
        {
            _bgStyle = new GUIStyle(GUI.skin.box);
            _bgStyle.normal.background = _bg;
            _bgStyle.border = new RectOffset(0, 0, 0, 0);
            Plugin.L.LogInfo("[menuui] 背景样式已就绪");
        }
        catch (Exception e) { Plugin.L.LogWarning("[menuui] 背景样式失败: " + e.Message); }
    }
    static void EnsureStyles()
    {
        if (_font != null) return;
        try
        {
            _font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Arial", "Microsoft YaHei", "SimHei" }, 14);
            GUI.skin.font = _font;
        }
        catch { }
        _row = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleLeft };
        _hdr = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
        _big = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
        _small = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
        _tiny = new GUIStyle(GUI.skin.label) { fontSize = 10, wordWrap = true };
    }

    static void ForceCursor()
    {
        try { if (_open) { Cursor.visible = true; Cursor.lockState = CursorLockMode.None; } } catch { }
    }

    public static void Draw()
    {
        try
        {
            EnsureStyles();
            ForceCursor();
            float sw = Screen.width, sh = Screen.height;
            float x = 30, y = 40;
            float w = Mathf.Min(720f, sw - 60f);
            float h = Mathf.Max(420f, sh - 80f);

            GUI.Box(new Rect(x, y, w, h), "");

            string title = _page == PagePlugins ? L("RONIN 控制台 · 插件开关", "RONIN CONSOLE · Plugins")
                : _page == PageMap ? L("RONIN 控制台 · 地图切换", "RONIN CONSOLE · Maps")
                : _page == PageC1TA ? L("RONIN 控制台 · C1TA 计时赛", "RONIN CONSOLE · C1TA Time Attack")
                : L("RONIN 控制台 · 天空切换", "RONIN CONSOLE · Sky");
            GUI.Label(new Rect(x + 15, y + 8, w - 30, 26), title, _big);
            GUI.Label(new Rect(x + 15, y + 36, w - 30, 20),
                L("F2 插件 | F3 地图 | F4 天空 | - 翻 C1TA 页 | 数字键执行 | Esc 关闭",
                  "F2 Plugins | F3 Maps | F4 Sky | - C1TA page | Number keys run | Esc Close"), _small);
            // Put the language switch below the header: the NightBoost FPS overlay covers the top-left corner.
            if (GUI.Button(new Rect(x + w - 170, y + 58, 155, 22), En ? "Language: English" : "Language: 中文"))
                ToggleLanguage();
            if (_page == PageMap && GUI.Button(new Rect(x + w - 170, y + h - 170, 155, 24), L("C1TA 页 (-)", "C1TA page (-)")))
            { _page = PageC1TA; _status = L("C1TA 页：1=内环 2=外环 0=普通/飞行圈", "C1TA page: 1=Inner 2=Outer 0=Normal/Flying"); }
            else if (_page == PageC1TA && GUI.Button(new Rect(x + w - 170, y + h - 170, 155, 24), L("地图页 (-)", "Map page (-)")))
            { _page = PageMap; _status = L("地图页", "Map page"); }

            float ry = y + 88;
            if (_page == PagePlugins) DrawPlugins(x, ry, w);
            else if (_page == PageMap) DrawMap(x, ry, w);
            else if (_page == PageC1TA) DrawC1TA(x, ry, w);
            else DrawSky(x, ry, w);

            float by = y + h - 64;
            GUI.Label(new Rect(x + 15, by - 78, w - 30, 20), L("状态：", "Status: ") + _status, _row);
            for (int hi = 0; hi < HotkeyHelp.Length; hi++)
                GUI.Label(new Rect(x + 15, by - 56 + hi * 18, w - 30, 18), HotkeyHelp[hi], _small);

            float bw = (w - 90) / 5f;
            if (GUI.Button(new Rect(x + 15, by, bw, 26), L("打开存档备份文件夹", "Open save backup"))) OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NR存档备份"));
            if (GUI.Button(new Rect(x + 15 + (bw + 10), by, bw, 26), L("打开影棚照片文件夹", "Open photo folder"))) OpenFolder(Path.Combine(GameRoot, "azx777-mods", "PhotoStudio", "Shots"));
            if (GUI.Button(new Rect(x + 15 + 2 * (bw + 10), by, bw, 26), L("UV 导出(车漆)", "Export paint UV"))) ExportUv();
            if (GUI.Button(new Rect(x + 15 + 3 * (bw + 10), by, bw, 26), L("换壳 R35 (F8)", "R35 shell (F8)"))) ToggleCarShell();
            if (GUI.Button(new Rect(x + 15 + 4 * (bw + 10), by, bw, 26), L("关闭菜单", "Close menu"))) CloseMenu();
        }
        catch (Exception e)
        {
            try { Plugin.L.LogError("[menuui] draw: " + e.Message); } catch { }
        }
    }
    static void DrawPlugins(float x, float ry, float w)
    {
        int start = _plugPage * 9;
        int shown = 0;
        for (int i = start; i < Plugins.Length && shown < 9; i++, shown++)
        {
            var (file, zh, en) = Plugins[i];
            string name = L(zh, en);
            var path = Path.Combine(CfgDir, file);
            var (_, _, cur) = FindEnabled(path);
            int key = shown + 1;
            GUI.Label(new Rect(x + 15, ry, w - 60, 22), $"{key}. {name}", _row);
            GUI.Label(new Rect(x + w - 260, ry, 150, 22), cur ? L("当前：开启", "State: ON") : L("当前：关闭", "State: OFF"), _row);
            if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), cur ? L("关掉", "Turn off") : L("打开", "Turn on")))
                TogglePlugin(file);
            ry += 24;
        }
        if (_plugPage == 1 || Plugins.Length > 9)
            GUI.Label(new Rect(x + 15, ry + 2, w - 30, 20), L("0 = 翻页（1/2 页）", "0 = next page (1/2)"), _small);
    }

    static void DrawMap(float x, float ry, float w)
    {
        for (int i = 0; i < Maps.Length; i++)
        {
            GUI.Label(new Rect(x + 15, ry, w - 60, 22), $"{i + 1}. {L(Maps[i].Zh, Maps[i].En)}", _row);
            if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("切换", "Load"))) SwitchMap(Maps[i].Cfg);
            ry += 30;
        }
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("4. 序章地图（东京 C1 扩展）", "4. Prologue map (Tokyo C1 expansion)"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("F12 切换", "F12 toggle"))) TogglePrologueMap();
        ry += 30;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("8. 回到地图起点", "8. Back to map start"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("执行", "Run"))) MapResetStart();
        ry += 30;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("9. 回安全点（卡住/上杆用）", "9. Safe point (if stuck)"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("执行", "Run"))) MapQuickReset();
        ry += 30;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("0. 卸载地图", "0. Unload map"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("卸载", "Unload"))) MapUnload();
        ry += 34;
        GUI.Label(new Rect(x + 15, ry, w - 30, 20), L(
            "提示：1-3 = 福冈/阪神/C1；4 = 序章地图(F12)；8 = 回起点；9 = 回安全点；0 = 卸载地图；- 或 F6 = C1TA 页（内环/外环/普通·飞行）",
            "Tips: 1-3 = Fukuoka / Hanshin / C1; 4 = Prologue map (F12); 8 = map start; 9 = safe point; 0 = unload; - or F6 = C1TA page"), _small);
        ry += 22;
        try
        {
            var active = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "MapActive");
            var folder = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "CurrentFolder");
            var building = InvokeStatic("Ronin.FukuokaRoam", "Ronin.FukuokaRoam.MenuApi", "Building");
            GUI.Label(new Rect(x + 15, ry, w - 30, 20), L("当前地图：", "Current map: ") + (Convert.ToBoolean(active) ? folder : L("未加载", "not loaded")) +
                (Convert.ToBoolean(building) ? L("   （正在构建，请稍候）", "   (building, please wait)") : ""), _row);
        }
        catch { }
    }

    static void DrawC1TA(float x, float ry, float w)
    {
        string st = L("C1TA 未加载", "C1TA not loaded");
        try { st = Convert.ToString(InvokeStatic("Ronin.C1TA", "Ronin.C1TA.MenuApi", "GetStatus")); }
        catch (Exception e) { st = L("C1TA 未加载: ", "C1TA not loaded: ") + e.Message; }
        GUI.Label(new Rect(x + 15, ry, w - 30, 24), L("当前：", "Current: ") + st, _row);
        ry += 32;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("1. 内环 Inner Loop", "1. Inner Loop"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("传送", "Teleport"))) SelectC1Loop("inner");
        ry += 30;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("2. 外环 Outer Loop", "2. Outer Loop"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("传送", "Teleport"))) SelectC1Loop("outer");
        ry += 30;
        GUI.Label(new Rect(x + 15, ry, w - 60, 22), L("0. 切换 普通圈 / 飞行圈", "0. Toggle Normal / Flying"), _row);
        if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("切换", "Toggle"))) ToggleC1Mode();
        ry += 38;
        GUI.Label(new Rect(x + 15, ry, w - 30, 20), L("按 1 / 2：自动关闭菜单并把车放到对应环起跑线后 8m；看到青色光柱后按 L 闪灯起跑。",
            "Press 1 / 2: closes the menu and places your car 8 m behind that loop's start line; flash L at the cyan pillar to start."), _small);
        ry += 22;
        GUI.Label(new Rect(x + 15, ry, w - 30, 20), L("内环 / 外环各自独立的车型最佳、分段闸门与记录文件（records_inner.txt / records.txt）。",
            "Inner and Outer keep separate car bests, sector gates and record files (records_inner.txt / records.txt)."), _small);
        ry += 22;
        GUI.Label(new Rect(x + 15, ry, w - 30, 20), L("按 0 切 普通圈 / 飞行圈（当前环不变）；按 - 返回地图页。",
            "Press 0 to toggle Normal / Flying (same loop); press - to return to the map page."), _small);
        ry += 22;
    }

    static string C1Status()
    {
        try { return Convert.ToString(InvokeStatic("Ronin.C1TA", "Ronin.C1TA.MenuApi", "GetStatus")); }
        catch { return L("C1TA 未加载", "C1TA not loaded"); }
    }

    static void SelectC1Loop(string which)
    {
        try
        {
            _status = Convert.ToString(InvokeStatic("Ronin.C1TA", "Ronin.C1TA.MenuApi", "SelectLoop", which));
            CloseMenu();
        }
        catch (Exception e) { _status = L("C1TA 选环失败: ", "C1TA loop select failed: ") + e.Message; Plugin.L?.LogError("[menuui] c1ta loop: " + e); }
    }

    static void ToggleC1Mode()
    {
        try { _status = Convert.ToString(InvokeStatic("Ronin.C1TA", "Ronin.C1TA.MenuApi", "ToggleTaMode")); }
        catch (Exception e) { _status = L("C1TA 切模式失败: ", "C1TA mode toggle failed: ") + e.Message; Plugin.L?.LogError("[menuui] c1ta mode: " + e); }
    }

    static void CloseMenu()
    {
        _open = false;
        try { Cursor.visible = false; Cursor.lockState = CursorLockMode.Locked; } catch { }
    }

    static void DrawSky(float x, float ry, float w)
    {
        for (int i = 0; i < Skies.Length; i++)
        {
            GUI.Label(new Rect(x + 15, ry, w - 60, 22), $"{i + 1}. {L(Skies[i].Zh, Skies[i].En)}", _row);
            if (GUI.Button(new Rect(x + w - 105, ry, 80, 22), L("应用", "Apply"))) SetSky(Skies[i].Mode);
            ry += 30;
        }
        GUI.Label(new Rect(x + 15, ry, w - 30, 20), L("提示：天空模式在车库/自由驾驶立即生效；部分模式在福冈/阪神地图内会被忽略",
            "Tips: sky mode applies immediately in garage / free roam; some modes are ignored inside Fukuoka / Hanshin maps"), _small);
    }
    static void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
        }
        catch (Exception e) { Plugin.L.LogError("[menuui] open folder: " + e.Message); }
    }
}

internal static class NativeMethods
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowW(string cls, string title);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
