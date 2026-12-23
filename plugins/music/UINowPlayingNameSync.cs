using System;
using PlanetJem.UI.Overlay;
using UnityEngine;

namespace Ronin.NRProjectRonin
{
    /// <summary>
    /// UI 正在播放曲名的同步（AZX 兼容版）。
    ///
    /// 旧实现是 HarmonyPatch(typeof(UINowPlaying), "SetTrackName")：
    /// SetTrackName 内部会去写 TMP_Text，而 AZX 原生框架用 MinHook 挂钩了
    /// TMP_Text.set_text(String) / TMP_Text.SetText(String)，这条 UI 文本链路处在 AZX 的挂钩面上，
    /// 补丁的 Postfix 还会再次回调 SetTrackName（递归进入被关注的 UI 文本路径），风险高。
    ///
    /// 现在不再对任何游戏 UI 文本方法做 Harmony detour：
    /// 由 MusicTickHostPatch（自建 ImguiDrawer.OnGUI，每帧一次）在 tick 里直接写
    /// UINowPlaying 的 TMP_Text 字段；只有字段还没被游戏初始化时才退回直接调用一次 SetTrackName
    /// （普通方法调用，不是 detour，不产生 MinHook 冲突）。
    /// </summary>
    internal static class UINowPlayingNameSync
    {
        static string _lastApplied;

        internal static void ApplyTo(UINowPlaying ui, string name)
        {
            if (ui == null || string.IsNullOrEmpty(name)) return;
            if (WriteLabels(ui, name)) return;

            // 标签字段尚未初始化：直接调用一次游戏方法（普通调用，不挂 Harmony）。
            try { ui.SetTrackName(name); } catch { }
        }

        internal static void ApplyAll(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            try
            {
                var arr = Resources.FindObjectsOfTypeAll<UINowPlaying>();
                if (arr == null) return;
                for (int i = 0; i < arr.Length; i++)
                {
                    try { ApplyTo(arr[i], name); } catch { }
                }
            }
            catch { }
        }

        /// <summary>直接改 UINowPlaying 的 TMP_Text 文本字段（textLabels_）。</summary>
        static bool WriteLabels(UINowPlaying ui, string name)
        {
            bool wrote = false;
            try
            {
                var labels = ui.textLabels_;
                if (labels != null)
                {
                    for (int i = 0; i < labels.Length; i++)
                    {
                        var label = labels[i];
                        if (label == null) continue;
                        try
                        {
                            if (label.text != name) label.text = name;
                            wrote = true;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            if (wrote) _lastApplied = name;
            return wrote;
        }

        internal static string LastApplied { get { return _lastApplied; } }
    }
}
