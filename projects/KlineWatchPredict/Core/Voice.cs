using System;
using System.Threading.Tasks;

namespace KlineWatch;

/// <summary>
/// Windows 自带 SAPI 语音朗读（SAPI.SpVoice）。不依赖额外 NuGet；
/// 没有安装语音或 COM 不可用时静默失败，不影响盯盘。
/// </summary>
public static class Voice
{
    private static readonly object Gate = new();
    public static bool Enabled { get; set; } = true;

    public static void Speak(string text)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(text)) return;
        _ = Task.Run(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return;
                dynamic voice = Activator.CreateInstance(type)!;
                lock (Gate)
                {
                    voice.Speak(text, 0);
                }
            }
            catch
            {
                // 语音不可用时静默
            }
        });
    }
}
