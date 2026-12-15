using UnityEngine;

// Each new symbol appears alone; the four options come in once the user has looked at it, so the
// gaze correction gets a clean look at the centre on nearly every trial (with the options showing,
// a quarter of trials were lost to fixations that sat nearer an option).
// The wait counts from when the robot's head is still - HeadFollow may correct just after an
// answer, and gaze while the screen moves is useless - with an overall cap.
// In practice (MetricTest.RevealOnLookOnly) there is no cap: only the gaze cursor resting on the
// symbol brings them in.
public class OptionReveal : MonoBehaviour
{
    private const float WaitAfterStillSeconds = 1.2f;
    private const float MaxWaitSeconds = 2f;
    // RevealOnLookOnly: the gaze cursor within this far of the symbol (1024-wide layout px; the answer
    // E's above and below are about 176 away), this long, on fresh samples.
    private const float LookRadius = 110f;
    private const float LookSeconds = 0.3f;
    private const float SampleFreshSeconds = 0.25f;

    private MetricTest _metricTest;
    private DriftCorrector _drift;
    private HeadFollow _head;
    private FollowGazePoint2D _pointer;

    private bool _waiting;
    private float _shownAt;
    private float _stillSince = -1f;
    private float _onSymbolSince = -1f;
    private float _lastSampleAt = -100f;

    public static OptionReveal Create(Transform parent, MetricTest metricTest, DriftCorrector drift, HeadFollow head, FollowGazePoint2D pointer)
    {
        var go = new GameObject("OptionReveal");
        go.transform.SetParent(parent, false);
        // Inactive until wired: AddComponent would otherwise run OnEnable with null references.
        go.SetActive(false);
        var reveal = go.AddComponent<OptionReveal>();
        reveal._metricTest = metricTest;
        reveal._drift = drift;
        reveal._head = head;
        reveal._pointer = pointer;
        go.SetActive(true);
        return reveal;
    }

    private void OnEnable()
    {
        _metricTest.SymbolShown += OnSymbolShown;
        _pointer.RawSampleAdded += OnSample;
    }

    private void OnDisable()
    {
        _metricTest.SymbolShown -= OnSymbolShown;
        _pointer.RawSampleAdded -= OnSample;
    }

    private void OnSample(Vector2 raw)
    {
        _lastSampleAt = Time.unscaledTime;
    }

    private void OnSymbolShown()
    {
        GazeSelectionGate.Open();
        _waiting = true;
        _shownAt = Time.unscaledTime;
        _stillSince = -1f;
        _onSymbolSince = -1f;
    }

    private void Update()
    {
        if (!_waiting)
            return;
        if (!_metricTest.gameObject.activeInHierarchy)
        {
            _waiting = false;
            GazeSelectionGate.Open();
            return;
        }
        // Brought in by someone else (V3Practice giving up on the look).
        if (_metricTest.OptionsVisible)
        {
            _waiting = false;
            return;
        }
        if (_metricTest.RevealOnLookOnly)
        {
            UpdateLookOnly();
            return;
        }
        // Nothing to learn from with the correction off: show the options straight away.
        if (!_drift.Enabled)
        {
            Reveal("correction off");
            return;
        }
        // While the user is walked back into place answering is paused anyway.
        if (PositionGuide.Active)
            return;

        float now = Time.unscaledTime;
        if (_head.IsMoving)
            _stillSince = -1f;
        else if (_stillSince < 0f)
            _stillSince = now;

        if (_drift.CentreLookFound)
        {
            // The user is looking at the symbol right now: an answer must start with the gaze
            // moving away from it (GazeSelectionGate).
            GazeSelectionGate.Close(_pointer);
            Reveal("looked at the symbol");
        }
        else if (_stillSince >= 0f && now - _stillSince >= WaitAfterStillSeconds)
            Reveal("waited");
        else if (now - _shownAt >= MaxWaitSeconds)
            Reveal("cap");
    }

    // Only a real look: the gaze cursor held on the symbol.
    private void UpdateLookOnly()
    {
        if (PositionGuide.Active)
        {
            _onSymbolSince = -1f;
            return;
        }
        float now = Time.unscaledTime;
        bool fresh = now - _lastSampleAt <= SampleFreshSeconds;
        bool on = fresh && _pointer.gameObject.activeInHierarchy && OnSymbol();
        if (!on)
            _onSymbolSince = -1f;
        else if (_onSymbolSince < 0f)
            _onSymbolSince = now;
        else if (now - _onSymbolSince >= LookSeconds)
        {
            GazeSelectionGate.Close(_pointer);
            Reveal("gaze held on the symbol");
        }
    }

    private bool OnSymbol()
    {
        var rect = _metricTest.blackRT;
        var canvas = rect.GetComponentInParent<Canvas>().rootCanvas;
        Camera camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        Vector2 symbol = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
        float radius = LookRadius * Screen.width / V3.W;
        return Vector2.Distance(_pointer.DisplayedScreenPosition, symbol) <= radius;
    }

    private void Reveal(string reason)
    {
        _waiting = false;
        _metricTest.SetOptionsVisible(true);
        Debug.Log($"[REVEAL] options after {Time.unscaledTime - _shownAt:0.00} s ({reason})");
    }
}
