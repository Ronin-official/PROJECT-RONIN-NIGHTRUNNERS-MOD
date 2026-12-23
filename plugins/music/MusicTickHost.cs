using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Ronin.NRProjectRonin
{
    /// <summary>
    /// AZX 兼容的每帧 tick 宿主。
    ///
    /// 背景：AZX 原生模组框架用 MinHook 在原生层对 GodConstant.Update 做了 detour。
    /// HarmonyX 对 IL2CPP 方法的补丁同样是在原生函数入口写 detour（Il2CppInterop.HarmonySupport
    /// 的 Il2CppDetourMethodPatcher），两个 detour 打在同一地址会崩。历史上 nr-menuui 已经踩过同一个坑：
    /// 它现在也是"不再 hook GodConstant.Update，改在 ImguiDrawer.OnGUI 的 Prefix 里驱动"。
    ///
    /// 替代方案（主）：
    ///   1. 自建一个 PlanetJem.Debugging.ImguiDrawer 实例（游戏自带的 IMGUI 调试组件，不在 AZX 挂钩列表里）；
    ///   2. 只对 ImguiDrawer.OnGUI 做 Harmony Prefix，并且只认我们自己那个实例的 Pointer；
    ///   3. OnGUI 一帧会被 Layout/Repaint/输入事件多次调用，用 Time.frameCount 保证每帧只 tick 一次；
    ///   4. 对我们自己的 drawer 返回 false，跳过原生 OnGUI（我们不用它的绘制队列）。
    ///
    /// 备用 tick 源（FrameCount 去重，不会重复执行）：
    ///   PlanetJem.Audio.MusicPlayer.Update —— 同样不在 AZX MinHook 列表中，
    ///   万一自建 drawer 的 OnGUI 没被 Unity 派发（极端情况），每帧仍能驱动一次音乐状态机。
    ///
    /// 于是 BGM 替换/歌单切换/自动切歌/预载的全部每帧驱动逻辑都迁移到这里，
    /// 不再和 AZX 抢 GodConstant.Update。
    /// </summary>
    [HarmonyPatch(typeof(PlanetJem.Debugging.ImguiDrawer), "OnGUI")]
    internal static class MusicTickHostPatch
    {
        static GameObject _go;
        static PlanetJem.Debugging.ImguiDrawer _ui;
        static int _nextInitTryFrame = -1;
        static int _lastInitTryFrame = -1;
        static int _lastTickFrame = -1;
        static bool _drivenLogged;

        /// <summary>宿主实例是否创建成功。</summary>
        internal static bool HostReady { get { return _ui != null; } }

        /// <summary>提前创建宿主（Plugin.Load 里调用，失败会按帧间隔重试）。</summary>
        internal static void EnsureCreated()
        {
            try { EnsureHost(); } catch { }
        }

        static bool EnsureHost()
        {
            if (_ui != null) return true;
            if (_lastInitTryFrame == Time.frameCount) return false;
            if (Time.frameCount < _nextInitTryFrame) return false;
            _lastInitTryFrame = Time.frameCount;

            try
            {
                _go = new GameObject("ProjectRonin_MusicTick");
                UnityEngine.Object.DontDestroyOnLoad(_go);

                var comp = _go.AddComponent(Il2CppType.Of<PlanetJem.Debugging.ImguiDrawer>());
                _ui = comp != null ? comp.TryCast<PlanetJem.Debugging.ImguiDrawer>() : null;
                if (_ui != null)
                {
                    // 保证组件是 enabled 的：OnGUI 才会被 Unity 派发。
                    try { _ui.enabled = true; } catch { }
                }

                var l = Plugin.L;
                if (l != null)
                {
                    if (_ui != null) l.LogInfo("[azx-compat] music tick 主宿主就绪：自建 PlanetJem.Debugging.ImguiDrawer 实例（代替 GodConstant.Update 补丁）");
                    else l.LogWarning("[azx-compat] music tick 主宿主 ImguiDrawer 创建失败，稍后重试（音乐仍由 MusicPlayer.Update 兜底驱动）");
                }
            }
            catch (Exception e)
            {
                var l = Plugin.L;
                if (l != null) l.LogWarning("[azx-compat] music tick 主宿主创建异常: " + e.GetBaseException().Message);
            }

            if (_ui == null) _nextInitTryFrame = Time.frameCount + 300; // 失败就 5 秒后再试，不刷屏
            return _ui != null;
        }

        static bool Prefix(PlanetJem.Debugging.ImguiDrawer __instance)
        {
            bool ours = false;
            try { ours = __instance != null && _ui != null && __instance.Pointer == _ui.Pointer; }
            catch { }

            // 每帧只驱动一次（游戏自己的 ImguiDrawer 被回调时也顺带驱动，作为额外保险）。
            TickOnce();

            if (ours)
            {
                // 在自己的 OnGUI 里画 IMGUI 歌单面板（面板开关当前为关闭）。
                try { MusicReplace311.DrawPhonePanel(); } catch { }
                return false; // 我们自己的 drawer 没有向游戏注册绘制队列，跳过原生 OnGUI
            }
            return true;
        }

        /// <summary>备用 tick 源调用入口（MusicPlayer.Update 的 Prefix）。</summary>
        internal static void TickFromFallback()
        {
            TickOnce();
        }

        static void TickOnce()
        {
            try
            {
                if (_ui == null) EnsureHost();

                int frame = Time.frameCount;
                if (frame == _lastTickFrame) return;
                _lastTickFrame = frame;

                if (!_drivenLogged)
                {
                    _drivenLogged = true;
                    var l = Plugin.L;
                    if (l != null) l.LogInfo("[azx-compat] music tick 已驱动（Time.frameCount 去重，每帧一次）");
                }

                MusicReplace311.Tick();
            }
            catch { }
        }
    }

    /// <summary>
    /// 备用每帧 tick 源：MusicPlayer.Update。
    /// 该类不在 AZX 的 MinHook 列表里（AZX 只挂了 GodConstant.Update / TMP_Text / CarData / CarLight /
    /// UniversalRenderPipeline / 商店与轮毂相关类型），因此可以安全地 Harmony detour。
    /// 与主宿主共用 frameCount 去重，正常情况不会重复执行。
    /// </summary>
    [HarmonyPatch(typeof(PlanetJem.Audio.MusicPlayer), "Update")]
    internal static class MusicTickFallbackPatch
    {
        static bool Prefix()
        {
            MusicTickHostPatch.TickFromFallback();
            return true;
        }
    }
}
