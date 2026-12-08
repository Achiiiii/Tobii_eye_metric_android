using UnityEngine;
using UnityEngine.UI;

public class ButtonTrigger : MonoBehaviour
{
    // After any selection every dwell button pauses briefly, so a gaze left resting on an option
    // (e.g. when the next question appears) starts a fresh dwell instead of firing immediately.
    private const float SelectionCooldownSeconds = 1f;
    private static float s_cooldownUntil;
    // Set while PositionGuide walks the user back into place: no gaze selection meanwhile.
    public static bool Paused;

    Button btn;
    RectTransform rect;
    public AudioSource audioSource;
    private bool _isEnter = false;
    private float _dwellTime = 0f;
    private float _exitTime = 0f;
    private readonly float _triggerTime = 1.5f;

    // For drawing: whether the gaze is on the button, and how far its dwell has got (0-1).
    public bool Gazed => _isEnter;
    public float Progress => _dwellTime / _triggerTime;
    // Brief gaze jitter outside the button should not throw away dwell progress: it holds for the grace time, then
    // runs back at DrainRate times the speed it built up, so a gaze that wanders off and comes back carries on from
    // what is left instead of starting over. Glancing between options still cannot add up to a selection: each look
    // away longer than the grace loses twice what the same time looking would gain.
    private readonly float _exitGraceTime = 0.3f;
    private const float DrainRate = 2f;

    void Start()
    {
        rect = gameObject.GetComponent<RectTransform>();
        btn = gameObject.GetComponent<Button>();
        BoxCollider2D boxCollider = gameObject.AddComponent<BoxCollider2D>();
        float pivotX = rect.pivot.x;
        float pivotY = rect.pivot.y;
        float offsetX = 0;
        float offsetY = 0;
        switch (pivotX)
        {
            case 0:
                offsetX = rect.sizeDelta.x / 2;
                break;
            case 0.5f:
                offsetX = 0;
                break;
            case 1:
                offsetX = rect.sizeDelta.x / 2 * -1;
                break;
        }
        switch (pivotY)
        {
            case 0:
                offsetY = rect.sizeDelta.y / 2;
                break;
            case 0.5f:
                offsetY = 0;
                break;
            case 1:
                offsetY = rect.sizeDelta.y / 2 * -1;
                break;
        }
        boxCollider.offset = new Vector2(offsetX, offsetY);
        boxCollider.isTrigger = true;
        boxCollider.size = new Vector2(rect.sizeDelta.x, rect.sizeDelta.y);
        btn.onClick.AddListener(ClickAudio);
    }

    void Update()
    {
        if (!_isEnter && _dwellTime <= 0f)
            return;
        // no selection now: nothing builds up, and nothing left over is kept
        if (Paused || Time.time < s_cooldownUntil || !btn.IsInteractable() || (_isEnter && !GazeSelectionGate.Allows()))
        {
            if (_dwellTime > 0f)
                ResetDwell();
            return;
        }
        // the head moving or the eyes narrowed: the gaze dot is held, so is the dwell - neither filling nor
        // draining (through a blink the dot stays on the option and the dwell carries on)
        if (GazeStability.DwellHold)
            return;

        if (_isEnter)
        {
            _exitTime = 0f;
            _dwellTime += Time.deltaTime;
            GazeDwellIndicator.Report(this, _dwellTime / _triggerTime);
            if (_dwellTime >= _triggerTime)
                Trigger();
            return;
        }

        _exitTime += Time.deltaTime;
        if (_exitTime < _exitGraceTime)
            return;
        _dwellTime -= Time.deltaTime * DrainRate;
        if (_dwellTime <= 0f)
            ResetDwell();
        else if (!GazeDwellIndicator.ShowsOther(this))
            // the ring on the gaze dot runs back with it, unless the eyes are already filling another button
            GazeDwellIndicator.Report(this, _dwellTime / _triggerTime);
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        _isEnter = true;
    }

    private void OnTriggerExit2D(Collider2D other)
    {
        _isEnter = false;
    }

    private void Trigger()
    {
        s_cooldownUntil = Time.time + SelectionCooldownSeconds;
        _dwellTime = 0f;
        _exitTime = 0f;
        GazeDwellIndicator.Complete();
        btn.onClick.Invoke();
    }

    private void ResetDwell()
    {
        _dwellTime = 0f;
        _exitTime = 0f;
        GazeDwellIndicator.Release(this);
    }

    private void ClickAudio()
    {
        if (audioSource)
            audioSource.Play();
    }

    void OnDisable()
    {
        _isEnter = false;
        ResetDwell();
    }
}
