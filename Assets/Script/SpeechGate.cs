using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Lets the flow wait until Kebbi has finished a line instead of moving on after a fixed time: every line stops the
// one before, so a stage that moves on while Kebbi still speaks cuts its instructions off.
//
// Every line spoken through Nuwa.startTTS, from any script, gets a number (Nuwa.onStartTTs). A line is done when
// the robot reports the end of its speech (Nuwa.onTTSComplete), when its time runs out (a fallback in case the
// report never comes: Chinese characters / 3 + 2 s, English words / 2.5 + 2 s), or when a newer line replaced it.
// While the app is muted nothing is spoken and a line simply lasts its time.
//
// The robot may also report the end of a line it was told to stop: the stopTTS before each new line can bring one
// in just after the new line starts. Reports that arrive before the current line started, or within
// MinLineSeconds of its start, are therefore not taken as its end.
public class SpeechGate : MonoBehaviour
{
    private const float ChineseCharsPerSecond = 3f;
    private const float EnglishWordsPerSecond = 2.5f;
    private const float TimeoutMarginSeconds = 2f;
    // Measured on the robot: an 8-character line took 2.35 s from startTTS to its end report.
    private const float MinLineSeconds = 0.8f;

    private static SpeechGate s_instance;

    // the latest line's number, and the highest number known to be done (main thread)
    private static int s_line;
    private static int s_doneLine;
    private static float s_lineStart, s_lineTimeout;
    private static bool s_lineMuted;
    private static bool s_speakingMuted;

    // end reports from the robot, counted on its thread; s_seenReports is how many the main thread has looked at
    private static int s_reports;
    private static int s_seenReports;

    private static readonly List<KeyValuePair<int, Action>> s_waiters = new List<KeyValuePair<int, Action>>();

    // The number of the line now being spoken (or last spoken).
    public static int CurrentLine => s_line;

    public static void Install(Transform parent)
    {
        if (s_instance != null)
            return;
        var go = new GameObject("SpeechGate");
        go.transform.SetParent(parent, false);
        s_instance = go.AddComponent<SpeechGate>();
        Nuwa.onStartTTs += OnLineStarted;
        Nuwa.onTTSComplete += OnRobotReportedEnd;
    }

    private void OnDestroy()
    {
        if (s_instance != this)
            return;
        Nuwa.onStartTTs -= OnLineStarted;
        Nuwa.onTTSComplete -= OnRobotReportedEnd;
        s_instance = null;
    }

    // Stops what is being said, speaks this line and returns its number.
    public static int Speak(string text)
    {
        if (string.IsNullOrEmpty(text))
            return s_line;
        Nuwa.stopTTS();
        if (Nuwa.Muted)
        {
            // startTTS speaks nothing and announces no line: count the line here, to last its time
            s_speakingMuted = true;
            OnLineStarted(text);
            s_speakingMuted = false;
            return s_line;
        }
        Nuwa.startTTS(text);
        return s_line;
    }

    // Speaks the line and calls onDone (on the main thread) once it is done.
    public static int SpeakThen(string text, Action onDone)
    {
        int line = Speak(text);
        When(line, onDone);
        return line;
    }

    // Calls onDone (on the main thread) once this line is done: at once if it already is.
    public static void When(int line, Action onDone)
    {
        if (onDone == null)
            return;
        if (Done(line))
            onDone();
        else
            s_waiters.Add(new KeyValuePair<int, Action>(line, onDone));
    }

    // Whether this line has been finished, has run out of time, or was replaced by a newer one.
    public static bool Done(int line)
    {
        return line < s_line || line <= s_doneLine;
    }

    public static IEnumerator WaitFor(int line)
    {
        while (!Done(line))
            yield return null;
    }

    private static void OnLineStarted()
    {
        OnLineStarted(Nuwa.LastTTS);
    }

    private static void OnLineStarted(string text)
    {
        s_line++;
        s_lineStart = Time.unscaledTime;
        s_lineTimeout = EstimateSeconds(text) + TimeoutMarginSeconds;
        s_lineMuted = s_speakingMuted;
        // reports that came in before this line started belong to earlier lines
        s_seenReports = Volatile.Read(ref s_reports);
    }

    // On the robot's thread.
    private static void OnRobotReportedEnd(bool error)
    {
        Interlocked.Increment(ref s_reports);
    }

    private void Update()
    {
        if (s_doneLine < s_line)
        {
            float elapsed = Time.unscaledTime - s_lineStart;
            int reports = Volatile.Read(ref s_reports);
            if (reports != s_seenReports)
            {
                s_seenReports = reports;
                if (!s_lineMuted && elapsed >= MinLineSeconds)
                    s_doneLine = s_line;
            }
            if (s_doneLine < s_line && elapsed >= s_lineTimeout)
            {
                if (!s_lineMuted)
                    Debug.LogWarning($"[TTS] no end report after {elapsed:0.0} s: taking line {s_line} as done");
                s_doneLine = s_line;
            }
        }

        if (s_waiters.Count == 0)
            return;
        for (int i = 0; i < s_waiters.Count; i++)
        {
            var waiter = s_waiters[i];
            if (!Done(waiter.Key))
                continue;
            s_waiters.RemoveAt(i--);
            waiter.Value();
        }
    }

    // How long the robot takes to say this line, in the language it will be spoken in.
    public static float EstimateSeconds(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0f;
        string english = Nuwa.English != null ? Nuwa.English(text) : null;
        if (english != null)
        {
            int words = english.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            return words / EnglishWordsPerSecond;
        }
        int chars = 0;
        foreach (char c in text)
            if (char.IsLetterOrDigit(c))
                chars++;
        return chars / ChineseCharsPerSecond;
    }
}
