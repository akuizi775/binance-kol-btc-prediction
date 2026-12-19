using System;
using System.Media;
using System.Reflection;

namespace PredictionBacktester;

/// <summary>
/// 语音播报 + 提示音降级。
/// 优先用 Windows 自带 SAPI（中文 Huihui），失败时退化为系统提示音，
/// 这样即使语音引擎不可用，也能听见提醒。
/// </summary>
public static class Speech
{
    private static object? _voice;
    private static Type? _type;
    private static readonly object _lock = new();
    private static bool _sapiBroken;
    private static string? _hintWav;

    public static bool Enabled { get; set; } = true;

    public static void Speak(string text)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(text)) return;

        lock (_lock)
        {
            if (!_sapiBroken)
            {
                try
                {
                    if (_voice is null)
                    {
                        _type = Type.GetTypeFromProgID("SAPI.SpVoice");
                        if (_type is not null)
                            _voice = Activator.CreateInstance(_type);
                        if (_voice is null)
                            _sapiBroken = true;
                    }

                    if (!_sapiBroken)
                    {
                        // Speak(string, flags)。1 = 异步播放，不阻塞 UI
                        _type!.InvokeMember("Speak", BindingFlags.InvokeMethod, null, _voice,
                            new object[] { text, 1 });
                        return;
                    }
                }
                catch
                {
                    _sapiBroken = true;
                }
            }

            PlayHint();
        }
    }

    /// <summary>语音不可用时的提示音。</summary>
    public static void PlayHint()
    {
        try
        {
            _hintWav ??= FindHintWav();
            if (_hintWav is null) return;
            using var player = new SoundPlayer(_hintWav);
            player.Play();
        }
        catch { }
    }

    private static string? FindHintWav()
    {
        string[] candidates =
        {
            @"C:\Windows\Media\Windows Notify.wav",
            @"C:\Windows\Media\notify.wav",
            @"C:\Windows\Media\Windows Ding.wav",
            @"C:\Windows\Media\chimes.wav",
            @"C:\Windows\Media\Windows Message Nudge.wav",
        };
        foreach (var c in candidates)
            if (System.IO.File.Exists(c)) return c;
        return null;
    }
}
