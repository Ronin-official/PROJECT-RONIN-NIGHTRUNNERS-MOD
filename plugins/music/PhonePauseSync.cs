using System;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace Ronin.NRProjectRonin
{
    /// <summary>
    /// 手机暂停同步（事件驱动）：补丁 PhoneController.set_musicPlaying_，
    /// 手机里按暂停/播放时立刻同步我们的 AudioSource。零轮询。
    /// </summary>
    [HarmonyPatch(typeof(PlanetJem.Phone.PhoneController), "set_musicPlaying_")]
    internal static class PhonePauseSyncPatch
    {
        static void Postfix(bool __0)
        {
            try
            {
                var src = MusicReplace311.ActiveSrc();
                if (src == null) return;

                if (!__0)
                {
                    if (src.isPlaying) src.Pause();
                }
                else
                {
                    src.UnPause();
                }
            }
            catch { }
        }
    }
}
