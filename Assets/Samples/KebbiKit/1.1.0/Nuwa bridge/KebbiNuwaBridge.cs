using UnityEngine;

// Connects KebbiKit to this project's Nuwa Unity plugin (Assets/Plugins/Nuwa/Nuwa.cs). It sits in Assets so it can see
// the plugin, and connects itself when the app starts: nothing to call.
public static class KebbiNuwaBridge
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Connect()
    {
        KebbiRobot.SetMotor = (id, deg, speed) => Nuwa.setMotorPositionInDegree(id, deg, speed);
        KebbiRobot.GetMotor = id => Nuwa.getMotorPresentPossitionInDegree(id);
        KebbiRobot.Speak = text => Nuwa.startTTS(text);
        KebbiRobot.EnableLed = (id, on) => Nuwa.enableLed((Nuwa.LEDPosition)id, on);
        KebbiRobot.SetLedColor = (id, color) => Nuwa.setLedColor((Nuwa.LEDPosition)id, color);
        KebbiRobot.LedBreath = (id, interval, ratio) => Nuwa.enableLedBreath((Nuwa.LEDPosition)id, interval, ratio);
        KebbiRobot.SystemLed = on => { if (on) Nuwa.enableSystemLED(); else Nuwa.disableSystemLED(); };
        // the plugin does not say which line it speaks; the Nuwa.cs of SPPB and the eye apps keeps it in a LastTTS field
        // (read by reflection, so this file compiles against a Nuwa.cs without it too: there the text is null)
        var lastTts = typeof(Nuwa).GetField("LastTTS", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Nuwa.onStartTTs += () => KebbiRobot.RaiseSpeechStarted(lastTts?.GetValue(null) as string);
        Nuwa.onTTSComplete += _ => KebbiRobot.RaiseSpeechEnded();
    }
}
