using UnityEngine;

// Measures glare in the face area of each camera frame, for telling how glasses reflections affect the
// gaze. Only numbers are kept: the share of saturated pixels (reflections of the screen or of lamps in
// lenses burn out to white, skin rarely does) and the mean brightness, logged as [GLARE] and written to
// the gaze log. The frame itself is not kept.
public static class GlareProbe
{
    // Around the eyes once HeadFollow has centred the user (normalised, y down): FaceFocus's face area moved up.
    private static readonly Rect FaceRegion = Rect.MinMaxRect(0.35f, 0.35f, 0.65f, 0.75f);
    private const int Saturated = 250;
    private const int NearSaturated = 235;
    private const float SampleSeconds = 0.2f;
    private const float LogSeconds = 5f;

    // The latest share of saturated pixels in the face area (0-1), NaN before the first frame.
    public static float SaturatedShare { get; private set; } = float.NaN;
    public static float MeanBrightness { get; private set; } = float.NaN;

    private static float s_nextSample, s_nextLog;
    private static float s_satSum, s_satMax, s_meanSum;
    private static int s_samples;

    // A grey camera frame (one byte a pixel, rows from the top), on the main thread.
    public static void Sample(sbyte[] grey, int width, int height)
    {
        float now = Time.unscaledTime;
        if (now < s_nextSample || grey == null || grey.Length < width * height)
            return;
        s_nextSample = now + SampleSeconds;

        int x0 = (int)(FaceRegion.xMin * width), x1 = (int)(FaceRegion.xMax * width);
        int y0 = (int)(FaceRegion.yMin * height), y1 = (int)(FaceRegion.yMax * height);
        long sum = 0;
        int count = 0, saturated = 0, near = 0;
        // every second pixel each way is plenty for a share
        for (int y = y0; y < y1; y += 2)
        {
            int row = y * width;
            for (int x = x0; x < x1; x += 2)
            {
                int v = grey[row + x] & 0xFF;
                sum += v;
                count++;
                if (v >= NearSaturated)
                {
                    near++;
                    if (v >= Saturated)
                        saturated++;
                }
            }
        }
        if (count == 0)
            return;
        SaturatedShare = saturated / (float)count;
        MeanBrightness = sum / (float)count;
        s_satSum += SaturatedShare;
        s_satMax = Mathf.Max(s_satMax, SaturatedShare);
        s_meanSum += MeanBrightness;
        s_samples++;

        if (now >= s_nextLog)
        {
            if (s_nextLog > 0f && s_samples > 0)
                Debug.Log($"[GLARE] face area {x1 - x0}x{y1 - y0} px | saturated {s_satSum / s_samples * 100f:0.00}% (max {s_satMax * 100f:0.00}%) | near {near * 100f / count:0.00}% | mean {s_meanSum / s_samples:0}");
            s_nextLog = now + LogSeconds;
            s_satSum = s_satMax = s_meanSum = 0f;
            s_samples = 0;
        }
    }
}
