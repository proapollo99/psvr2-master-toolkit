namespace FramePacer.Core;

/// <summary>Sprachausgabe ueber die Windows-Stimme (SAPI) – fuer Tests mit aufgesetzter Brille.</summary>
public static class Speech
{
    static object _voice;
    static readonly object Gate = new();

    public static void Say(string text, bool interrupt = false)
    {
        lock (Gate)
        {
            try
            {
                _voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice"));
                _voice?.GetType().InvokeMember("Speak", System.Reflection.BindingFlags.InvokeMethod, null, _voice, new object[] { text, interrupt ? 1 | 2 : 1 });
            }
            catch { }
        }
    }

    /// <summary>Wartet, bis die laufende Ansage zu Ende ist (hoechstens maxMs).</summary>
    public static void Wait(int maxMs = 15000)
    {
        try { _voice?.GetType().InvokeMember("WaitUntilDone", System.Reflection.BindingFlags.InvokeMethod, null, _voice, new object[] { maxMs }); } catch { }
    }
}
