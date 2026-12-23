using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.ChatIme
{
    /// <summary>
    /// 让游戏内聊天框支持输入法（中文/繁体/日文）+ 剪贴板粘贴。
    /// 1) 把 Unity 的全局 IME 组合模式设为 On，让输入法能输入到文字框；
    /// 2) 给 NRMP 自绘聊天框（NightRunnersMP.ChatBox）加 Ctrl+V / Shift+Insert 粘贴、Ctrl+C 复制草稿；
    /// 只改输入体验，不改任何游戏数据/网络包。
    /// AZX 共存兼容：不 patch GodConstant.Update（AZX MinHook 同址会崩），
    /// 改在 PlanetJem.Debugging.ImguiDrawer.OnGUI 的 Prefix 里 tick。
    /// </summary>
    [BepInPlugin(Guid, "NR Chat IME", "1.2.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrchatime";
        public static BepInEx.Logging.ManualLogSource L;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> LogIme;
        internal static ConfigEntry<bool> PasteEnabled;
        internal static ConfigEntry<bool> LogPaste;

        public override void Load()
        {
            L = Log;
            Enabled = Config.Bind("IME", "Enabled", true, "enable IME composition for in-game text fields");
            LogIme = Config.Bind("IME", "Log", false, "log IME mode changes");
            PasteEnabled = Config.Bind("Paste", "Enabled", true, "Ctrl+V / Shift+Insert paste and Ctrl+C copy in NRMP chat box");
            LogPaste = Config.Bind("Paste", "Log", false, "log paste/copy actions");

            Harmony.CreateAndPatchAll(typeof(TickPatch), Guid);
            ChatPaste.Install();
            L.LogInfo("Chat IME 1.2.0 loaded (AZX-safe: tick=ImguiDrawer.OnGUI; paste=" + (PasteEnabled.Value ? "on" : "off") + ")");
        }

        [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
        internal static class TickPatch
        {
            static float _next;

            static void Prefix()
            {
                try
                {
                    if (Enabled == null || !Enabled.Value) return;
                    if (Time.unscaledTime < _next) return;
                    _next = Time.unscaledTime + 1f;

                    // 全局开启 IME 组合模式（Unity 的输入框会用它）
                    if (Input.imeCompositionMode != IMECompositionMode.On)
                    {
                        Input.imeCompositionMode = IMECompositionMode.On;
                        if (LogIme != null && LogIme.Value) L.LogInfo("[ime] composition mode -> On");
                    }
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// NRMP 的聊天框是自绘 IMGUI，直接读 Event.current.character，不认 Ctrl+V。
    /// 这里用 Harmony 挂 NightRunnersMP.ChatBox.HandleKey 的 Prefix：
    ///   Ctrl+V / Shift+Insert → 把剪贴板文本（去换行/控制字符、按 MaxChatLength 截断）追加到 _draft；
    ///   Ctrl+C → 把当前 _draft 复制到剪贴板。
    /// 用反射访问 NRMP 内部类型/字段，NRMP 没装时自动跳过。
    /// </summary>
    internal static class ChatPaste
    {
        static FieldInfo _draftField;
        static PropertyInfo _pType, _pKey, _pCtrl, _pCmd, _pShift;
        static MethodInfo _mUse;
        static int _maxLen = 200;
        static bool _installed;

        public static void Install()
        {
            try
            {
                var chatBox = AccessTools.TypeByName("NightRunnersMP.ChatBox");
                if (chatBox == null)
                {
                    Plugin.L.LogInfo("[paste] NRMP ChatBox not found (NRMP not installed?) - paste disabled");
                    return;
                }
                var handleKey = AccessTools.Method(chatBox, "HandleKey");
                if (handleKey == null)
                {
                    Plugin.L.LogWarning("[paste] ChatBox.HandleKey not found - paste disabled");
                    return;
                }
                // UnityEngine.Event 在 IL2CPP interop 里没有可直接编译引用的类型，这里在运行时缓存它的反射信息
                var evt = handleKey.GetParameters()[0].ParameterType;
                _pType = evt.GetProperty("type");
                _pKey = evt.GetProperty("keyCode");
                _pCtrl = evt.GetProperty("control");
                _pCmd = evt.GetProperty("command");
                _pShift = evt.GetProperty("shift");
                _mUse = evt.GetMethod("Use", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (_pType == null || _pKey == null || _mUse == null)
                {
                    Plugin.L.LogWarning("[paste] Event reflection incomplete - paste disabled");
                    return;
                }
                _draftField = AccessTools.Field(chatBox, "_draft");
                if (_draftField == null)
                {
                    Plugin.L.LogWarning("[paste] ChatBox._draft not found - paste disabled");
                    return;
                }
                var protocol = AccessTools.TypeByName("NightRunnersMP.Shared.Protocol");
                if (protocol != null)
                {
                    var f = AccessTools.Field(protocol, "MaxChatLength");
                    if (f != null)
                    {
                        try { _maxLen = Convert.ToInt32(f.GetValue(null)); } catch { }
                    }
                }
                if (_maxLen <= 0) _maxLen = 200;

                var harmony = new Harmony(Plugin.Guid + ".paste");
                harmony.Patch(handleKey, prefix: new HarmonyMethod(typeof(ChatPaste), nameof(Prefix)));
                _installed = true;
                Plugin.L.LogInfo("[paste] NRMP chat paste ready (Ctrl+V / Shift+Insert, Ctrl+C; max=" + _maxLen + ")");
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("[paste] install failed: " + e.Message);
            }
        }

        static bool Prefix(object __instance, object __0)
        {
            try
            {
                if (!_installed || __instance == null || __0 == null) return true;
                if (Plugin.PasteEnabled == null || !Plugin.PasteEnabled.Value) return true;

                var e = __0;
                if (Convert.ToString(_pType.GetValue(e)) != "KeyDown") return true;

                var key = Convert.ToString(_pKey.GetValue(e));
                bool ctrl = Convert.ToBoolean(_pCtrl?.GetValue(e) ?? false) || Convert.ToBoolean(_pCmd?.GetValue(e) ?? false);
                bool shift = Convert.ToBoolean(_pShift?.GetValue(e) ?? false);
                bool isPaste = (key == "V" && ctrl) || (key == "Insert" && shift);
                bool isCopy = key == "C" && ctrl;
                if (!isPaste && !isCopy) return true;

                // 先消费事件，避免原版 HandleKey 把 'v'/'c' 当普通字符追加
                try { _mUse.Invoke(e, null); } catch { }

                var cur = (string)(_draftField.GetValue(__instance) ?? "");

                if (isCopy)
                {
                    if (cur.Length > 0)
                    {
                        GUIUtility.systemCopyBuffer = cur;
                        if (Plugin.LogPaste != null && Plugin.LogPaste.Value)
                            Plugin.L.LogInfo("[paste] copied " + cur.Length + " chars");
                    }
                    return false;
                }

                var clip = GUIUtility.systemCopyBuffer;
                if (string.IsNullOrEmpty(clip)) return false;
                clip = Sanitize(clip, _maxLen - cur.Length);
                if (clip.Length == 0) return false;

                _draftField.SetValue(__instance, cur + clip);
                if (Plugin.LogPaste != null && Plugin.LogPaste.Value)
                    Plugin.L.LogInfo("[paste] pasted " + clip.Length + " chars (total " + (cur.Length + clip.Length) + ")");
                return false;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>把剪贴板文本清理成单行可聊天文本，并按剩余长度截断。</summary>
        static string Sanitize(string text, int room)
        {
            if (room <= 0) return "";
            var sb = new System.Text.StringBuilder(Math.Min(text.Length, room));
            bool lastSpace = false;
            foreach (var ch in text)
            {
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == ' ')
                {
                    if (!lastSpace && sb.Length > 0) { sb.Append(' '); lastSpace = true; }
                    continue;
                }
                if (char.IsControl(ch)) continue;
                sb.Append(ch);
                lastSpace = false;
                if (sb.Length >= room) break;
            }
            while (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length--;
            return sb.ToString();
        }
    }
}
