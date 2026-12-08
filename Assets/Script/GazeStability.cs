using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

// Whether the gaze can be trusted right now, from blinks and head movement.
//
// Blinks: Tobii reports no valid gaze while the eyes are shut, but the samples just before and just
// after are still marked valid while the lids are half closed, and they read low (on the robot a
// sample 190-340 px below the fixation came just before an invalid frame). So at the first invalid
// frame the last sample taken just before it is undone (InvalidAfterSample). A run of invalid frames
// counts as a blink (a single invalid frame happens without one, e.g. with glare): the first samples
// after it are dropped, and the gaze is held for a moment after the eyes open.
//
// Head movement: while the head moves or turns, webcam gaze swings far more than the eyes do. While
// Tobii's head pose moves faster than the thresholds below, and for a moment after it stops, samples
// are dropped. The robot turning its own head moves the camera, so it counts too.
//
// While Unstable, the gaze dot stays where it was. Gaze selection carries on through a blink (the dot
// stays on the option) but neither fills nor drains while the head moves (MotionHold).
//
// While the gaze dot is shown, every gaze sample is also written to
// <persistentDataPath>/gaze_stability_<time>.csv with the head pose and the decision, for tuning the
// thresholds on the device; [STAB] sums it up in the log.
public static class GazeStability
{
    // Invalid frames in a row that make a blink (~0.18 s at ~11 Hz).
    private const int BlinkFrames = 2;
    // Dropped after the eyes open: the lids are still coming up.
    private const int DropAfterBlink = 2;
    // A sample taken this close before a blink was taken with the lids already closing.
    private const float UndoBeforeBlinkSeconds = 0.25f;
    private const float HoldAfterBlinkSeconds = 0.25f;
    // Head speed beyond which the gaze is not trusted. Measured on the robot during a test: 95% of
    // samples below 6.8 cm/s and 24 deg/s, 5-second peaks 8-14 cm/s and 17-42 deg/s; shaking on
    // purpose peaked at 23-33 cm/s and 60-147 deg/s.
    public static float HeadMoveMetresPerSecond = 0.12f;
    public static float HeadTurnDegreesPerSecond = 40f;
    private const float HoldAfterHeadMoveSeconds = 0.3f;
    // Without a head pose for this long, the head is no longer taken to be moving.
    private const float PoseGapSeconds = 0.5f;
    private const int KeepLogFiles = 10;

    // An invalid frame came right after a sample was taken: undo that sample.
    public static event Action InvalidAfterSample;

    public static bool Blinking { get; private set; }
    public static bool RobotMoving { get; set; }
    public static bool HeadMoving => s_headMoving && Time.unscaledTime - s_poseSeenAt < PoseGapSeconds;
    public static bool Unstable => Blinking || MotionHold || Time.unscaledTime < s_blinkHoldUntil;
    // The head or the robot is moving, or has just stopped.
    public static bool MotionHold => RobotMoving || HeadMoving || Time.unscaledTime < s_headHoldUntil;
    // The latest eye openness from Tobii (mean of the valid eyes), NaN when not provided. Set on the
    // tracker's worker thread; only logged.
    public static volatile float EyeOpenness = float.NaN;
    // Set by EyeOpenGuide while the eyes are narrowed: the gaze reads low, so it is not used.
    public static bool EyesNarrowed { get; set; }
    // Gaze selection neither fills nor drains.
    public static bool DwellHold => MotionHold || EyesNarrowed;
    // Set by the gaze dot while it is shown: only then is the log written.
    public static bool Recording { get; set; }

    private static int s_invalidRun;
    private static float s_blinkHoldUntil, s_headHoldUntil;
    private static int s_dropLeft;
    private static float s_lastAcceptedTime = -1f;

    private static bool s_headMoving;
    private static bool s_hasPose;
    private static long s_poseTimestampUs;
    private static float s_poseSeenAt = -10f;
    private static Vector3 s_posePosition, s_poseRotationDeg;
    private static float s_prevMoveSpeed, s_prevTurnSpeed;
    private static float s_moveSpeed, s_turnSpeed;

    // per-period summary for [STAB]
    private const float SummarySeconds = 5f;
    private static float s_nextSummary;
    private static int s_valid, s_invalid, s_dropped, s_blinks, s_headHolds;
    private static float s_maxMove, s_maxTurn;

    private static StreamWriter s_csv;
    private static float s_nextFlush;
    private static bool s_csvFailed;

    // A new session: nothing carried over from the last one.
    public static void Reset()
    {
        Blinking = false;
        s_invalidRun = 0;
        s_blinkHoldUntil = s_headHoldUntil = 0f;
        s_dropLeft = 0;
        s_lastAcceptedTime = -1f;
        s_headMoving = false;
        s_hasPose = false;
    }

    // An invalid gaze frame from Tobii: the eyes are shut or not found.
    public static void NoteInvalid()
    {
        float now = Time.unscaledTime;
        s_invalid++;
        s_invalidRun++;
        Write(now, float.NaN, float.NaN, false, "invalid");
        // Only the last sample taken can be undone, and only if the invalid frame followed it closely.
        if (s_lastAcceptedTime >= 0f && now - s_lastAcceptedTime <= UndoBeforeBlinkSeconds)
            InvalidAfterSample?.Invoke();
        s_lastAcceptedTime = -1f;
        if (Blinking || s_invalidRun < BlinkFrames)
            return;
        Blinking = true;
        s_blinks++;
    }

    // A valid gaze sample (normalised, origin top-left). False: do not use it.
    public static bool Accept(Vector2 normalised)
    {
        float now = Time.unscaledTime;
        s_valid++;
        Summarise(now);
        s_invalidRun = 0;

        string reason = null;
        if (Blinking)
        {
            Blinking = false;
            s_dropLeft = DropAfterBlink;
            s_blinkHoldUntil = now + HoldAfterBlinkSeconds;
        }
        if (s_dropLeft > 0)
        {
            s_dropLeft--;
            reason = "after_blink";
        }
        else if (RobotMoving)
            reason = "robot_moving";
        else if (HeadMoving)
            reason = "head_moving";
        else if (now < s_headHoldUntil)
            reason = "hold";
        else if (now < s_blinkHoldUntil)
            reason = "blink_hold";
        else if (EyesNarrowed)
            reason = "eyes_narrowed";

        if (reason == null)
            s_lastAcceptedTime = now;
        else
            s_dropped++;
        Write(now, normalised.x, normalised.y, true, reason ?? "ok");
        return reason == null;
    }

    // Tobii head pose: its timestamp in microseconds, position in metres, rotation in radians.
    public static void NoteHeadPose(long timestampUs, Vector3 positionMetres, Vector3 rotationRadians)
    {
        float now = Time.unscaledTime;
        Vector3 rotationDeg = rotationRadians * Mathf.Rad2Deg;
        if (s_hasPose)
        {
            // Tobii's own frame times: poses can reach the main thread bunched up after a stall.
            float dt = (timestampUs - s_poseTimestampUs) * 1e-6f;
            if (dt <= 0f)
                return;
            if (dt < PoseGapSeconds)
            {
                float move = Vector3.Distance(positionMetres, s_posePosition) / dt;
                float turn = new Vector3(
                    Mathf.DeltaAngle(s_poseRotationDeg.x, rotationDeg.x),
                    Mathf.DeltaAngle(s_poseRotationDeg.y, rotationDeg.y),
                    Mathf.DeltaAngle(s_poseRotationDeg.z, rotationDeg.z)).magnitude / dt;
                // the mean of the last two, so a single noisy pose does not count as movement
                s_moveSpeed = (move + s_prevMoveSpeed) * 0.5f;
                s_turnSpeed = (turn + s_prevTurnSpeed) * 0.5f;
                s_prevMoveSpeed = move;
                s_prevTurnSpeed = turn;
                s_maxMove = Mathf.Max(s_maxMove, s_moveSpeed);
                s_maxTurn = Mathf.Max(s_maxTurn, s_turnSpeed);
                bool moving = s_moveSpeed > HeadMoveMetresPerSecond || s_turnSpeed > HeadTurnDegreesPerSecond;
                if (moving)
                {
                    if (!s_headMoving)
                        s_headHolds++;
                    s_headHoldUntil = now + HoldAfterHeadMoveSeconds;
                }
                s_headMoving = moving;
            }
            else
            {
                s_prevMoveSpeed = s_prevTurnSpeed = 0f;
                s_moveSpeed = s_turnSpeed = 0f;
                s_headMoving = false;
            }
        }
        s_hasPose = true;
        s_poseTimestampUs = timestampUs;
        s_poseSeenAt = now;
        s_posePosition = positionMetres;
        s_poseRotationDeg = rotationDeg;
    }

    private static void Summarise(float now)
    {
        if (now < s_nextSummary)
            return;
        if (s_nextSummary > 0f && s_valid + s_invalid > 0)
            Debug.Log($"[STAB] {SummarySeconds:0}s: {s_valid} valid, {s_invalid} invalid, {s_dropped} dropped | blinks {s_blinks}, head holds {s_headHolds} | max head {s_maxMove * 100f:0.0} cm/s, {s_maxTurn:0.0} deg/s");
        s_nextSummary = now + SummarySeconds;
        s_valid = s_invalid = s_dropped = s_blinks = s_headHolds = 0;
        s_maxMove = s_maxTurn = 0f;
    }

    private static void Write(float now, float x, float y, bool valid, string decision)
    {
        if (!Recording || s_csvFailed)
            return;
        try
        {
            if (s_csv == null)
                Open();
            var c = CultureInfo.InvariantCulture;
            s_csv.WriteLine(string.Join(",",
                now.ToString("0.000", c),
                float.IsNaN(x) ? "" : x.ToString("0.0000", c),
                float.IsNaN(y) ? "" : y.ToString("0.0000", c),
                valid ? "1" : "0",
                s_posePosition.x.ToString("0.0000", c), s_posePosition.y.ToString("0.0000", c), s_posePosition.z.ToString("0.0000", c),
                s_poseRotationDeg.x.ToString("0.00", c), s_poseRotationDeg.y.ToString("0.00", c), s_poseRotationDeg.z.ToString("0.00", c),
                (s_moveSpeed * 100f).ToString("0.0", c), s_turnSpeed.ToString("0.0", c),
                RobotMoving ? "1" : "0",
                float.IsNaN(EyeOpenness) ? "" : EyeOpenness.ToString("0.000", c),
                float.IsNaN(GlareProbe.SaturatedShare) ? "" : (GlareProbe.SaturatedShare * 100f).ToString("0.00", c),
                float.IsNaN(GlareProbe.MeanBrightness) ? "" : GlareProbe.MeanBrightness.ToString("0", c),
                decision));
            if (now >= s_nextFlush)
            {
                s_csv.Flush();
                s_nextFlush = now + 1f;
            }
        }
        catch (Exception e)
        {
            s_csvFailed = true;
            Debug.LogWarning("[STAB] log file disabled: " + e.Message);
        }
    }

    private static void Open()
    {
        string dir = Application.persistentDataPath;
        // keep only the most recent logs
        foreach (var old in Directory.GetFiles(dir, "gaze_stability_*.csv").OrderByDescending(f => f).Skip(KeepLogFiles - 1))
            File.Delete(old);
        string path = Path.Combine(dir, "gaze_stability_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv");
        s_csv = new StreamWriter(path, false, new UTF8Encoding(false));
        s_csv.WriteLine("time,gaze_x,gaze_y,valid,head_x_m,head_y_m,head_z_m,head_rx_deg,head_ry_deg,head_rz_deg,head_cm_s,head_deg_s,robot_moving,eye_open,glare_pct,face_mean,decision");
        Debug.Log("[STAB] writing " + path);
        Application.quitting += Close;
    }

    // Writes out what is buffered: when the gaze dot hides and when the app goes to the background.
    public static void Flush()
    {
        try { s_csv?.Flush(); } catch (Exception) { }
    }

    private static void Close()
    {
        try { s_csv?.Dispose(); } catch (Exception) { }
        s_csv = null;
    }
}
