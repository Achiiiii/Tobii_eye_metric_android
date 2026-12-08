using System.Collections.Generic;
using UnityEngine;

// Reminds the user to open their eyes when the lids close part way during the test. With the upper lids
// lowered the webcam gaze reads low (measured on the robot: 7% less eye openness than the user's own
// normal moved the gaze about 80 px down on average, up to 200 px), and squinting harder makes it scatter.
// So while the eyes are narrowed, the robot asks for them to be opened (voice only), gaze samples are not
// used and gaze selection holds where it is; it all carries on once the eyes are open again.
//
// The user's own normal openness is taken as a high percentile of their openness since the test began
// (people start with their eyes open; the percentile keeps a short squint from lowering it).
public class EyeOpenGuide : MonoBehaviour
{
    private const float EnterRatio = 0.93f;
    private const float ExitRatio = 0.96f;
    private const float EnterSustainSeconds = 1f;
    private const float ExitSustainSeconds = 0.4f;
    // Openness is judged on its median over this window, so a blink or a noisy frame does not count.
    private const float WindowSeconds = 1f;
    private const float BaselinePercentile = 0.7f;
    // Openness needed before a normal can be told: about 3 s of tracking.
    private const int BaselineMinSamples = 90;
    private const int BaselineMaxSamples = 3000;
    private const float RepeatSeconds = 6f;

    public const string ReminderText = "眼睛睜大，看著螢幕";

    // True while reminding.
    public static bool Active { get; private set; }

    private HeadFollow _head;
    private MetricTest _metricTest;

    private readonly List<float> _baseline = new List<float>();
    private readonly Queue<(float time, float value)> _window = new Queue<(float, float)>();
    private readonly List<float> _sort = new List<float>();
    private float _normal;
    private bool _inTest;
    private float _lowSince = -1f, _openSince = -1f;
    private float _spokenAt;
    private float _startedAt;

    public static EyeOpenGuide Create(Transform parent, HeadFollow head, MetricTest metricTest)
    {
        var go = new GameObject("EyeOpenGuide");
        go.transform.SetParent(parent, false);
        var guide = go.AddComponent<EyeOpenGuide>();
        guide._head = head;
        guide._metricTest = metricTest;
        return guide;
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        bool inTest = _metricTest.gameObject.activeInHierarchy && _head.Calibrated;
        if (inTest != _inTest)
        {
            _inTest = inTest;
            ResetState();
        }
        if (!inTest)
            return;

        float value = GazeStability.EyeOpenness;
        if (float.IsNaN(value) || !_head.HasFace || GazeStability.Blinking)
            return;
        _window.Enqueue((now, value));
        while (_window.Count > 0 && now - _window.Peek().time > WindowSeconds)
            _window.Dequeue();
        if (_baseline.Count < BaselineMaxSamples)
        {
            _baseline.Add(value);
            if (_baseline.Count >= BaselineMinSamples && _baseline.Count % 30 == 0)
                _normal = Percentile(_baseline, BaselinePercentile);
        }
        if (_normal <= 0f || _window.Count < 5)
            return;

        float ratio = WindowMedian() / _normal;
        if (!Active)
        {
            // the position guide pauses the test already
            if (ratio >= EnterRatio || PositionGuide.Active)
            {
                _lowSince = -1f;
                return;
            }
            if (_lowSince < 0f)
                _lowSince = now;
            if (now - _lowSince >= EnterSustainSeconds)
                Begin(now, ratio);
            return;
        }

        if (PositionGuide.Active)
        {
            End(now, "position guide");
            return;
        }
        if (ratio < ExitRatio)
        {
            _openSince = -1f;
            if (now - _spokenAt >= RepeatSeconds)
                Speak(now);
            return;
        }
        if (_openSince < 0f)
            _openSince = now;
        if (now - _openSince >= ExitSustainSeconds)
            End(now, $"eyes open ({ratio:0.00})");
    }

    private void Begin(float now, float ratio)
    {
        Active = true;
        GazeStability.EyesNarrowed = true;
        _startedAt = now;
        _openSince = -1f;
        Speak(now);
        Debug.Log($"[OPEN] narrowed: {ratio:0.00} of normal {_normal:0.00}; reminding, gaze held");
    }

    private void End(float now, string why)
    {
        Active = false;
        GazeStability.EyesNarrowed = false;
        _lowSince = -1f;
        _openSince = -1f;
        Debug.Log($"[OPEN] reminder over after {now - _startedAt:0.0} s: {why}");
    }

    private void Speak(float now)
    {
        _spokenAt = now;
        Nuwa.stopTTS();
        Nuwa.startTTS(ReminderText);
    }

    private void ResetState()
    {
        if (Active)
            End(Time.unscaledTime, "test left");
        _baseline.Clear();
        _window.Clear();
        _normal = 0f;
        _lowSince = _openSince = -1f;
    }

    private void OnDisable()
    {
        if (Active)
            End(Time.unscaledTime, "disabled");
    }

    private float WindowMedian()
    {
        _sort.Clear();
        foreach (var s in _window)
            _sort.Add(s.value);
        _sort.Sort();
        return _sort[_sort.Count / 2];
    }

    private float Percentile(List<float> values, float p)
    {
        _sort.Clear();
        _sort.AddRange(values);
        _sort.Sort();
        return _sort[Mathf.Clamp((int)(p * (_sort.Count - 1)), 0, _sort.Count - 1)];
    }
}
