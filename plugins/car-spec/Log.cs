using System.Collections.Generic;

namespace Ronin.CarSpecCalibrate;

internal static class Log
{
    static readonly HashSet<string> Seen = new HashSet<string>();
    static readonly object Gate = new object();

    /// <summary>Same diagnostic key logged only once (avoids per-frame spam).</summary>
    public static void Once(string key, string message)
    {
        bool first;
        lock (Gate) { first = Seen.Add(key ?? message); }
        if (first) Plugin.L?.LogInfo(message);
    }

    public static void Info(string message) => Plugin.L?.LogInfo(message);
    public static void Warn(string message) => Plugin.L?.LogWarning(message);
    public static void Error(string message) => Plugin.L?.LogError(message);

    public static void Debug(string message)
    {
        if (Plugin.DebugLog != null && Plugin.DebugLog.Value) Plugin.L?.LogInfo(message);
    }
}
