using Tobii;
using UnityEngine;

public class DetectDistance : MonoBehaviour
{
    public enum DistanceZone
    {
        TooFar,
        InRange,
        TooClose
    }

    // Accepted head-to-display distance; the same range as the original check (0.5 < 1 - distance < 0.7).
    public const float MinDistanceMeters = 0.3f;
    public const float MaxDistanceMeters = 0.5f;
    public const float HoldSeconds = 3f;
    // A zone change must persist this long before guidance switches, so the boundary doesn't flicker.
    private const float ZoneSettleSeconds = 0.4f;
    private const float ReminderSeconds = 5f;
    private const float MinSpeechGapSeconds = 3f;
    private const float IntroSpeechSeconds = 8f;
    // An eye-level mismatch must last this long before it is reported, and be gone this long before
    // it is cleared, so a passing lean does not flash the notice.
    private const float EyeLevelShowSeconds = 1f;
    private const float EyeLevelClearSeconds = 0.4f;
    // Changing the seat or the robot's stand takes a while: remind less often.
    private const float EyeLevelReminderSeconds = 10f;

    public GameObject headGO;
    public GameObject displayGO;
    public GameObject canvasTrackBox;
    public GazeCalibrationManager gazeCalibrationManager;
    public event System.Action HeadPositionConfirmed;

    public bool IsChecking => _locker;
    public float DistanceMeters { get; private set; }
    public DistanceZone Zone { get; private set; } = DistanceZone.TooFar;
    public float HoldProgress => Mathf.Clamp01(_validateTime / HoldSeconds);
    // Set by EyeMetricFlow. The head position is only confirmed while the user's eyes are within the
    // height the robot's head can tilt to.
    [System.NonSerialized] public HeadFollow HeadFollow;
    // +1 eyes too high for the robot, -1 too low, 0 fine (settled).
    public int EyeLevel { get; private set; }
    public bool PositionOk => Zone == DistanceZone.InRange && EyeLevel == 0;

    private float _validateTime;
    private bool _locker = false;
    private bool _zoneKnown = false;
    private DistanceZone _pendingZone;
    private float _pendingSince;
    private float _lastGuidanceTime;
    private float _nextSpeechTime;
    private int _pendingEyeLevel;
    private float _eyeLevelSince;
    // The opening instructions' line (SpeechGate): the position is not confirmed, and no guidance is spoken over
    // them, until they have been said in full.
    private int _introLine;
    // The latest line spoken here: the confirmation waits for it too.
    private int _lastLine;

    void Update()
    {
        if (!_locker)
            return;

        float headZ = headGO.transform.position.z;
        float displayZ = displayGO.transform.position.z;

        DistanceMeters = Mathf.Abs(headZ - displayZ);

        var rawZone = DistanceMeters > MaxDistanceMeters ? DistanceZone.TooFar
            : DistanceMeters < MinDistanceMeters ? DistanceZone.TooClose
            : DistanceZone.InRange;
        int rawEyeLevel = HeadFollow != null ? HeadFollow.EyeLevelMismatch : 0;
        UpdateZone(rawZone);
        UpdateEyeLevel(rawEyeLevel);

        if (rawZone == DistanceZone.InRange && rawEyeLevel == 0 && EyeLevel == 0) _validateTime += Time.deltaTime;
        else _validateTime = 0;
        // held long enough, but still speaking: stay full until the line has been said
        if (_validateTime >= HoldSeconds && !SpeechGate.Done(_lastLine))
            _validateTime = HoldSeconds;
        else if (_validateTime >= HoldSeconds)
        {
            _validateTime = 0;
            _locker = false;

            canvasTrackBox.SetActive(false);
            HeadPositionConfirmed?.Invoke();
            Debug.Log("validate");
        }
    }

    public void OpenLock()
    {
        _validateTime = 0;
        _zoneKnown = false;
        EyeLevel = 0;
        _pendingEyeLevel = 0;
        _locker = true;
        PlayTTS("請將頭部距離機器人大約四十公分，臉部與螢幕保持平行。調整到畫面變成綠色後，請保持不動");
        _introLine = _lastLine;
        _nextSpeechTime = Time.time + IntroSpeechSeconds;
    }

    public void CloseLock()
    {
        _locker = false;
        _validateTime = 0;
    }

    private void UpdateZone(DistanceZone rawZone)
    {
        if (!_zoneKnown)
        {
            _zoneKnown = true;
            Zone = rawZone;
            _pendingZone = rawZone;
            _lastGuidanceTime = Time.time;
            return;
        }

        if (rawZone != _pendingZone)
        {
            _pendingZone = rawZone;
            _pendingSince = Time.time;
        }

        if (_pendingZone != Zone && Time.time - _pendingSince >= ZoneSettleSeconds)
        {
            Zone = _pendingZone;
            SpeakGuidance();
        }
        else if (Zone != DistanceZone.InRange && Time.time - _lastGuidanceTime >= ReminderSeconds)
        {
            SpeakGuidance();
        }
        else if (Zone == DistanceZone.InRange && EyeLevel != 0 && Time.time - _lastGuidanceTime >= EyeLevelReminderSeconds)
        {
            SpeakGuidance();
        }
    }

    private void UpdateEyeLevel(int raw)
    {
        if (raw != _pendingEyeLevel)
        {
            _pendingEyeLevel = raw;
            _eyeLevelSince = Time.time;
        }
        float settle = _pendingEyeLevel == 0 ? EyeLevelClearSeconds : EyeLevelShowSeconds;
        if (_pendingEyeLevel == EyeLevel || Time.time - _eyeLevelSince < settle)
            return;
        EyeLevel = _pendingEyeLevel;
        if (EyeLevel != 0)
            Debug.Log($"[HEIGHT] user sits too {(EyeLevel > 0 ? "high" : "low")}: {HeadFollow.EyeElevationDeg:0.0} deg from the robot's level line of sight; head position check held");
        else
            Debug.Log("[HEIGHT] eye level fine again");
        // Distance guidance comes first; the height is spoken once the distance is right.
        if (Zone == DistanceZone.InRange)
            SpeakGuidance();
    }

    private void SpeakGuidance()
    {
        // Counted even when speech is suppressed so reminders stay spaced out.
        _lastGuidanceTime = Time.time;
        if (Time.time < _nextSpeechTime || !SpeechGate.Done(_introLine))
            return;

        switch (Zone)
        {
            case DistanceZone.TooFar:
                PlayTTS("請往前靠近一點");
                break;
            case DistanceZone.TooClose:
                PlayTTS("請往後遠離一點");
                break;
            default:
                if (EyeLevel > 0)
                    PlayTTS("眼睛比凱比的鏡頭高，請把凱比墊高，例如放在書本或盒子上，或把座椅調低");
                else if (EyeLevel < 0)
                    PlayTTS("眼睛比凱比的鏡頭低，請把座椅調高，或把凱比放低");
                else
                    PlayTTS("很好，請保持不動");
                break;
        }
        _nextSpeechTime = Time.time + MinSpeechGapSeconds;
    }

    private void PlayTTS(string text)
    {
        if (text == "")
            return;
        _lastLine = SpeechGate.Speak(text);
    }
}
