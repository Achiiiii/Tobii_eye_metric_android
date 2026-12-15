using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using Tobii;
using UnityEngine;
using UnityEngine.UI;

// The practice before the first test round, on the test page itself and looking exactly like it: the same symbol,
// answer E's, option reveal, gaze dwell and head / eye guides (MetricTest.StartPractice), at level 2 so the opening is
// easy to see. V3Test's status row says "練習" and shows no level. Kebbi only speaks; nothing is written on the page.
// A guide cursor (the gaze cursor's twin in violet, with a faint trail) shows where to look; while it demonstrates,
// the answer E's take no gaze (MetricTest.AnswersHeld).
//   1  led, one step at a time, each waiting until it is done:
//      1  "look at the middle E": the cursor rests on the middle E until the user's gaze cursor is held on it, which
//         alone brings the answer E's in (MetricTest.RevealOnLookOnly); not done, they come in when the step gives up;
//      2  "the E opens right": the cursor sways at the middle E's open side;
//      3  "follow the cursor to the right E": the cursor slides there (0.9 s) and waits; the answer E's take the gaze
//         from then, and choosing the right one completes it.
//      A step not done in 6 s after its words is said and shown again, twice at most, then the practice goes on.
//      "看這裡" in violet, white-edged, stays by the cursor while it rests on an E or leads to one (not while it sways).
//   2  alone, no cursor; 6 s without an answer, or a wrong one, brings step 3 (from the middle E to the answer), twice
//      at most.
// Right: the test's neutral "taken" ring, a green check on the answer and "選對了". Wrong shows nothing. Practice
// answers are not recorded anywhere. Then V3Setup's page: the E's get smaller, choose the closest, "開始測驗".
// In the test itself it only speaks, never right or wrong: the rule once as each round's first symbol appears, and
// "choose the closest" when a symbol has gone unanswered for a while.
public class V3Practice : MonoBehaviour
{
    private const int PracticeLevel = 2;            // 96 px, clear of the answer E's
    private const float StepWaitSeconds = 6f;       // after the words, before a step is said and shown again
    private const int LedRepeats = 2;               // trial 1: times a step is said again
    private const int AloneHints = 2;               // trial 2: times the cursor leads the way
    private const float SwaySeconds = 1.5f;         // step 2: the sway shown at least this long
    private const float SlideDelay = 0.5f, SlideSeconds = 0.9f;
    private const float RightPauseSeconds = 1.8f;
    private const float NudgeAfterSeconds = 10f;    // test: a symbol unanswered this long
    private const float NudgeGapSeconds = 25f;      // test: at most one nudge in this long

    // which way it opens, and where that answer E is (the user's view)
    private static readonly Dictionary<string, (string opens, string where)> Words = new Dictionary<string, (string, string)>
    {
        { "right", ("朝右", "右邊") }, { "left", ("朝左", "左邊") }, { "up", ("朝上", "上面") }, { "down", ("朝下", "下面") },
    };

    // a side as a direction on the screen (y down)
    private static Vector2 Dir(string side) =>
        side == "right" ? Vector2.right : side == "left" ? Vector2.left : side == "up" ? Vector2.down : Vector2.up;

    private V3Flow _flow;
    private V3Setup _setup;
    private MetricTest _test;

    private GameObject _view;
    private RectTransform _check;
    private string _checkSide;

    // the guide cursor: where it is told to be, how it moves there, its trail
    private enum CursorMove { Rest, Sway, Slide }
    private const float CursorSize = 80f;           // the gaze cursor's size on the screen
    private const int TrailCount = 6;
    private RectTransform _cursor, _cursorTicks;
    private CanvasGroup _cursorGroup;
    private readonly RectTransform[] _trail = new RectTransform[TrailCount];
    private readonly Image[] _trailImages = new Image[TrailCount];
    private readonly Vector2[] _trailAt = new Vector2[TrailCount];
    private CursorMove _move;
    private string _cursorSide;
    private float _moveAt, _cursorAlpha;
    private bool _cursorOn, _cursorPlaced;
    private Vector2 _cursorAt;

    // "看這裡" by the cursor: above it, or to its right when above would reach the status row
    private const float LookTextSize = 28f;
    private const float LookTopSafe = 100f;         // the label's centre no higher than this (V3 units)
    private RectTransform _look;
    private TextMeshProUGUI _lookText;
    private const float LookHalfWidth = 45f;       // half the words' width
    private float _lookAlpha;
    private Vector2 _lookOffset;
    private bool _lookPlaced;

    private bool _answered, _answerRight;
    private Coroutine _run;
    private bool _stepDone;

    private bool _roundStarting;
    private float _symbolAt = -1f, _lastNudge = -100f;
    private bool _nudged;

    public static V3Practice Create(V3Flow flow, V3Setup setup, MetricTest test, GazeCalibrationManager cal)
    {
        // after V3Test, so it draws over the test page; after V3Setup, so its page has been told first
        var root = V3.Full("Practice", flow.Pages);
        var page = root.gameObject.AddComponent<V3Practice>();
        page._flow = flow;
        page._setup = setup;
        page._test = test;
        page.Build(root);
        cal.GazeIntroStarted += page.OnIntroStarted;
        cal.TestCountdownEnded += () => page._roundStarting = true;
        test.SymbolShown += page.OnSymbolShown;
        test.Answered += () => page._symbolAt = -1f;
        test.PracticeAnswered += (side, right) =>
        {
            page._answered = true;
            page._answerRight = right;
        };
        return page;
    }

    private void Build(RectTransform root)
    {
        // the component's own object stays active (its coroutine and Update run on it); only this child of visuals is
        // shown and hidden
        var view = V3.Full("View", root);
        _view = view.gameObject;
        var t = view.transform;

        // the trail: rings behind the cursor, each following the one before it
        for (int i = TrailCount - 1; i >= 0; i--)
        {
            var ghost = V3.Sprite("Trail", t, V3Setup.RingSprite(25.5f, 1.8f), V3.Violet, 0f, 0f, CursorSize, CursorSize);
            ghost.rectTransform.pivot = UiFactory.Center;
            _trail[i] = ghost.rectTransform;
            _trailImages[i] = ghost;
        }
        // the cursor: GazeVisual's dial (disc, ring on a white outline, turning ticks, centre dot) in violet
        _cursor = V3.Rect("GuideCursor", t, 0f, 0f, CursorSize, CursorSize);
        _cursor.pivot = UiFactory.Center;
        _cursorGroup = _cursor.gameObject.AddComponent<CanvasGroup>();
        _cursorGroup.blocksRaycasts = false;
        _cursorGroup.interactable = false;
        Part("Disc", UiFactory.Circle, new Color(1f, 1f, 1f, 0.5f), CursorSize * 34f / 80f);
        Part("Outline", V3Setup.RingSprite(25.5f, 3.6f), Color.white, CursorSize);
        Part("Ring", V3Setup.RingSprite(25.5f, 1.8f), V3.Violet, CursorSize);
        _cursorTicks = Part("Ticks", GazeVisual.TickSprite(), V3.Violet, CursorSize);
        Part("DotEdge", UiFactory.Circle, Color.white, CursorSize * 11f / 80f);
        Part("Dot", UiFactory.Circle, V3.Violet, CursorSize * 8f / 80f);

        _lookText = V3.Text("LookHere", t, V3.Zh, "看這裡", "Look here", LookTextSize, V3.Violet, 0f, 0f, 180f, 44f,
            TextAlignmentOptions.Center);
        _lookText.fontStyle = FontStyles.Bold;
        var edge = new Material(_lookText.fontSharedMaterial) { name = "LookHere (edge)" };
        edge.EnableKeyword(ShaderUtilities.Keyword_Outline);
        edge.SetColor(ShaderUtilities.ID_OutlineColor, Color.white);
        edge.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.22f);
        ShaderUtilities.UpdateShaderRatios(edge);
        _lookText.fontSharedMaterial = edge;
        _look = _lookText.rectTransform;
        _look.pivot = UiFactory.Center;
        _lookText.alpha = 0f;
        _look.gameObject.SetActive(false);

        // right: a green check at the answer's lower right
        _check = V3.Sprite("Badge", t, UiFactory.Circle, V3.Green, 0f, 0f, 32f, 32f).rectTransform;
        _check.pivot = UiFactory.Center;
        V3.Sprite("Check", _check, V3.Icon("check"), V3.Ink, 6f, 6f, 20f, 20f);

        // nothing here may take the gaze or a touch from the answer E's underneath
        foreach (var g in view.GetComponentsInChildren<Graphic>(true))
            g.raycastTarget = false;
        ShowCursor(false);
        ShowRight(false);
        _view.SetActive(false);
    }

    private RectTransform Part(string name, Sprite sprite, Color color, float size)
    {
        var image = UiFactory.CreateImage(name, _cursor, sprite, color);
        UiFactory.Place(image.rectTransform, UiFactory.Center, UiFactory.Center, Vector2.zero, Vector2.one * size);
        return image.rectTransform;
    }

    // ==================== practice ====================

    private void OnIntroStarted()
    {
        if (_run != null)
            StopCoroutine(_run);
        _run = StartCoroutine(Run());
    }

    private bool Alive => _setup.InPractice && _flow.FlowVisible;

    private IEnumerator Run()
    {
        _view.SetActive(true);
        ShowRight(false);
        ShowCursor(false);
        KebbiMotion.Allowed = true;
        _test.gameObject.SetActive(true);

        yield return Led("right");
        if (!Alive) { Abort(); yield break; }
        yield return Alone("up");
        if (!Alive) { Abort(); yield break; }

        Finish();
        _test.gameObject.SetActive(false);
        // the arms keep still again from here to the result, as through the calibration
        KebbiMotion.Allowed = false;
        _run = null;
        _setup.PracticeTrialsDone();
    }

    // Trial 1: the three steps, each until it is done.
    private IEnumerator Led(string side)
    {
        var w = Words[side];
        Present(side, true);
        _test.AnswersHeld = true;

        // 1: look at the middle E (the answer E's come in only once the gaze is really on it)
        yield return Step("先看中間的 E。", () => Stage(side, 1), () => _test.OptionsVisible, LedRepeats + 1);
        if (!Alive) yield break;
        if (!_test.OptionsVisible)
            _test.SetOptionsVisible(true);

        // 2: which way it opens, the cursor swaying at the open side
        float swayFrom = 0f;
        yield return Step($"E 的開口{w.opens}。", () => { Stage(side, 2); swayFrom = Time.unscaledTime; },
            () => Time.unscaledTime - swayFrom >= SwaySeconds, LedRepeats + 1);
        if (!Alive) yield break;

        // 3: follow the cursor to the answer E and choose it
        yield return Follow(side, $"眼睛跟著游標，看{w.where}的 E。", LedRepeats + 1);
        if (!Alive) yield break;
        yield return Settle(side);
    }

    // Trial 2: alone; the cursor leads only after 6 s without an answer, or a wrong one.
    private IEnumerator Alone(string side)
    {
        var w = Words[side];
        Present(side);
        ShowCursor(false);
        _test.AnswersHeld = false;
        int line = V3.Speak("換您自己試試看。E 的開口朝哪邊，就看哪一邊的 E。");
        float since = -1f;
        _stepDone = false;
        while (true)
        {
            if (!Alive) yield break;
            if (_answered)
            {
                _answered = false;
                _stepDone = _answerRight;
                break;
            }
            // the wait starts once the words are said and the answer E's are in
            if (!SpeechGate.Done(line) || !_test.OptionsVisible || PositionGuide.Active)
                since = Time.unscaledTime;
            else if (since < 0f)
                since = Time.unscaledTime;
            else if (Time.unscaledTime - since > StepWaitSeconds)
                break;
            yield return null;
        }
        if (!_stepDone)
        {
            yield return Follow(side, $"再試試看。E 的開口{w.opens}，眼睛跟著游標，看{w.where}的 E。", AloneHints);
            if (!Alive) yield break;
        }
        yield return Settle(side);
    }

    // Step 3: the cursor slides from the middle E to the answer and waits; the answer E's take the gaze once it is
    // there. Done when the right one is chosen; a wrong one, or 6 s after the words, says and shows it again.
    private IEnumerator Follow(string side, string words, int attempts)
    {
        bool arrived = false;
        yield return Step(words,
            () =>
            {
                _test.AnswersHeld = true;
                _answered = false;
                arrived = false;
                Stage(side, 3);
                PointArm(side);
            },
            () =>
            {
                if (!arrived && SlideDone)
                {
                    arrived = true;
                    _test.AnswersHeld = false;
                }
                return _answered && _answerRight;
            },
            attempts, () => _answered && !_answerRight, false);
        _answered = false;
        _test.AnswersHeld = false;
    }

    // A step: its words and what the cursor shows, then waiting until it is done. Not done 6 s after the words (or
    // failed), it is said and shown again; after the last attempt the practice goes on. _stepDone says how it ended.
    private IEnumerator Step(string words, Action show, Func<bool> done, int attempts, Func<bool> failed = null,
        bool afterWords = true)
    {
        _stepDone = false;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            int line = V3.Speak(words);
            show();
            bool reached = false, missed = false;
            float since = -1f;
            while (true)
            {
                if (!Alive) yield break;
                reached |= done();
                bool said = SpeechGate.Done(line);
                if (reached && (said || !afterWords))
                {
                    _stepDone = true;
                    yield break;
                }
                if (failed != null && failed())
                {
                    missed = true;
                    break;
                }
                if (!said || PositionGuide.Active)
                    since = Time.unscaledTime;
                else if (since < 0f)
                    since = Time.unscaledTime;
                else if (Time.unscaledTime - since > StepWaitSeconds)
                    break;
                yield return null;
            }
            // a wrong answer: a moment for the neutral "taken" ring before the step comes again
            if (missed)
                yield return new WaitForSecondsRealtime(0.6f);
        }
    }

    // After the trial: right (if it was) and a pause, the cursor gone.
    private IEnumerator Settle(string side)
    {
        ShowCursor(false);
        if (!_stepDone)
            yield break;
        Right(side);
        yield return new WaitForSecondsRealtime(RightPauseSeconds);
        // "選對了。" said in full before the next trial's words
        yield return SpeechGate.WaitFor(_rightLine);
        ShowRight(false);
    }

    private void Present(string side, bool revealOnLookOnly = false)
    {
        _answered = false;
        _stepDone = false;
        _test.StartPractice(side, PracticeLevel, revealOnLookOnly);
    }

    // Kebbi faces the user: the user's right is Kebbi's left
    private static void PointArm(string side)
    {
        if (side == "right")
            KebbiMotion.Play("point_left");
        else if (side == "left")
            KebbiMotion.Play("point_right");
    }

    // "選對了。" (SpeechGate)
    private int _rightLine;

    private void Right(string side)
    {
        _rightLine = V3.Speak("選對了。");
        V3Sounds.Play(V3Sounds.Cue.Happy);
        KebbiLight.Flash(KebbiLight.Green);
        KebbiMotion.Play("ok");
        ShowCursor(false);
        _checkSide = side;
        ShowRight(true);
        PlaceCheck();
    }

    private void ShowRight(bool on)
    {
        if (!on)
            _checkSide = null;
        _check.gameObject.SetActive(on);
    }

    private void PlaceCheck()
    {
        if (_checkSide != null && EBox(_checkSide, out var min, out var max))
            _check.anchoredPosition = new Vector2(max.x + 8f, -(max.y + 8f));
    }

    // ==================== the guide cursor ====================

    // What the cursor shows for a step of a side: 1 resting on the middle E, 2 swaying at its open side, 3 sliding
    // from the middle E to the answer E and staying there.
    private void Stage(string side, int step)
    {
        _cursorSide = side;
        _move = step == 1 ? CursorMove.Rest : step == 2 ? CursorMove.Sway : CursorMove.Slide;
        _moveAt = Time.unscaledTime;
        bool wasOn = _cursorOn;
        ShowCursor(true);
        // it comes in where it is to be; from one step to the next it moves on from where it is
        if (!wasOn || step == 3)
            Snap(CursorTarget());
    }

    private bool SlideDone => _move == CursorMove.Slide && Time.unscaledTime - _moveAt >= SlideDelay + SlideSeconds;

    private void ShowCursor(bool on)
    {
        _cursorOn = on;
        if (!on)
            return;
        _cursor.gameObject.SetActive(true);
    }

    private void Snap(Vector2 at)
    {
        _cursorAt = at;
        _cursorPlaced = true;
        for (int i = 0; i < TrailCount; i++)
            _trailAt[i] = at;
    }

    // Where the cursor is to be now (V3's top-left y-down units).
    private Vector2 CursorTarget()
    {
        var middle = Middle();
        if (_cursorSide == null)
            return middle;
        var dir = Dir(_cursorSide);
        switch (_move)
        {
            case CursorMove.Sway:
            {
                // at the open side, swaying a little along the way it opens (once every 0.9 s)
                float sway = 6f * Mathf.Sin((Time.unscaledTime - _moveAt) * 2f * Mathf.PI / 0.9f);
                return middle + dir * (EHalf() * 0.6f + sway);
            }
            case CursorMove.Slide:
            {
                var to = EBox(_cursorSide, out var min, out var max) ? (min + max) / 2f
                    : V3Test.OptionAt.TryGetValue(_cursorSide, out var at) ? at : middle;
                float k = Mathf.Clamp01((Time.unscaledTime - _moveAt - SlideDelay) / SlideSeconds);
                // ease in and out
                k = k * k * (3f - 2f * k);
                return Vector2.Lerp(middle, to, k);
            }
            default:
                return middle;
        }
    }

    // the middle E's centre, as it is on the screen
    private Vector2 Middle()
    {
        return Box(_test.blackRT, out var min, out var max) ? (min + max) / 2f : new Vector2(V3.W / 2f, V3.H / 2f);
    }

    // half the E's size, as it is on the screen
    private float EHalf()
    {
        return Box(_test.blackRT, out var min, out var max) ? (max.x - min.x) / 2f : 48f;
    }

    private void UpdateCursor()
    {
        float dt = V3Motion.Step;
        _cursorAlpha = Mathf.MoveTowards(_cursorAlpha, _cursorOn ? 1f : 0f, dt / 0.25f);
        bool shown = _cursorAlpha > 0f;
        if (_cursor.gameObject.activeSelf != shown)
            _cursor.gameObject.SetActive(shown);
        for (int i = 0; i < TrailCount; i++)
            if (_trail[i].gameObject.activeSelf != shown)
                _trail[i].gameObject.SetActive(shown);
        if (!shown)
        {
            _cursorPlaced = false;
            _lookAlpha = 0f;
            _lookPlaced = false;
            if (_look.gameObject.activeSelf)
                _look.gameObject.SetActive(false);
            return;
        }
        if (_cursorOn)
        {
            var target = CursorTarget();
            if (!_cursorPlaced)
                Snap(target);
            // the slide is its own easing; otherwise the cursor glides to where it is told to be
            _cursorAt = _move == CursorMove.Slide ? target : Vector2.Lerp(_cursorAt, target, 1f - Mathf.Exp(-dt / 0.12f));
        }
        _cursorGroup.alpha = 0.7f * _cursorAlpha;
        _cursor.anchoredPosition = new Vector2(_cursorAt.x, -_cursorAt.y);
        // the tick ring turns as the gaze cursor's does (once every 12 s)
        _cursorTicks.localEulerAngles = new Vector3(0f, 0f, -Time.unscaledTime * 30f);
        // each ring of the trail follows the one before, a little behind; seen only while the cursor moves
        float follow = 1f - Mathf.Exp(-dt / 0.035f);
        var lead = _cursorAt;
        for (int i = 0; i < TrailCount; i++)
        {
            _trailAt[i] = Vector2.Lerp(_trailAt[i], lead, follow);
            lead = _trailAt[i];
            float apart = Mathf.Clamp01((_trailAt[i] - _cursorAt).magnitude / 14f);
            _trailImages[i].color = V3.A(V3.Violet, 0.22f * (1f - (float)i / TrailCount) * apart * _cursorAlpha);
            _trail[i].anchoredPosition = new Vector2(_trailAt[i].x, -_trailAt[i].y);
            _trail[i].localScale = Vector3.one * (1f - 0.06f * (i + 1));
        }
        UpdateLook(dt);
    }

    private void UpdateLook(float dt)
    {
        bool want = _cursorOn && _move != CursorMove.Sway;
        _lookAlpha = Mathf.MoveTowards(_lookAlpha, want ? 1f : 0f, dt / 0.25f);
        float alpha = _lookAlpha * _cursorAlpha;
        bool shown = alpha > 0f;
        if (_look.gameObject.activeSelf != shown)
            _look.gameObject.SetActive(shown);
        if (!shown)
        {
            _lookPlaced = false;
            return;
        }
        // clear of the cursor, the E it is on and the middle E's framing marks: above them, or to the right where above
        // would reach the status row (decided by where the cursor is headed, so the words do not cross an E on the way)
        float gap = Mathf.Max(CursorSize / 2f, EHalf() + V3Test.FrameMargin(EHalf() * 2f)) + 20f;
        var dest = _cursorAt;
        if (_move == CursorMove.Slide && _cursorSide != null)
            dest = EBox(_cursorSide, out var min, out var max) ? (min + max) / 2f
                : V3Test.OptionAt.TryGetValue(_cursorSide, out var at) ? at : _cursorAt;
        var offset = dest.y - gap < LookTopSafe ? new Vector2(gap + LookHalfWidth - 16f, 0f) : new Vector2(0f, -gap);
        _lookOffset = _lookPlaced ? Vector2.Lerp(_lookOffset, offset, 1f - Mathf.Exp(-dt / 0.1f)) : offset;
        _lookPlaced = true;
        float x = Mathf.Clamp(_cursorAt.x + _lookOffset.x, LookHalfWidth + 8f, V3.W - LookHalfWidth - 8f);
        _look.anchoredPosition = new Vector2(x, -(_cursorAt.y + _lookOffset.y));
        // a slow breath (once every 1.6 s)
        _look.localScale = Vector3.one * (1f + 0.05f * Mathf.Sin(Time.unscaledTime * 2f * Mathf.PI / 1.6f));
        _lookText.alpha = alpha;
    }

    // The answer E for a side, as it is on the screen.
    private bool EBox(string side, out Vector2 min, out Vector2 max)
    {
        min = max = Vector2.zero;
        if (side == null || _test.sidesRT == null)
            return false;
        foreach (var rt in _test.sidesRT)
            if (rt != null && rt.parent != null && rt.parent.name == side)
                return Box(rt, out min, out max);
        return false;
    }

    private static bool Box(RectTransform e, out Vector2 min, out Vector2 max)
    {
        min = max = Vector2.zero;
        if (e == null || !e.gameObject.activeInHierarchy)
            return false;
        var corners = new Vector3[4];
        e.GetWorldCorners(corners);
        float k = V3.W / Screen.width;
        min = new Vector2(float.MaxValue, float.MaxValue);
        max = new Vector2(float.MinValue, float.MinValue);
        foreach (var corner in corners)
        {
            var at = new Vector2(corner.x * k, (Screen.height - corner.y) * k);
            min = Vector2.Min(min, at);
            max = Vector2.Max(max, at);
        }
        return max.x - min.x > 1f;
    }

    private void Abort()
    {
        Finish();
        _run = null;
    }

    private void Finish()
    {
        ShowCursor(false);
        _cursorAlpha = 0f;
        ShowRight(false);
        _view.SetActive(false);
        _test.AnswersHeld = false;
        _test.EndPractice();
    }

    // ==================== the test ====================

    private void OnSymbolShown()
    {
        if (_test.Practice)
            return;
        _symbolAt = Time.unscaledTime;
        _nudged = false;
        if (_roundStarting)
        {
            _roundStarting = false;
            V3.Speak("E 的開口朝哪邊，就看哪一邊的 E。");
            _lastNudge = Time.unscaledTime;
        }
    }

    private void Update()
    {
        if (_view.activeInHierarchy)
        {
            UpdateCursor();
            if (_check.gameObject.activeSelf)
                PlaceCheck();
        }

        if (_symbolAt < 0f || _test.Practice || !_test.gameObject.activeInHierarchy)
            return;
        float now = Time.unscaledTime;
        // walked back into place: answering is paused, so is the wait
        if (PositionGuide.Active)
        {
            _symbolAt = now;
            return;
        }
        if (!_nudged && now - _symbolAt > NudgeAfterSeconds && now - _lastNudge > NudgeGapSeconds)
        {
            _nudged = true;
            _lastNudge = now;
            V3.Speak("看不清楚也沒關係，請選一個最像的。");
        }
    }

    // ==================== pieces ====================

    private static readonly Dictionary<string, Sprite> s_outlines = new Dictionary<string, Sprite>();

    // A rounded rect's outline (its line centred on the rect x, y, w, h), with an optional soft glow outside it, or the
    // rect filled; 9-sliced so the corners keep their radius at any size.
    public static Image Outline(string name, Transform parent, Color color, float x, float y, float w, float h, float radius,
        float stroke, float glow = 0f, float glowAlpha = 0f, bool fill = false)
    {
        float pad = glow + stroke / 2f + 1f;
        var image = V3.Sprite(name, parent, OutlineSprite(radius, stroke, glow, glowAlpha, fill), color, x - pad, y - pad, w + 2f * pad, h + 2f * pad);
        image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = 2f;
        image.raycastTarget = false;
        return image;
    }

    private static Sprite OutlineSprite(float radius, float stroke, float glow, float glowAlpha, bool fill)
    {
        string key = $"{radius}/{stroke}/{glow}/{glowAlpha}/{fill}";
        if (s_outlines.TryGetValue(key, out var cached))
            return cached;
        const int scale = 2;
        float pad = glow + stroke / 2f + 1f;
        int border = Mathf.CeilToInt(pad + radius + stroke);
        int units = 2 * border + 2;
        int size = units * scale;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var px = new Color[size * size];
        var centre = new Vector2(units / 2f, units / 2f);
        var inner = new Vector2(units / 2f - pad - radius, units / 2f - pad - radius);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2((x + 0.5f) / scale, (y + 0.5f) / scale);
                var q = new Vector2(Mathf.Abs(p.x - centre.x), Mathf.Abs(p.y - centre.y)) - inner;
                float sd = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - radius;
                float a;
                if (fill)
                    a = Mathf.Clamp01(0.5f - sd * scale);
                else
                {
                    a = Mathf.Clamp01(0.5f - (Mathf.Abs(sd) - stroke / 2f) * scale);
                    if (glow > 0f && sd > 0f)
                    {
                        float k = 1f - Mathf.Clamp01((sd - stroke / 2f) / glow);
                        a = Mathf.Max(a, glowAlpha * k * k);
                    }
                }
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        tex.SetPixels(px);
        tex.Apply(false, true);
        float b = border * scale;
        var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        s_outlines[key] = sprite;
        return sprite;
    }

    // The practice tag (V3Setup's practice-done page): the words in a thin ink outline, then one small light per trial
    // (as the test's status lights).
    public class Tag
    {
        public enum State { Done, Now, Later }

        public RectTransform Root;
        public Image Box;
        public TextMeshProUGUI Text;
        public Image[] Lights, Rings;
        private float _x, _midY;

        public static Tag Create(Transform parent, float x, float midY, string zh, string en, int lights = 2)
        {
            var tag = new Tag { _x = x, _midY = midY };
            tag.Root = V3.Full("Tag", parent);
            tag.Box = Outline("Box", tag.Root, V3.A(V3.Ink, 0.75f), x, midY - 14f, 58f, 28f, 10f, 1.5f);
            tag.Text = V3.Text("Text", tag.Root, V3.Zh, zh, en, V3Type.BodyS, V3.Ink, x, midY - 14f, 58f, 28f, TextAlignmentOptions.Center);
            tag.Lights = new Image[lights];
            tag.Rings = new Image[lights];
            for (int i = 0; i < lights; i++)
            {
                tag.Rings[i] = Outline("Ring", tag.Root, V3.Green, 0f, 0f, 18f, 6f, 3f, 1.5f);
                tag.Lights[i] = Outline("Light", tag.Root, Color.white, 0f, 0f, 18f, 6f, 3f, 0f, 0f, 0f, true);
            }
            foreach (var g in tag.Root.GetComponentsInChildren<Graphic>(true))
                g.raycastTarget = false;
            tag.Layout();
            return tag;
        }

        // Sizes the outline to the words and puts the lights after it; returns where the last light ends.
        public float Layout()
        {
            Text.ForceMeshUpdate();
            float w = Mathf.Max(58f, Mathf.Ceil(Text.preferredWidth) + 22f);
            Move(Box, 1.75f, _x, _midY - 14f, w, 28f);
            Text.rectTransform.sizeDelta = new Vector2(w, 28f);
            Text.rectTransform.anchoredPosition = new Vector2(_x, -(_midY - 14f));
            float lx = _x + w + 12f;
            for (int i = 0; i < Lights.Length; i++, lx += 24f)
            {
                Move(Lights[i], 1f, lx, _midY - 3f, 18f, 6f);
                Move(Rings[i], 1.75f, lx, _midY - 3f, 18f, 6f);
            }
            return lx - 6f;
        }

        // an Outline image moved to a new line rect (it is padded by the line's half-width and 1 px)
        private static void Move(Image image, float pad, float x, float y, float w, float h)
        {
            var rt = image.rectTransform;
            rt.anchoredPosition = new Vector2(x - pad, -(y - pad));
            rt.sizeDelta = new Vector2(w + 2f * pad, h + 2f * pad);
        }

        public void Paint(int i, State state)
        {
            Lights[i].color = state == State.Done ? V3.Green : state == State.Now ? Color.white : V3.A(V3.Ink, 0.14f);
            Rings[i].enabled = state == State.Now;
        }
    }
}
