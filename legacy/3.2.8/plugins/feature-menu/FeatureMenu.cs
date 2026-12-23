using System;
using BepInEx;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace Ronin.Menu
{
    /// <summary>
    /// 统一功能菜单：F3 打开/关闭，数字键 1-4 切换功能，默认全部关闭。
    /// 通过反射修改其它插件的 ConfigEntry&lt;bool&gt; Enabled。
    /// </summary>
    [BepInPlugin(Guid, "NR Feature Menu", "1.6.5")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrmenu";
        public static BepInEx.Logging.ManualLogSource L;

        internal static ConfigEntry<string> ToggleKey;
        internal static ConfigEntry<bool> StartDisabled;

        internal static bool Open;

        internal struct Feature
        {
            public string Label;
            public string TypeName;
            public string FieldName;
        }

        internal static readonly Feature[] Features = new Feature[]
        {
            new Feature { Label = "Super Boost AWD", TypeName = "Ronin.AutoAWD.Plugin",      FieldName = "Enabled" },
            new Feature { Label = "Engine Heat Skip", TypeName = "Ronin.EngineHeatSkip.Plugin", FieldName = "Enabled" },
            new Feature { Label = "Solo TA",          TypeName = "Ronin.SoloRace.Plugin",      FieldName = "Enabled" },
                        new Feature { Label = "Drift Assist",     TypeName = "Ronin.DriftAssist.Plugin",   FieldName = "Enabled" },
            new Feature { Label = "RONIN 500KM/H Gear",  TypeName = "Ronin.LongGear.Plugin",     FieldName = "LongGear" },
            new Feature { Label = "Reset this car to RWD", TypeName = "",                     FieldName = "" },
            new Feature { Label = "Permanent Sunset",  TypeName = "Ronin.Sunset.Plugin",      FieldName = "Enabled" },
            new Feature { Label = "AWD repair (this car)", TypeName = "",                     FieldName = "" },
            new Feature { Label = "Hide front plate",  TypeName = "Ronin.NoPlate.Plugin",      FieldName = "Enabled" },
        };

        public override void Load()
        {
            L = Log;
            ToggleKey = Config.Bind("Menu", "ToggleKey", "F2", "open/close the feature menu");
            StartDisabled = Config.Bind("Menu", "StartDisabled", true, "force all features off at startup");

            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<MenuBehaviour>();
                var go = new GameObject("RoninFeatureMenu");
                go.hideFlags = HideFlags.HideAndDontSave;
                go.AddComponent<MenuBehaviour>();
                L.LogInfo("menu overlay created");
            }
            catch (Exception e)
            {
                L.LogWarning("menu overlay failed: " + e.Message);
            }

            if (StartDisabled.Value)
                for (int i = 0; i < Features.Length; i++)
                    if (!string.IsNullOrEmpty(Features[i].TypeName) && Features[i].Label != "Permanent Sunset")
                        SetFeature(i, false);

            Harmony.CreateAndPatchAll(typeof(TickPatch), Guid);
            L.LogInfo("Feature menu loaded (F2)");
        }

        internal static ConfigEntry<bool> FindEntryByType(string typeName, string fieldName)
        {
            try
            {
                var t = ResolveType(typeName);
                if (t == null) return null;
                var f = t.GetField(fieldName, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (f == null) return null;
                return f.GetValue(null) as ConfigEntry<bool>;
            }
            catch { }
            return null;
        }

        internal static ConfigEntry<bool> FindEntry(int i)
        {
            return FindEntryByType(Features[i].TypeName, Features[i].FieldName);
        }

        internal static bool IsOn(int i)
        {
            var e = FindEntry(i);
            return e != null && e.Value;
        }

        internal static void SetFeature(int i, bool on)
        {
            try
            {
                var e = FindEntry(i);
                if (e != null) e.Value = on;
                else L.LogWarning("[menu] not found: " + Features[i].Label);
            }
            catch { }
        }



        /// <summary>先精确找类型，找不到就按命名空间片段模糊找（兼容旧版 dll 的类名）</summary>
        internal static Type ResolveType(string typeName)
        {
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType(typeName, false);
                    if (t != null) return t;
                }

                string[] parts = typeName.Split('.');
                if (parts.Length < 2) return null;
                string frag = parts[parts.Length - 2];   // 例如 SoloRace
                string simple = parts[parts.Length - 1]; // 例如 Plugin

                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] all;
                    try { all = asm.GetTypes(); } catch { continue; }
                    for (int i = 0; i < all.Length; i++)
                    {
                        var t = all[i];
                        string fn;
                        try { fn = t.FullName; } catch { continue; }
                        if (fn == null) continue;
                        if (fn.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (t.Name != simple) continue;
                        L.LogInfo("[menu] resolved " + typeName + " -> " + fn);
                        return t;
                    }
                }
            }
            catch { }
            return null;
        }

        internal static ConfigEntry<string> FindConfig(string typeName, string fieldName)
        {
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType(typeName, false);
                    if (t == null) continue;
                    var f = t.GetField(fieldName, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (f == null) continue;
                    return f.GetValue(null) as ConfigEntry<string>;
                }
            }
            catch { }
            return null;
        }

        /// <summary>把当前驾驶的车改回后驱（修存档里被写成四驱的车）</summary>
        internal static void ResetRwdNow()
        {
            try
            {
                // 先关掉 Super Boost AWD，否则它每帧会把 AWD 写回来
                try
                {
                    var awd = FindEntryByType("Ronin.AutoAWD.Plugin", "Enabled");
                    if (awd != null && awd.Value)
                    {
                        awd.Value = false;
                        L.LogInfo("[menu] rwd: Super Boost AWD auto-off (would overwrite AWD each frame)");
                    }
                }
                catch { }

                var gc = GodConstant.Instance;
                var pc = gc != null ? gc.playerCar : null;
                var cl = pc != null ? pc.GetComponent<CarLocalCustom>() : null;
                if (cl == null || cl.carData == null) { L.LogWarning("[menu] rwd: no player car"); return; }

                var d = cl.carData;
                string name = "";
                try { name = cl.carName ?? ""; } catch { }
                if (string.IsNullOrEmpty(name))
                    name = cl.gameObject != null ? cl.gameObject.name : "";

                L.LogInfo("[menu] rwd before: " + name + " = " + d.drivetrain + " / " + pc._wheelTypeOriginal);

                // 1) 车型定义里的默认驱动形式 —— 这才是存档/重进游戏时被读回去的那个
                string originBefore = "?";
                try
                {
                    if (cl.carOrigin != null)
                    {
                        originBefore = cl.carOrigin.stockDrivetrain.ToString();
                        cl.carOrigin.stockDrivetrain = (car_carOrigin.StockDrivetrain)Enum.Parse(
                            typeof(car_carOrigin.StockDrivetrain), "RWD");
                    }
                }
                catch { }

                // 2) 当前这份车辆数据 + 轮组
                d.drivetrain = CarData.Drivetrain.RWD;
                try { pc._wheelTypeChoise = RCC_CarControllerV3.WheelType.RWD; } catch { }
                try { pc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.RWD; } catch { }

                string originAfter = "?";
                try { if (cl.carOrigin != null) originAfter = cl.carOrigin.stockDrivetrain.ToString(); } catch { }

                L.LogInfo("[menu] rwd after:  " + name + " = " + d.drivetrain
                    + " | carOrigin " + originBefore + " -> " + originAfter);

                // 让 Super Boost AWD 丢掉旧快照，否则下次关开关会把 AWD 恢复回来
                try
                {
                    var t = ResolveType("Ronin.AutoAWD.Plugin") ?? ResolveType("Ronin.NRAutoAWD328.Plugin") ?? FindAwdType();
                    var mi = t != null ? t.GetMethod("ForgetAll", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                    if (mi != null) mi.Invoke(null, null);
                }
                catch { }

                // 加入"后驱锁"名单（存 cfg，重启有效；游戏每帧写回 BIASED/AWD 会被插件锁回 RWD）
                try
                {
                    string lockKey = name.Replace("(Clone)", "").Trim();
                    var t = ResolveType("Ronin.AutoAWD.Plugin");
                    var mi = t != null ? t.GetMethod("LockRwd", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                    if (mi != null) mi.Invoke(null, new object[] { lockKey });
                    else L.LogWarning("[menu] rwd: LockRwd not found");
                }
                catch (Exception e2) { L.LogWarning("[menu] rwd: LockRwd failed: " + e2.Message); }
            }
            catch (Exception e) { L.LogWarning("[menu] rwd: " + e.Message); }
        }

        static System.Type FindAwdType()
        {
            try
            {
                foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    System.Type[] ts;
                    try { ts = a.GetTypes(); } catch { continue; }
                    foreach (var tt in ts)
                    {
                        if (tt.GetMethod("SetRepairMode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) != null)
                        {
                            L.LogInfo("[menu] awd type = " + tt.FullName);
                            return tt;
                        }
                    }
                }
            }
            catch { }
            L.LogWarning("[menu] awd type not found");
            return null;
        }

        /// <summary>关掉修复模式（手动切换 1 号时调用，让 1 号回到"四驱 + 50:50"）</summary>
        internal static void ClearRepairMode()
        {
            try
            {
                var t = ResolveType("Ronin.AutoAWD.Plugin");
                var mi = t != null ? t.GetMethod("SetRepairMode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                if (mi != null) mi.Invoke(null, new object[] { false });
            }
            catch { }
        }

        /// <summary>把当前驾驶的车修回四驱：原厂值改 AWD、解除后驱锁、丢掉旧快照</summary>
        internal static void ResetAwdNow()
        {
            try
            {
                var gc = GodConstant.Instance;
                var pc = gc != null ? gc.playerCar : null;
                var cl = pc != null ? pc.GetComponent<CarLocalCustom>() : null;
                if (cl == null || cl.carData == null) { L.LogWarning("[menu] awd: no player car"); return; }
                try { var tp = ResolveType("Ronin.AutoAWD.Plugin") ?? ResolveType("Ronin.NRAutoAWD328.Plugin") ?? FindAwdType(); var m2 = tp != null ? tp.GetMethod("SetRepairMode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null; if (m2 != null) { m2.Invoke(null, new object[] { true }); L.LogInfo("[menu] repair -> true"); } else L.LogWarning("[menu] repair: SetRepairMode missing"); } catch (System.Exception e) { L.LogWarning("[menu] repair fail: " + e.Message); }

                var d = cl.carData;
                string name = "";
                try { name = cl.carName ?? ""; } catch { }
                if (string.IsNullOrEmpty(name))
                    name = cl.gameObject != null ? cl.gameObject.name : "";
                string key = name.Replace("(Clone)", "").Trim();

                L.LogInfo("[menu] awd before: " + name + " = " + d.drivetrain
                    + " | carOrigin " + (cl.carOrigin != null ? cl.carOrigin.stockDrivetrain.ToString() : "?"));

                // 1) 车型定义改回 AWD —— 读档/重进游戏时读的就是这个
                try
                {
                    if (cl.carOrigin != null)
                        cl.carOrigin.stockDrivetrain = (car_carOrigin.StockDrivetrain)Enum.Parse(
                            typeof(car_carOrigin.StockDrivetrain), "AWD");
                }
                catch (Exception e1) { L.LogWarning("[menu] awd: carOrigin failed: " + e1.Message); }

                // 2) 当前车辆数据 + 轮组
                d.drivetrain = CarData.Drivetrain.AWD;
                try { pc._wheelTypeChoise = RCC_CarControllerV3.WheelType.AWD; } catch { }
                try { pc._wheelTypeOriginal = RCC_CarControllerV3.WheelType.AWD; } catch { }

                L.LogInfo("[menu] awd after:  " + name + " = " + d.drivetrain
                    + " | carOrigin " + (cl.carOrigin != null ? cl.carOrigin.stockDrivetrain.ToString() : "?"));

                // 3) 从后驱锁名单里去掉（不然插件会每帧把它压回 RWD）
                try
                {
                    var t = ResolveType("Ronin.AutoAWD.Plugin");
                    var mi = t != null ? t.GetMethod("UnlockRwd", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                    if (mi != null) mi.Invoke(null, new object[] { key });
                    else L.LogWarning("[menu] awd: UnlockRwd not found");
                }
                catch (Exception e2) { L.LogWarning("[menu] awd: UnlockRwd failed: " + e2.Message); }

                // 4) 丢掉旧快照：下次碰到这台车时把 AWD 当成原厂值记下来
                try
                {
                    var t = ResolveType("Ronin.AutoAWD.Plugin");
                    var mi = t != null ? t.GetMethod("ForgetAll", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public) : null;
                    if (mi != null) mi.Invoke(null, null);
                }
                catch { }
            }
            catch (Exception e) { L.LogWarning("[menu] awd: " + e.Message); }
        }

        [HarmonyPatch(typeof(GodConstant), "Update")]
        internal static class TickPatch
        {
            static void Postfix()
            {
                try
                {
                    KeyCode k;
                    if (!Enum.TryParse<KeyCode>(ToggleKey.Value, true, out k)) k = KeyCode.F2;
                    if (Input.GetKeyDown(k))
                    {
                        Open = !Open;
                        L.LogInfo("[menu] " + (Open ? "open" : "closed"));
                    }

                    if (!Open) return;

                    for (int i = 0; i < Features.Length; i++)
                    {
                        KeyCode num = (KeyCode)((int)KeyCode.Alpha1 + i);
                        if (Input.GetKeyDown(num))
                        {
                            if (string.IsNullOrEmpty(Features[i].TypeName))
                            {
                                if (Features[i].Label.IndexOf("RWD", StringComparison.OrdinalIgnoreCase) >= 0) ResetRwdNow();
                                else ResetAwdNow();
                                continue;
                            }
                            if (i == 0) ClearRepairMode();   // 手动开 1 号 = 正常四驱（带 50:50）
                            bool now = !IsOn(i);
                            SetFeature(i, now);
                            L.LogInfo("[menu] " + Features[i].Label + " -> " + now);
                        }
                    }
                }
                catch { }
            }
        }
    }

    public class MenuBehaviour : MonoBehaviour
    {
        public MenuBehaviour(IntPtr ptr) : base(ptr) { }

        static GUIStyle NoteStyle, WarnStyle;
        static string[] _labels;
        static float _labelsAt;

        void OnGUI()
        {
            try
            {
                if (!Plugin.Open) return;
                var ev = Event.current;
                if (ev != null && ev.type != EventType.Layout && ev.type != EventType.Repaint) return;

                var box = new Rect(20f, 20f, 430f, 560f);
                GUI.Box(box, "RONIN FEATURES  (F2 close)");
                GUILayout.BeginArea(new Rect(32f, 52f, 406f, 490f));

                if (_labels == null || _labels.Length != Plugin.Features.Length || Time.unscaledTime >= _labelsAt)
                {
                    _labelsAt = Time.unscaledTime + 0.5f;
                    _labels = new string[Plugin.Features.Length];
                    for (int k = 0; k < Plugin.Features.Length; k++)
                    {
                        bool on0 = Plugin.IsOn(k);
                        _labels[k] = (k + 1) + ". " + Plugin.Features[k].Label +
                            (string.IsNullOrEmpty(Plugin.Features[k].TypeName) ? "" : "   [" + (on0 ? "ON" : "OFF") + "]");
                    }
                }

                for (int i = 0; i < Plugin.Features.Length; i++)
                {
                    bool on = Plugin.IsOn(i);
                    string label = _labels[i];
                    if (GUILayout.Button(label, new Il2CppReferenceArray<GUILayoutOption>(new[] { GUILayout.Height(30f) })))
                    {
                        if (string.IsNullOrEmpty(Plugin.Features[i].TypeName))
                        {
                            if (Plugin.Features[i].Label.IndexOf("RWD", StringComparison.OrdinalIgnoreCase) >= 0) Plugin.ResetRwdNow();
                            else Plugin.ResetAwdNow();
                        }
                        else if (i == 0) Plugin.ClearRepairMode();
                        else Plugin.SetFeature(i, !on);
                    }
                }

                if (NoteStyle == null)
                {
                    NoteStyle = new GUIStyle(GUI.skin.label);
                    NoteStyle.fontSize = 10;
                    NoteStyle.normal.textColor = new Color(0.8f, 0.8f, 0.8f);
                    WarnStyle = new GUIStyle(GUI.skin.label);
                    WarnStyle.fontSize = 11;
                    WarnStyle.normal.textColor = new Color(1f, 0.85f, 0.4f);
                }
                var note5 = NoteStyle;
                GUILayout.Label("1 = 四驱：原生四驱车关掉后仍是四驱", note5, new Il2CppReferenceArray<GUILayoutOption>(0));
                GUILayout.Label("5 = 500KM/H 终传；6 = 改回后驱；8 = 修回四驱", note5, new Il2CppReferenceArray<GUILayoutOption>(0));
                GUILayout.Label("7 = 永久日落；9 = 隐藏前车牌", note5, new Il2CppReferenceArray<GUILayoutOption>(0));
                GUILayout.Label("8 = 修回四驱：每帧压 AWD，但不改 50:50（保原厂偏置）", note5, new Il2CppReferenceArray<GUILayoutOption>(0));
                GUILayout.Label("No.6 resets THIS car to RWD (for stuck 4WD saves).", note5, new Il2CppReferenceArray<GUILayoutOption>(0));

                GUILayout.Space(6f);
                var small = WarnStyle;
                GUILayout.Label("联机时请自觉保持关闭", small, new Il2CppReferenceArray<GUILayoutOption>(0));
                GUILayout.Label("Keep these OFF when playing online.", small, new Il2CppReferenceArray<GUILayoutOption>(0));

                GUILayout.EndArea();
            }
            catch { }
        }
    }
}

