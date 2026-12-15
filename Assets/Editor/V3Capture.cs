using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using System.Collections;

// Design check without the robot: opens the build scene in the editor at Kebbi's 1024 x 600, plays it, saves a few
// screenshots of the home and quits. Run: Unity.exe -projectPath . -executeMethod V3Capture.Home -captureDir <dir>
// (not -batchmode: the game view has to draw).
[InitializeOnLoad]
public static class V3Capture
{
    private const string DirKey = "V3Capture.Dir";
    private const string ShotsKey = "V3Capture.Shots";
    private const string ReplayKey = "V3Capture.Replay";
    private static double[] ShotsAt = { 3.0, 4.2, 7.5, 10.0 };
    private const string ChooseKey = "V3Capture.Choose";
    private const string RingsKey = "V3Capture.Rings";
    private const string GalleryKey = "V3Capture.Gallery";
    private const string SettingsKey = "V3Capture.Settings";
    private const string VideoKey = "V3Capture.Video";
    private const string FullKey = "V3Capture.Full";
    // -video: the practice as frames (video/f_00000.png ...) at this rate, game time fixed per frame
    private const int VideoFps = 30;
    private static double _videoAt = -1;
    private static int _videoFrame = -1, _videoLastFrameCount = -1;
    // a page is shot once it has been up this long and for this many frames (the pages' entrances run by frames, and
    // the editor may run slowly)
    private const double GallerySettle = 2.1;
    private const int GallerySettleFrames = 70;
    private static double _galleryAt = -1, _stepAt;
    private static int _galleryNext, _galleryPhase, _stepFrame;
    private static object _presence;
    private static (string name, Action show)[] _gallery;
    private static double _replayAt = -1, _chooseAt = -1, _ringsAt = -1, _settingsAt = -1;
    private static V3LiquidRing[] _rings;
    private static bool _ringLocked;
    private static double _start = -1;
    private static int _next;

    static V3Capture()
    {
        // entering play mode reloads the scripts; pick the run up again
        if (!string.IsNullOrEmpty(SessionState.GetString(DirKey, "")))
            EditorApplication.update += Tick;
    }

    public static void Home()
    {
        string dir = Arg("-captureDir") ?? Path.Combine(Application.dataPath, "..", "Temp", "V3Capture");
        Directory.CreateDirectory(dir);
        SessionState.SetString(DirKey, dir);
        // -shots 1.2,1.8,2.4: other moments (s after play starts)
        SessionState.SetString(ShotsKey, Arg("-shots") ?? "");
        // -replay 4: start the home's intro again at that moment (to see the loading once everything is warm)
        SessionState.SetString(ReplayKey, Arg("-replay") ?? "");
        // -choose 4: press the home's first mode (both eyes) at that moment, to see the pages after it
        SessionState.SetString(ChooseKey, Arg("-choose") ?? "");
        // -rings 4: from that moment, a sample of the progress rings on top of the screen (filling, wavering, locking)
        SessionState.SetString(RingsKey, Arg("-rings") ?? "");
        // -gallery 9: from that moment (after -choose), each inner page in turn, saved as page_NN_name.png
        SessionState.SetString(GalleryKey, Arg("-gallery") ?? "");
        // -settings 12: open the settings card over the home at that moment
        SessionState.SetString(SettingsKey, Arg("-settings") ?? "");
        // -video 13: from that moment (after -choose), the practice played through by script and saved frame by frame
        SessionState.SetString(VideoKey, Arg("-video") ?? "");
        // -full (with -video, without -choose): the whole app from the home to the result, both eyes
        SessionState.SetString(FullKey, Array.IndexOf(Environment.GetCommandLineArgs(), "-full") >= 0 ? "1" : "");
        EditorSceneManager.OpenScene("Assets/Scenes/TobiiSample_new.unity");
        SetGameViewSize(1024, 600);
        EditorApplication.isPlaying = true;
        EditorApplication.update += Tick;
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying)
            return;
        if (_start < 0)
        {
            _start = EditorApplication.timeSinceStartup;
            string shots = SessionState.GetString(ShotsKey, "");
            if (shots.Length > 0)
                ShotsAt = Array.ConvertAll(shots.Split(','), x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture));
            string replay = SessionState.GetString(ReplayKey, "");
            if (replay.Length > 0)
                _replayAt = double.Parse(replay, System.Globalization.CultureInfo.InvariantCulture);
            string rings = SessionState.GetString(RingsKey, "");
            if (rings.Length > 0)
                _ringsAt = double.Parse(rings, System.Globalization.CultureInfo.InvariantCulture);
            string gallery = SessionState.GetString(GalleryKey, "");
            if (gallery.Length > 0)
            {
                _galleryAt = double.Parse(gallery, System.Globalization.CultureInfo.InvariantCulture);
                ShotsAt = new[] { _galleryAt + 100000.0 };
            }
            string settings = SessionState.GetString(SettingsKey, "");
            if (settings.Length > 0)
                _settingsAt = double.Parse(settings, System.Globalization.CultureInfo.InvariantCulture);
            string video = SessionState.GetString(VideoKey, "");
            if (video.Length > 0)
            {
                _videoAt = double.Parse(video, System.Globalization.CultureInfo.InvariantCulture);
                ShotsAt = new[] { _videoAt + 100000.0 };
            }
            string choose = SessionState.GetString(ChooseKey, "");
            if (choose.Length > 0)
                _chooseAt = double.Parse(choose, System.Globalization.CultureInfo.InvariantCulture);
        }
        double t = EditorApplication.timeSinceStartup - _start;
        if (_replayAt >= 0 && t >= _replayAt)
        {
            _replayAt = -1;
            var home = UnityEngine.Object.FindObjectOfType<V3Home>();
            home?.GetType().GetMethod("StartIntro", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(home, null);
        }
        if (_ringsAt >= 0 && t >= _ringsAt)
        {
            if (_rings == null)
            {
                var canvas = UiFactory.CreateOverlayCanvas("RingSample", 30, null);
                var bg = UiFactory.CreateImage("Bg", canvas.transform, UiFactory.White, V3.LightFlat);
                UiFactory.Stretch(bg.rectTransform);
                _rings = new V3LiquidRing[3];
                for (int i = 0; i < 3; i++)
                {
                    var holder = UiFactory.CreateRect("Holder", canvas.transform);
                    UiFactory.Place(holder, new Vector2(0.25f + 0.25f * i, 0.5f), UiFactory.Center, Vector2.zero, Vector2.one * 240f);
                    _rings[i] = V3LiquidRing.Create(holder, 240f, i == 2 ? 26f * 2f : 46f, 4.2f, V3.A(i == 2 ? V3.Violet : V3.Groove, i == 2 ? 0.22f : 0.18f));
                }
            }
            float k = (float)(t - _ringsAt);
            // a still gaze, a wandering one, and one that completes and locks
            _rings[0].Fill = Mathf.Clamp01(k / 2.5f);
            _rings[1].Fill = Mathf.Clamp01(k / 2.5f);
            _rings[1].Steady = 0.15f;
            _rings[1].Lean = new Vector2(0.8f, 0.4f);
            _rings[2].Fill = Mathf.Clamp01(k / 1.2f);
            if (k > 1.2f && !_ringLocked && (_ringLocked = true))
                _rings[2].Lock();
        }
        if (_settingsAt >= 0 && t >= _settingsAt)
        {
            _settingsAt = -1;
            V3SettingsPage.Open(UnityEngine.Object.FindObjectOfType<V3Home>().transform);
        }
        if (_chooseAt >= 0 && t >= _chooseAt)
        {
            _chooseAt = -1;
            var home = UnityEngine.Object.FindObjectOfType<V3Home>();
            home?.GetType().GetMethod("Choose", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(home, new object[] { 0 });
        }
        string dir = SessionState.GetString(DirKey, "");
        if (_videoAt >= 0 && t >= _videoAt)
        {
            VideoTick(dir);
            return;
        }
        if (_galleryAt >= 0 && t >= _galleryAt)
        {
            if (_gallery == null)
                _gallery = Gallery();
            // nobody sits in front of the editor: keep the "still there?" card from coming up mid-run (the last page asks)
            Set(_presence, "_absentFor", 0f);
            EditorApplication.QueuePlayerLoopUpdate();
            int frames = Time.frameCount - _stepFrame;
            if (_galleryPhase == 0)
            {
                try { _gallery[_galleryNext].show(); }
                catch (Exception e) { Debug.LogWarning("[V3Capture] " + _gallery[_galleryNext].name + ": " + e); }
                _galleryPhase = 1;
                _stepAt = t;
                _stepFrame = Time.frameCount;
            }
            else if (_galleryPhase == 1 && t - _stepAt >= GallerySettle && frames >= GallerySettleFrames)
            {
                string path = Path.Combine(dir, $"page_{_galleryNext:00}_{_gallery[_galleryNext].name}.png");
                ScreenCapture.CaptureScreenshot(path);
                Debug.Log("[V3Capture] " + path);
                _galleryPhase = 2;
                _stepAt = t;
                _stepFrame = Time.frameCount;
            }
            else if (_galleryPhase == 2 && t - _stepAt >= 0.4 && frames >= 4)
            {
                _galleryPhase = 0;
                if (++_galleryNext >= _gallery.Length)
                {
                    SessionState.EraseString(DirKey);
                    EditorApplication.update -= Tick;
                    EditorApplication.Exit(0);
                }
            }
            return;
        }
        if (_next < ShotsAt.Length && t >= ShotsAt[_next])
        {
            string path = Path.Combine(dir, $"home_{_next}.png");
            ScreenCapture.CaptureScreenshot(path);
            Debug.Log("[V3Capture] " + path);
            _next++;
        }
        if (t >= ShotsAt[ShotsAt.Length - 1] + 1.5)
        {
            SessionState.EraseString(DirKey);
            EditorApplication.update -= Tick;
            EditorApplication.Exit(0);
        }
    }

    // ==================== the practice as video ====================

    // One step per game frame: the practice runs as it does on the robot (V3Practice's own steps and waits), with the
    // user's gaze scripted from what is on the screen, and each frame is saved. Time.captureFramerate fixes the game
    // time each frame advances, so the frames play at the real speed. Kebbi's lines go to video/lines.txt.
    private static void VideoTick(string dir)
    {
        if (_presence == null)
            _presence = UnityEngine.Object.FindObjectOfType<V3Presence>(true);
        Set(_presence, "_absentFor", 0f);
        EditorApplication.QueuePlayerLoopUpdate();
        if (_full == null && SessionState.GetString(FullKey, "") == "1")
        {
            Directory.CreateDirectory(Path.Combine(dir, "video"));
            _full = new FullFlowDriver();
            Time.captureFramerate = VideoFps;
            _full.Start();
        }
        if (_full != null)
        {
            FullTick(dir);
            return;
        }
        if (_driver == null)
        {
            Directory.CreateDirectory(Path.Combine(dir, "video"));
            _driver = new PracticeDriver();
            Time.captureFramerate = VideoFps;
            _driver.Start();
        }
        if (Time.frameCount == _videoLastFrameCount)
            return;
        _videoLastFrameCount = Time.frameCount;
        _videoFrame++;
        float now = _videoFrame / (float)VideoFps;
        bool more;
        try { more = _driver.Step(now); }
        catch (Exception e) { Debug.LogWarning("[V3Capture] video: " + e); more = false; }
        if (!more && _testShotAt < 0f)
        {
            // then the test's first symbol (level 5), as a still
            _testShotAt = now;
            _driver.ShowTest();
        }
        if (_testShotAt >= 0f && now - _testShotAt < 3f)
        {
            if (now - _testShotAt >= 2.5f && !_testShotTaken)
            {
                _testShotTaken = true;
                ScreenCapture.CaptureScreenshot(Path.Combine(dir, "test_level5.png"));
            }
            return;
        }
        if (_testShotAt >= 0f || now > 120f)
        {
            Time.captureFramerate = 0;
            File.WriteAllText(Path.Combine(dir, "video", "lines.txt"), _driver.Lines.ToString());
            Debug.Log($"[V3Capture] video: {_videoFrame} frames, game time {Time.unscaledTime - _driver.StartedAt:0.00} s");
            SessionState.EraseString(DirKey);
            EditorApplication.update -= Tick;
            EditorApplication.Exit(0);
            return;
        }
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "video", $"f_{_videoFrame:00000}.png"));
    }

    private static PracticeDriver _driver;
    private static FullFlowDriver _full;

    private static void FullTick(string dir)
    {
        if (Time.frameCount == _videoLastFrameCount)
            return;
        _videoLastFrameCount = Time.frameCount;
        _videoFrame++;
        float now = _videoFrame / (float)VideoFps;
        bool more;
        try { more = _full.Step(now); }
        catch (Exception e) { Debug.LogWarning("[V3Capture] full: " + e); more = false; }
        if (!more || now > 600f)
        {
            Time.captureFramerate = 0;
            File.WriteAllText(Path.Combine(dir, "video", "lines.txt"), _full.Lines.ToString());
            File.WriteAllText(Path.Combine(dir, "video", "phases.txt"), _full.Phases.ToString());
            Debug.Log($"[V3Capture] full: {_videoFrame} frames");
            SessionState.EraseString(DirKey);
            EditorApplication.update -= Tick;
            EditorApplication.Exit(0);
            return;
        }
        ScreenCapture.CaptureScreenshot(Path.Combine(dir, "video", $"f_{_videoFrame:00000}.png"));
    }
    private static float _testShotAt = -1f;
    private static bool _testShotTaken;

    // The user, scripted: in trial 1 the eyes wander a little before settling on the middle E, stay with the guide
    // cursor and follow it to the answer E; in trial 2 they stay on the middle E without answering until the cursor
    // leads, then follow it. Gaze samples go in as the camera's would (FollowGazePoint2D.OnGazePoint).
    private class PracticeDriver
    {
        public readonly System.Text.StringBuilder Lines = new System.Text.StringBuilder();
        public float StartedAt;
        private V3Setup _setup;
        private V3Practice _practice;
        private MetricTest _metric;
        private FollowGazePoint2D _pointer;
        private string _trial;
        private float _trialAt, _doneAt = -1f, _now;
        private Vector2 _gaze;
        private readonly System.Random _rng = new System.Random(7);
        private static readonly Vector2[] Wander = { new Vector2(340f, 210f), new Vector2(690f, 440f), new Vector2(600f, 170f) };

        public void Start()
        {
            var q = UnityEngine.Object.FindObjectOfType<V3Questionnaire>(true);
            ((QA)Get(q, "_qa")).questionPage.SetActive(false);
            _setup = UnityEngine.Object.FindObjectOfType<V3Setup>(true);
            _practice = UnityEngine.Object.FindObjectOfType<V3Practice>(true);
            _metric = (MetricTest)Get(UnityEngine.Object.FindObjectOfType<V3Test>(true), "_test");
            _pointer = (FollowGazePoint2D)Get(UnityEngine.Object.FindObjectOfType<EyeMetricFlow>(true), "gazePointer");
            _pointer.gameObject.SetActive(true);
            Nuwa.onStartTTs += () => Lines.AppendLine($"{_now:0.00}\t{Nuwa.LastTTS}");
            _gaze = new Vector2(V3.W / 2f, 470f);
            StartedAt = Time.unscaledTime;
            Call(_setup, "OnPracticeStarted");
            Call(_practice, "OnIntroStarted");
        }

        public void ShowTest()
        {
            var setup = _setup;
            var viewType = setup.GetType().GetNestedType("View", BindingFlags.NonPublic);
            Call(setup, "Show", Enum.Parse(viewType, "None"), true);
            _metric.gameObject.SetActive(true);
            _metric.StartMeticTest();
            _metric.SetOptionsVisible(true);
            _pointer.OnGazePoint(new Vector2(0.25f, 0.8f));
        }

        public bool Step(float now)
        {
            _now = now;
            string side = (string)Get(_metric, "answerSide");
            bool done = (bool)Get(_setup, "_trialsDone");
            if (side != _trial)
            {
                _trial = side;
                _trialAt = now;
            }
            float inTrial = now - _trialAt;
            bool cursorOn = (bool)Get(_practice, "_cursorOn");
            bool sliding = Get(_practice, "_move").ToString() == "Slide";
            var cursorAt = (Vector2)Get(_practice, "_cursorAt");
            Vector2 middle = Middle();

            Vector2 target;
            bool follow = false;
            if (done)
            {
                if (_doneAt < 0f)
                    _doneAt = now;
                // the page after the practice: looking over it (not at the start key)
                target = new Vector2(250f, 470f);
                if (now - _doneAt > 9f)
                    return false;
            }
            else if (side == "right" && !_metric.OptionsVisible)
                // "look at the middle E": a little wandering first
                target = inTrial < 4.5f ? Wander[Mathf.Min(Wander.Length - 1, (int)(inTrial / 1.5f))] : middle;
            else if (cursorOn && sliding)
            {
                target = cursorAt;
                follow = true;
            }
            else if (side == "right" && cursorOn)
            {
                // the cursor at the middle E (resting, swaying): the eyes on it
                target = cursorAt;
                follow = true;
            }
            else if (Get(_practice, "_checkSide") != null)
                // chosen right: the eyes stay on the answer
                target = _gaze;
            else if (side == "up")
                // trial 2: on the middle E, not answering, until the cursor leads
                target = middle;
            else
                target = _gaze;

            // a jump to a new place at once (a saccade), the cursor followed smoothly
            if (follow)
                _gaze = Vector2.Lerp(_gaze, target, 1f - Mathf.Exp(-(1f / VideoFps) / 0.15f));
            else
                _gaze = target;
            var jitter = new Vector2((float)(_rng.NextDouble() - 0.5) * 6f, (float)(_rng.NextDouble() - 0.5) * 6f);
            var at = _gaze + jitter;
            _pointer.OnGazePoint(new Vector2(at.x / V3.W, at.y / V3.H));
            return true;
        }

        // the middle E's centre (V3 units, y down)
        private Vector2 Middle()
        {
            var rect = _metric.blackRT;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var c = (corners[0] + corners[2]) / 2f;
            float k = V3.W / Screen.width;
            return new Vector2(c.x * k, (Screen.height - c.y) * k);
        }
    }


    // The whole app, both eyes, the user scripted: the home's both-eyes key and the questionnaire's answers tapped (a
    // pointer press and release on the key), the head brought from too far to the right distance, the calibration's
    // five dots played through without the camera (the same events and timing as GazeCalibrationManager.Calibrate,
    // each dot looked at), then the practice as PracticeDriver does it, the start key looked at, the test answered by
    // gaze (two levels right, one wrong, the level before it right again, which ends it), and the result's done key.
    private class FullFlowDriver
    {
        public readonly System.Text.StringBuilder Lines = new System.Text.StringBuilder();
        public readonly System.Text.StringBuilder Phases = new System.Text.StringBuilder();
        private V3Home _home;
        private QA _qa;
        private V3Questionnaire _q;
        private V3Setup _setup;
        private V3Practice _practice;
        private V3Test _test;
        private MetricTest _metric;
        private DetectDistance _detect;
        private Tobii.GazeCalibrationManager _cal;
        private FollowGazePoint2D _pointer;
        private string _phase = "";
        private float _now, _phaseAt;
        private bool _gazeOn;
        private Vector2 _gaze;
        private readonly System.Random _rng = new System.Random(11);
        // the questionnaire
        private int _qIndex = -1;
        private float _qShownAt, _qActAt;
        private int _qStep;
        // a tap in progress
        private UnityEngine.UI.Button _tapButton;
        private float _tapUpAt;
        // the calibration
        private IEnumerator _calRun;
        private Vector2 _dot;
        private bool _dotOn;
        // the practice
        private string _trial;
        private float _trialAt;
        // the test
        private int _answers;
        private bool _symbolSeen;
        private float _symbolAt;
        private static readonly bool[] Right = { true, true, true, true, true, true, false, false, false, true, true, true, true, true, true };
        private float _resultAt = -1f, _homeAt = -1f;
        private static readonly Vector2[] Wander = { new Vector2(340f, 210f), new Vector2(690f, 440f), new Vector2(600f, 170f) };

        public void Start()
        {
            _home = UnityEngine.Object.FindObjectOfType<V3Home>(true);
            _q = UnityEngine.Object.FindObjectOfType<V3Questionnaire>(true);
            _qa = (QA)Get(_q, "_qa");
            _setup = UnityEngine.Object.FindObjectOfType<V3Setup>(true);
            _practice = UnityEngine.Object.FindObjectOfType<V3Practice>(true);
            _test = UnityEngine.Object.FindObjectOfType<V3Test>(true);
            _metric = (MetricTest)Get(_test, "_test");
            var flow = UnityEngine.Object.FindObjectOfType<EyeMetricFlow>(true);
            _detect = (DetectDistance)Get(flow, "detectDistance");
            _cal = (Tobii.GazeCalibrationManager)Get(flow, "gazeCalibrationManager");
            _pointer = (FollowGazePoint2D)Get(flow, "gazePointer");
            Nuwa.onStartTTs += () => Lines.AppendLine($"{_now:0.00}\t{Nuwa.LastTTS}");
            Phase("home");
        }

        private void Phase(string name)
        {
            if (_phase == name)
                return;
            _phase = name;
            _phaseAt = _now;
            Phases.AppendLine($"{_now:0.00}\t{name}");
        }

        public bool Step(float now)
        {
            _now = now;
            float inPhase = now - _phaseAt;
            if (_tapButton != null && now >= _tapUpAt)
            {
                var ev = PointerAt(_tapButton);
                ExecuteEvents.Execute(_tapButton.gameObject, ev, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(_tapButton.gameObject, ev, ExecuteEvents.pointerClickHandler);
                _tapButton = null;
            }
            // the head at the right distance once the position check has been up a while (too far before that)
            if (_phase == "position" || (_phase != "home" && _phase != "questionnaire"))
            {
                var head = _detect.headGO.transform;
                float display = _detect.displayGO.transform.position.z;
                float dist = _phase == "position" && inPhase < 4f ? 0.62f : 0.40f;
                var p = head.position;
                head.position = new Vector3(p.x, p.y, display + (p.z >= display ? dist : -dist));
            }

            Vector2? look = null;
            switch (_phase)
            {
                case "home":
                    if (inPhase > 4f)
                    {
                        Call(_home, "Choose", 0);
                        Phase("questionnaire");
                    }
                    break;
                case "questionnaire":
                    Questionnaire();
                    break;
                case "position":
                    if ((bool)typeof(Tobii.GazeCalibrationManager).GetField("_isCalibrating", Any).GetValue(_cal) == false
                        && Get(_setup, "_view").ToString() == "CalIntro")
                    {
                        // the calibration's own start (NextButton) does nothing: the camera is not there; the dots
                        // are played here instead
                        typeof(Tobii.GazeCalibrationManager).GetField("_isCalibrating", Any).SetValue(_cal, true);
                        Phase("calintro");
                    }
                    break;
                case "calintro":
                    look = new Vector2(V3.W / 2f, V3.H / 2f);
                    if ((bool)Get(_setup, "_nextSent"))
                    {
                        _calRun = Calibrate();
                        _cal.StartCoroutine(_calRun);
                        Phase("calibration");
                    }
                    break;
                case "calibration":
                    look = _dotOn ? _dot : new Vector2(V3.W / 2f, V3.H / 2f);
                    if (_setup.InPractice)
                        Phase("practice");
                    break;
                case "practice":
                    look = PracticeLook();
                    if (!_setup.InPractice && Get(_setup, "_view").ToString() == "Countdown")
                        Phase("countdown");
                    break;
                case "countdown":
                    look = new Vector2(V3.W / 2f, V3.H / 2f);
                    if (_metric.gameObject.activeInHierarchy && !_metric.Practice)
                        Phase("test");
                    break;
                case "test":
                    look = TestLook();
                    if (((GameObject)Get(_test, "_resultPage")).activeInHierarchy)
                        Phase("result");
                    break;
                case "result":
                    look = new Vector2(300f, 300f);
                    if (inPhase > 9f && _homeAt < 0f)
                    {
                        _homeAt = now;
                        Tap(FindKey((GameObject)Get(_test, "_resultPage"), "完成"));
                    }
                    if (_homeAt >= 0f && now - _homeAt > 5f)
                        return false;
                    break;
            }
            if (look.HasValue)
                Feed(look.Value, _phase == "practice");
            return true;
        }

        private void Feed(Vector2 target, bool smooth)
        {
            if (!_gazeOn)
            {
                _gaze = target;
                _gazeOn = true;
            }
            _gaze = smooth && _follow ? Vector2.Lerp(_gaze, target, 1f - Mathf.Exp(-(1f / VideoFps) / 0.15f)) : target;
            var jitter = new Vector2((float)(_rng.NextDouble() - 0.5) * 6f, (float)(_rng.NextDouble() - 0.5) * 6f);
            var at = _gaze + jitter;
            _pointer.OnGazePoint(new Vector2(at.x / V3.W, at.y / V3.H));
        }

        private bool _follow;

        // ---- the questionnaire: each question answered once Kebbi has asked it ----
        private void Questionnaire()
        {
            if (!_qa.questionPage.activeInHierarchy)
            {
                if (_qIndex >= 0)
                    Phase("position");
                return;
            }
            if (!((GameObject)Get(_q, "_page")).activeSelf)
                return;
            int index = _qa.Current;
            if (index != _qIndex)
            {
                _qIndex = index;
                _qShownAt = _now;
                _qStep = 0;
                _qActAt = -1f;
            }
            if ((bool)Get(_q, "_busy") || _tapButton != null)
                return;
            if (!SpeechGate.Done(SpeechGate.CurrentLine))
            {
                _qActAt = -1f;
                return;
            }
            if (_qActAt < 0f)
                _qActAt = _now + 1.2f;
            if (_now < _qActAt)
                return;
            var cells = (System.Collections.IList)Get(_q, "_cells");
            object pick = null;
            foreach (var c in cells)
            {
                bool yesNo = (bool)Get(c, "YesNo");
                int option = (int)Get(c, "Option");
                // "no" to the yes / no questions; the first option of the others
                if ((yesNo && option == 1) || (!yesNo && option == 0))
                {
                    pick = c;
                    break;
                }
            }
            if (pick == null)
                return;
            if (_qStep == 0)
            {
                Tap((UnityEngine.UI.Button)Get(pick, "Button"));
                _qStep = (bool)Get(pick, "YesNo") ? 2 : 1;
                _qActAt = _now + 0.9f;
            }
            else if (_qStep == 1)
            {
                Tap(((V3.KeyParts)Get(_q, "_next")).Button);
                _qStep = 2;
            }
        }

        // ---- the calibration, as GazeCalibrationManager.Calibrate runs it, without the camera ----
        private IEnumerator Calibrate()
        {
            var t = typeof(Tobii.GazeCalibrationManager);
            t.GetMethod("HideObjectsForCalibration", Any).Invoke(_cal, null);
            Raise("CalibrationStarted");
            var sequences = (Array)t.GetField("calibrationSequence", Any).GetValue(_cal);
            foreach (var sequence in sequences)
            {
                var raw = (Array)sequence.GetType().GetField("stimuliPoints").GetValue(sequence);
                var points = (Array)t.GetMethod("OrderForGuidance", Any).Invoke(null, new object[] { raw });
                for (int i = 0; i < points.Length; i++)
                {
                    var normal = (Vector2)points.GetValue(i).GetType().GetField("screenPos").GetValue(points.GetValue(i));
                    var screen = new Vector2(normal.x * Screen.width, normal.y * Screen.height);
                    Raise("StimulusShown", i + 1, points.Length, screen);
                    float k = V3.W / Screen.width;
                    _dot = new Vector2(screen.x * k, (Screen.height - screen.y) * k);
                    // the eyes reach the dot, and it collects for a moment
                    yield return new WaitForSeconds(0.35f);
                    _dotOn = true;
                    yield return new WaitForSeconds(1.4f);
                    Raise("StimulusCleared");
                    yield return new WaitForSeconds(0.3f);
                }
                yield return new WaitForSeconds(1.5f);
            }
            _dotOn = false;
            foreach (GameObject go in (GameObject[])t.GetField("hideTheseDuringCalibration", Any).GetValue(_cal))
                go.SetActive(true);
            t.GetField("_objectsHidden", Any).SetValue(_cal, false);
            t.GetField("_isCalibrating", Any).SetValue(_cal, false);
            Raise("CalibrationEnded");
            ((GameObject)t.GetField("mainCanvas", Any).GetValue(_cal)).SetActive(true);
            ((GameObject)t.GetField("pointer", Any).GetValue(_cal)).SetActive(true);
            t.GetField("_gazeIntroShown", Any).SetValue(_cal, true);
            t.GetField("_gazeIntroConfirmed", Any).SetValue(_cal, false);
            Raise("GazeIntroStarted");
            yield return new WaitUntil(() => (bool)t.GetField("_gazeIntroConfirmed", Any).GetValue(_cal));
            Raise("GazeIntroEnded");
            yield return (IEnumerator)t.GetMethod("CountdownAndStartTest", Any).Invoke(_cal, null);
        }

        private void Raise(string name, params object[] args)
        {
            var d = (Delegate)typeof(Tobii.GazeCalibrationManager).GetField(name, Any).GetValue(_cal);
            d?.DynamicInvoke(args);
        }

        // ---- the practice (as PracticeDriver), then the start key ----
        private Vector2 PracticeLook()
        {
            _follow = false;
            if ((bool)Get(_setup, "_trialsDone"))
            {
                // the start key, once it can be chosen
                var start = (V3.KeyParts)Get(_setup, "_start");
                if (start.Button.interactable && inPhaseSince(2.5f))
                    return Centre((RectTransform)start.Button.transform);
                return new Vector2(250f, 470f);
            }
            string side = (string)Get(_metric, "answerSide");
            if (side != _trial)
            {
                _trial = side;
                _trialAt = _now;
            }
            float inTrial = _now - _trialAt;
            bool cursorOn = (bool)Get(_practice, "_cursorOn");
            bool sliding = Get(_practice, "_move").ToString() == "Slide";
            var cursorAt = (Vector2)Get(_practice, "_cursorAt");
            if (side == "right" && !_metric.OptionsVisible)
                return inTrial < 4.5f ? Wander[Mathf.Min(Wander.Length - 1, (int)(inTrial / 1.5f))] : Middle();
            if (cursorOn && (sliding || side == "right"))
            {
                _follow = true;
                return cursorAt;
            }
            if (Get(_practice, "_checkSide") != null)
                return _gaze;
            return side == "up" ? Middle() : _gaze;
        }

        private float _doneSince = -1f;

        private bool inPhaseSince(float seconds)
        {
            if (_doneSince < 0f)
                _doneSince = _now;
            return _now - _doneSince >= seconds;
        }

        // ---- the test: the middle E until the answers are in, then the right (or a wrong) one until taken ----
        private Vector2 TestLook()
        {
            if (!_metric.OptionsVisible)
            {
                _symbolSeen = false;
                return Middle();
            }
            if (!_symbolSeen)
            {
                _symbolSeen = true;
                _symbolAt = _now;
                _answers++;
            }
            if (_now - _symbolAt < 0.7f)
                return Middle();
            string side = (string)Get(_metric, "answerSide");
            bool right = Right[Mathf.Clamp(_answers - 1, 0, Right.Length - 1)];
            if (!right)
                side = side == "up" ? "right" : side == "right" ? "down" : side == "down" ? "left" : "up";
            return V3Test.OptionAt[side];
        }

        // ---- helpers ----
        private Vector2 Middle() => Centre(_metric.blackRT);

        private static Vector2 Centre(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var canvas = rect.GetComponentInParent<Canvas>().rootCanvas;
            Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var c = RectTransformUtility.WorldToScreenPoint(cam, (corners[0] + corners[2]) / 2f);
            float k = V3.W / Screen.width;
            return new Vector2(c.x * k, (Screen.height - c.y) * k);
        }

        private static PointerEventData PointerAt(UnityEngine.UI.Button button)
        {
            var c = Centre((RectTransform)button.transform);
            float k = Screen.width / V3.W;
            return new PointerEventData(EventSystem.current) { position = new Vector2(c.x * k, Screen.height - c.y * k), button = PointerEventData.InputButton.Left };
        }

        private void Tap(UnityEngine.UI.Button button)
        {
            if (button == null)
                return;
            ExecuteEvents.Execute(button.gameObject, PointerAt(button), ExecuteEvents.pointerDownHandler);
            _tapButton = button;
            _tapUpAt = _now + 0.15f;
        }

        private static UnityEngine.UI.Button FindKey(GameObject root, string label)
        {
            foreach (var b in root.GetComponentsInChildren<UnityEngine.UI.Button>(true))
                foreach (var text in b.GetComponentsInChildren<TMPro.TMP_Text>(true))
                    if (text.text == label)
                        return b;
            return null;
        }
    }

    // ==================== the page gallery ====================

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static object Get(object o, string field) => o.GetType().GetField(field, Any).GetValue(o);
    private static void Set(object o, string field, object value) => o.GetType().GetField(field, Any).SetValue(o, value);
    private static object Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, Any).Invoke(o, args);

    // Each inner page brought up directly (the flow's own state set through its fields), in both languages where the
    // layout differs.
    private static (string, Action)[] Gallery()
    {
        var q = UnityEngine.Object.FindObjectOfType<V3Questionnaire>(true);
        var setup = UnityEngine.Object.FindObjectOfType<V3Setup>(true);
        var position = UnityEngine.Object.FindObjectOfType<V3Position>(true);
        var test = UnityEngine.Object.FindObjectOfType<V3Test>(true);
        var practice = UnityEngine.Object.FindObjectOfType<V3Practice>(true);
        var presence = UnityEngine.Object.FindObjectOfType<V3Presence>(true);
        _presence = presence;
        var flow = UnityEngine.Object.FindObjectOfType<EyeMetricFlow>(true);
        var qa = (QA)Get(q, "_qa");
        var metric = (MetricTest)Get(test, "_test");
        var viewType = setup.GetType().GetNestedType("View", BindingFlags.NonPublic);
        void View(string name) => Call(setup, "Show", Enum.Parse(viewType, name), true);
        void Result(MetricTest.TestMode mode, int[] levels, string message)
        {
            ((GameObject)Get(test, "_resultPage")).SetActive(true);
            Call(test, "OnResult", mode, new System.Collections.Generic.List<int>(levels), message);
        }
        // a yes / no answer shown as chosen (as the page does for a moment before it answers)
        void ChooseFirst()
        {
            var cells = (System.Collections.IList)Get(q, "_cells");
            var first = cells[0];
            foreach (var line in (UnityEngine.UI.Image[])Get(first, "Lines"))
                line.enabled = true;
            ((UnityEngine.UI.Image)Get(first, "Mark")).gameObject.SetActive(true);
            ((V3GlassFace)Get(first, "Glass")).Lit = true;
        }
        const string Long = "兩眼視力差距較大，可能會影響日常看東西。建議安排眼科或驗光檢查，確認度數是否需要調整。";
        const string Short = "很棒！你的視力在正常範圍，看遠看近都沒問題。";
        return new (string, Action)[]
        {
            ("q1", () => { }),
            ("q4", () => Call(q, "Draw", 3, false)),
            ("q6", () => Call(q, "Draw", 5, false)),
            ("q7", () => Call(q, "Draw", 6, false)),
            ("q4_en", () => { V3.SetLang(1); Call(q, "Draw", 3, false); }),
            ("q1_chosen", () => { V3.SetLang(0); Call(q, "Draw", 0, false); ChooseFirst(); }),
            ("q4_chosen", () => { qa.ToggleQ4Option(1); qa.ToggleQ4Option(4); Call(q, "Draw", 3, false); }),
            ("q4_chosen_en", () => { V3.SetLang(1); Call(q, "Draw", 3, false); }),
            ("position", () => { V3.SetLang(0); qa.questionPage.SetActive(false); Set(position, "_confirmedUntil", Time.unscaledTime + 999f); }),
            ("cover", () => { Set(position, "_confirmedUntil", -1f); Set(setup, "_side", "right"); View("Cover"); }),
            ("calintro", () => View("CalIntro")),
            ("calfailed", () => View("CalFailed")),
            // the practice on the test page: trial 1 step 1 (the guide cursor on the middle E), step 3 (the cursor
            // at the right E), chosen right; trial 2's lead (the cursor at the top E)
            ("practice_step1", () =>
            {
                View("None");
                metric.gameObject.SetActive(true);
                metric.StartPractice("right", 2);
                // the answer E's not in yet (as before the gaze reaches the middle E)
                Set(UnityEngine.Object.FindObjectOfType<OptionReveal>(true), "_waiting", false);
                ((GameObject)Get(practice, "_view")).SetActive(true);
                metric.AnswersHeld = true;
                Call(practice, "Stage", "right", 1);
            }),
            ("practice_step3", () =>
            {
                metric.SetOptionsVisible(true);
                Call(practice, "Stage", "right", 3);
            }),
            ("practice_right", () => { metric.AnswersHeld = false; Call(practice, "Right", "right"); }),
            ("practice_2_hint", () =>
            {
                Call(practice, "ShowRight", false);
                metric.StartPractice("up", 2);
                metric.SetOptionsVisible(true);
                Call(practice, "Stage", "up", 3);
            }),
            ("practice_done", () =>
            {
                Call(practice, "Finish");
                metric.gameObject.SetActive(false);
                Set(setup, "_trialsDone", true);
                View("Practice");
            }),
            // the start key being looked at: its light part way round (held there - the look has "left" it long ago)
            ("practice_dwell", () =>
            {
                var trigger = (ButtonTrigger)Get(setup, "_startTrigger");
                Set(trigger, "_dwellTime", 0.9f);
                Set(trigger, "_exitTime", -1000f);
            }),
            ("countdown", () => { Set(setup, "_cdSeconds", 3f); Set(setup, "_side", "both"); View("Countdown"); Call(setup, "PaintCountdown"); }),
            ("stuck", () => { View("CalRun"); ((GameObject)Get(setup, "_stuck")).SetActive(true); }),
            ("test", () =>
            {
                ((GameObject)Get(setup, "_stuck")).SetActive(false);
                View("None");
                metric.gameObject.SetActive(true);
                metric.StartMeticTest();
                metric.SetOptionsVisible(true);
            }),
            ("result", () => { metric.gameObject.SetActive(false); Result(MetricTest.TestMode.Both, new[] { 7 }, Short); }),
            ("result_single", () => Result(MetricTest.TestMode.Single, new[] { 7, 6 }, Long)),
            ("result_en", () => { V3.SetLang(1); Result(MetricTest.TestMode.Single, new[] { 7, 6 }, Long); }),
            ("pause", () =>
            {
                V3.SetLang(0);
                ((GameObject)Get(test, "_resultPage")).SetActive(false);
                typeof(PositionGuide).GetProperty("Active", Any).SetValue(null, true);
                typeof(PositionGuide).GetProperty("Text", Any).SetValue(null, "請往左移一點");
            }),
            ("exit", () =>
            {
                typeof(PositionGuide).GetProperty("Active", Any).SetValue(null, false);
                ((GameObject)Get(flow, "_exitDialog")).SetActive(true);
            }),
            ("exit_pressed", () =>
            {
                // the go-home key held down, the touch's light part way out (held still: the press logic stopped)
                var key = ((GameObject)Get(flow, "_exitDialog")).GetComponentsInChildren<V3PressTint>()[1];
                key.enabled = false;
                key.Glass.Press = 1f;
                key.Glass.Ripple(new Vector2(-30f, 6f), 86f, 0.26f);
            }),
            ("still", () =>
            {
                ((GameObject)Get(flow, "_exitDialog")).SetActive(false);
                Set(presence, "_askedAt", Time.unscaledTime - 12f);
                ((GameObject)Get(presence, "_card")).SetActive(true);
            }),
        };
    }

    private static string Arg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // Adds (once) and selects a fixed-resolution game view size; the editor keeps no public API for this.
    private static void SetGameViewSize(int width, int height)
    {
        var sizesType = Type.GetType("UnityEditor.GameViewSizes,UnityEditor");
        var instance = typeof(ScriptableSingleton<>).MakeGenericType(sizesType).GetProperty("instance").GetValue(null);
        var groupType = (GameViewSizeGroupType)sizesType.GetProperty("currentGroupType").GetValue(instance);
        var group = sizesType.GetMethod("GetGroup").Invoke(instance, new object[] { (int)groupType });
        var sizeType = Type.GetType("UnityEditor.GameViewSize,UnityEditor");
        var kindType = Type.GetType("UnityEditor.GameViewSizeType,UnityEditor");
        int count = (int)group.GetType().GetMethod("GetTotalCount").Invoke(group, null);
        int index = -1;
        for (int i = 0; i < count && index < 0; i++)
        {
            var size = group.GetType().GetMethod("GetGameViewSize").Invoke(group, new object[] { i });
            if ((int)sizeType.GetProperty("width").GetValue(size) == width && (int)sizeType.GetProperty("height").GetValue(size) == height)
                index = i;
        }
        if (index < 0)
        {
            var ctor = sizeType.GetConstructor(new[] { kindType, typeof(int), typeof(int), typeof(string) });
            var size = ctor.Invoke(new object[] { Enum.ToObject(kindType, 1), width, height, "Kebbi" });
            group.GetType().GetMethod("AddCustomSize").Invoke(group, new[] { size });
            index = count;
        }
        var gameViewType = Type.GetType("UnityEditor.GameView,UnityEditor");
        var gameView = EditorWindow.GetWindow(gameViewType);
        gameViewType.GetMethod("SizeSelectionCallback", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(gameView, new object[] { index, null });
    }
}
