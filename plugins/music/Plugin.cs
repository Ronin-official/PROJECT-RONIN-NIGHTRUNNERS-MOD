using System;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.NRProjectRonin
{
    /// <summary>
    /// 3.3.x 自定义音乐替换（BepInEx/plugins/music 目录，按场景歌单播放本地音频）。
    ///
    /// AZX 原生框架（MinHook）兼容版：
    ///   * 不再 HarmonyPatch GodConstant.Update —— AZX 原生层已用 MinHook detour 该函数，
    ///     两个 detour 打在同一地址会崩（nr-menuui 已有同样结论）。
    ///     每帧 tick 改挂到自建的 PlanetJem.Debugging.ImguiDrawer 实例的 OnGUI 上（Time.frameCount 去重）。
    ///   * 不再 HarmonyPatch UINowPlaying.SetTrackName —— AZX 挂钩了 TMP_Text.set_text / SetText，
    ///     现在曲名改由 tick 里直接写 UINowPlaying 的 TMP_Text 字段。
    ///   * 不再 HarmonyPatch LocalizationToolsHost.OnGUI（IMGUI 歌单面板没有实际用途，绘制并入同一个 tick 宿主）。
    ///   * 其余补丁目标都不在 AZX MinHook 列表中，保留（BGM 替换、歌单切换、暂停同步等核心功能不变）。
    /// </summary>
    [BepInPlugin(Guid, "NR Music Replace", "1.0.2")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "ronin.nrmusic328";
        public static BepInEx.Logging.ManualLogSource L;

        static readonly Harmony H = new Harmony(Guid);

        public override void Load()
        {
            L = Log;
            try
            {
                LogAzxCompatPlan();

                MusicReplace311.EnsureFolders();
                MusicReplace311.Enabled = Config.Bind("Music", "ReplaceMusic", true, "replace game music with files in BepInEx/plugins/music");
                MusicReplace311.FolderCfg = Config.Bind("Music", "MusicFolder", "", "music folder (blank = BepInEx/plugins/music)");
                MusicReplace311.VolumeCfg = Config.Bind("Music", "MusicVolume", 0.8f, "playback volume");
                MusicReplace311.ShowNames = Config.Bind("Music", "ShowTrackName", true, "show track name in phone/UI (may cause a small stutter)").Value;
                MusicReplace311.PlayMode = Config.Bind("Music", "PlayMode", "Sequential", "Sequential / Shuffle / Single");
                var nextKey = Config.Bind("Music", "NextTrackKey", "RightArrow", "manual next track key");
                var prevKey = Config.Bind("Music", "PrevTrackKey", "LeftArrow", "manual previous track key");
                try
                {
                    KeyCode k;
                    if (Enum.TryParse<KeyCode>(nextKey.Value, true, out k)) MusicReplace311.NextKey = k;
                    if (Enum.TryParse<KeyCode>(prevKey.Value, true, out k)) MusicReplace311.PrevKey = k;
                }
                catch { }

                // 兼容补丁（目标不在 AZX MinHook 列表）：音乐状态/曲名/暂停同步核心。
                Patch(typeof(PatchMusicTrackNameGetter311));   // MusicTrackEntry.get_TrackName
                Patch(typeof(PatchMusicLibraryName311));       // MusicLibrary.GetTrackInfo
                Patch(typeof(PatchMusicNowPlayingGetter311));  // MusicPlayer.get_NowPlaying
                Patch(typeof(MusicReplace311.AudioManagerNowPlayingPatch)); // AudioManager.get_NowPlaying
                Patch(typeof(MusicReplace311.PlayMusicSkip));  // AudioManager.PlayMusic（PA 音乐去重）
                Patch(typeof(PhonePauseSyncPatch));            // PhoneController.set_musicPlaying_

                // AZX 兼容宿主：替代 GodConstant.Update 的每帧 tick。
                Patch(typeof(MusicTickHostPatch));             // PlanetJem.Debugging.ImguiDrawer.OnGUI（自建实例）
                MusicTickHostPatch.EnsureCreated();
                Patch(typeof(MusicTickFallbackPatch));         // PlanetJem.Audio.MusicPlayer.Update（兜底 tick 源）

                int n = 0;
                StringBuilder list = new StringBuilder();
                foreach (var m in H.GetPatchedMethods())
                {
                    n++;
                    list.Append("\n  [patch] ")
                        .Append(m.DeclaringType != null ? m.DeclaringType.FullName : "?")
                        .Append('.').Append(m.Name);
                }
                L.LogInfo("MusicReplace328 (AZX-compat) loaded, patches=" + n + ", enabled=" + MusicReplace311.Enabled.Value
                    + ", tickHost=" + (MusicTickHostPatch.HostReady ? "ImguiDrawer.OnGUI" : "fallback-gamedrawer")
                    + list);
            }
            catch (Exception e) { L.LogError(e); }
        }

        /// <summary>把和 AZX MinHook 的冲突检查结果、每个被停用/改写的补丁写进 BepInEx 日志，便于排查。</summary>
        void LogAzxCompatPlan()
        {
            L.LogInfo("[azx-compat] ===== AZX 原生 MinHook 兼容说明 =====");
            L.LogInfo("[azx-compat] 冲突: PatchMusicReplace311 原目标 GodConstant.Update 与 AZX MinHook 相同 -> 已停用 HarmonyPatch；" +
                      "改由自建 PlanetJem.Debugging.ImguiDrawer 实例的 OnGUI 每帧 tick（Time.frameCount 去重）");
            L.LogInfo("[azx-compat] 兜底: 另挂 PlanetJem.Audio.MusicPlayer.Update 作为备用 tick 源（不在 AZX MinHook 列表，共用 frameCount 去重，不会重复执行）");
            L.LogInfo("[azx-compat] 隐患: PatchUINowPlayingSetName 原目标 UINowPlaying.SetTrackName 属于 UI 文本显示链路（AZX MinHook 占了 TMP_Text.set_text/SetText）" +
                      " -> 已停用 HarmonyPatch；改为 tick 内直接写 UINowPlaying.textLabels_ 的 TMP_Text 字段，不再 detour 任何 UI 文本方法");
            L.LogInfo("[azx-compat] 改写: PhonePanelGuiTop 原目标 PlanetJem.Localization.LocalizationToolsHost.OnGUI -> 已停用 HarmonyPatch；" +
                      "IMGUI 歌单面板并入同一个 ImguiDrawer tick 宿主（面板绘制开关仍为关闭）");
            L.LogInfo("[azx-compat] 保留(不在 AZX MinHook 列表): MusicTrackEntry.get_TrackName, MusicLibrary.GetTrackInfo, MusicPlayer.get_NowPlaying, " +
                      "AudioManager.get_NowPlaying, AudioManager.PlayMusic, PhoneController.set_musicPlaying_");
            L.LogInfo("[azx-compat] 保持禁用: 手动切歌补丁 PatchMusicManualSwitchDisabled（历史 coreclr 访问冲突，本就不挂 HarmonyPatch）");
            L.LogInfo("[azx-compat] 核心功能保留: BGM 替换/歌单状态切换/自动播完切歌/预载/暂停同步");
        }

        void Patch(Type t)
        {
            try { H.CreateClassProcessor(t, true).Patch(); }
            catch (Exception e) { L.LogWarning("patch " + t.Name + " failed: " + e.GetBaseException().Message); }
        }
    }
}
