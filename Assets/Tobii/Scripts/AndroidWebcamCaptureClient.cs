/*
  COPYRIGHT 2025 - PROPERTY OF TOBII AB
  -------------------------------------
  2025 TOBII AB - KARLSROVAGEN 2D, DANDERYD 182 53, SWEDEN - All Rights Reserved.

  NOTICE:  All information contained herein is, and remains, the property of Tobii AB and its suppliers, if any.
  The intellectual and technical concepts contained herein are proprietary to Tobii AB and its suppliers and may be
  covered by U.S.and Foreign Patents, patent applications, and are protected by trade secret or copyright law.
  Dissemination of this information or reproduction of this material is strictly forbidden unless prior written
  permission is obtained from Tobii AB.
*/

using System;
using TMPro;
using Tobii.MediaCaptureClientLib;
using Tobii.StreamEngine;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Android;
using System.Collections;
using System.Runtime.InteropServices;

public class AndroidWebcamCaptureClient : MonoBehaviour
{
    private Color32[] _pixels;
    // Capture time of the first frame, so the timestamps handed to the processor start near zero.
    private long _firstTimestampUs = -1;
    // Processes frames off the main thread (see GazeFrameWorker).
    private GazeFrameWorker _worker;

    public MediaCaptureEvent mediaCaptureEvent;
    // Set while a page shows the camera mirror (V3 head position page): each grey frame (width, height) on the
    // main thread, for display only - nothing is kept or saved.
    public static Action<sbyte[], int, int> PreviewSink;
    public UnityEvent<float, float, float> OnInitialized;
    public TMP_Dropdown dropdownCameraSelect;

    private AndroidJavaClass pluginClass;
    private bool isInitialized;

    string[] cameraIDs = new string[0];
    private float aspectRatioWidth = 0;
    private float aspectRatioHeight = 0;

    private void Awake()
    {
        if (Application.platform == RuntimePlatform.Android)
        {
            pluginClass = new AndroidJavaClass("com.tobii.AndroidCameraPlugin");
        }
    }

    private IEnumerator Start()
    {
        if (Application.platform == RuntimePlatform.Android)
        {
            var device = FindObjectOfType<StreamEngineDevice>();
            if (device != null)
                _worker = new GazeFrameWorker(device);
            else
                Debug.LogError("StreamEngineDevice not found; camera frames will not be processed.");

            if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
            {
                Debug.Log("Requesting camera permission...");
                Permission.RequestUserPermission(Permission.Camera);

                // Wait until permission is granted
                while (!Permission.HasUserAuthorizedPermission(Permission.Camera))
                {
                    Debug.Log("Waiting for camera permission...");
                    yield return new WaitForSeconds(0.5f);
                }
            }
            try
            {
                pluginClass.CallStatic("registerConfigurationChangeListener");

                // Check for front facing cameras
                // cameraIDs = pluginClass.CallStatic<string[]>("getAllFrontFacingCameraIds");
                cameraIDs = pluginClass.CallStatic<string[]>("getAllCameraIds");

                foreach (var item in cameraIDs)
                {
                    Debug.Log("\ncameraID: " + item);
                }

                if (cameraIDs.Length == 0)
                {
                    Debug.LogError("No front facing cameras found on the device.");
                    yield break;
                }

                // Remove comments to handle multiple front facing cameras
                //// If multiple front facing cameras are found, fill the dropdown list
                //if (cameraIDs.Length > 1)
                //{
                //    Debug.LogWarning("Multiple front facing cameras found on the device. Fill drop down list.");
                //    dropdownCameraSelect.gameObject.SetActive(true);
                //    dropdownCameraSelect.ClearOptions();  // Clear existing options

                //    // Create a new list with "Select Camera" as the first option
                //    List<string> optionsList = new List<string> { "Select Camera" };
                //    optionsList.AddRange(cameraIDs); // Append camera IDs

                //    dropdownCameraSelect.AddOptions(optionsList);
                //    return;
                //}

                // We only have one front facing camera so lets go ahead and use it
                dropdownCameraSelect.gameObject.SetActive(false);
                initAndGetCameraParameters(cameraIDs[0]);

            }
            catch (Exception e)
            {
                Debug.LogError($"Error in Start: {e.Message}\n{e.StackTrace}");
            }
        }
    }

    private void initAndGetCameraParameters(string cameraID)
    {
        if (Application.platform == RuntimePlatform.Android)
        {
            try
            {
                if (pluginClass == null)
                    pluginClass = new AndroidJavaClass("com.tobii.AndroidCameraPlugin");

                float[] cameraParameters = pluginClass.CallStatic<float[]>("initAndGetCameraParameters", cameraID);

                if (cameraParameters == null)
                {
                    Debug.LogError("Failed to get camera parameters.");
                    return;
                }

                float dfov = cameraParameters[0];
                aspectRatioWidth = cameraParameters[1];
                aspectRatioHeight = cameraParameters[2];

                // Start camera
                pluginClass.CallStatic("startCamera", cameraID);
                isInitialized = true;
                OnInitialized.Invoke(dfov, aspectRatioWidth, aspectRatioHeight);

                Debug.Log("Camera initialization complete");
            }
            catch (Exception e)
            {
                Debug.LogError($"Error in Start: {e.Message}\n{e.StackTrace}");
            }
        }
    }

    public void OnDropDownCameraSelect(int index)
    {
        if (Application.platform == RuntimePlatform.Android)
        {
            if (index == 0) // No camera selected
                return;

            initAndGetCameraParameters(cameraIDs[index - 1]);
        }
    }

    private void Update()
    {
        if (Application.platform != RuntimePlatform.Android)
            return;
        if (!isInitialized || pluginClass == null)
            return;

        try
        {
            AndroidJavaObject[] latest = pluginClass.CallStatic<AndroidJavaObject[]>("getLatestImageData");
            if (latest == null)
                return;

            try
            {
                sbyte[] rawData = AndroidJNIHelper.ConvertFromJNIArray<sbyte[]>(latest[0].GetRawObject());
                int[] imageWidthAndHeight = AndroidJNIHelper.ConvertFromJNIArray<int[]>(latest[1].GetRawObject());
                long[] timestampNs = AndroidJNIHelper.ConvertFromJNIArray<long[]>(latest[2].GetRawObject());
                int width = imageWidthAndHeight[0];
                int height = imageWidthAndHeight[1];

                // The camera's own capture time rather than Unity's frame delta: the processor
                // filters gaze over this clock, so a timestamp that drifts with the render rate
                // distorts it.
                long timestampUs = timestampNs[0] / 1000;
                if (_firstTimestampUs < 0)
                    _firstTimestampUs = timestampUs;

                // Inference takes 80-110 ms a frame on the robot, so it runs on the worker thread.
                // The mediaCaptureEvent is no longer raised on Android: its other listener, the
                // FrameDataPreview debug view, uploads a texture and must stay on the main thread.
                PreviewSink?.Invoke(rawData, width, height);
                GlareProbe.Sample(rawData, width, height);
                if (_worker != null)
                    _worker.Submit(rawData, width, height, timestampUs - _firstTimestampUs);
            }
            finally
            {
                // Each wrapper holds a JNI global reference; without this they pile up until a
                // finaliser happens to run, which is rare now that the frames are small.
                foreach (var wrapper in latest)
                {
                    if (wrapper != null)
                        wrapper.Dispose();
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"Error in Update: {e.Message}\n{e.StackTrace}");
        }
    }

    private void OnDestroy()
    {
        if (_worker != null)
        {
            _worker.Dispose();
            _worker = null;
        }
        if (mediaCaptureEvent != null)
            mediaCaptureEvent.RemoveAllListeners();
    }

    // The integer factor the 2100x1560 camera stream is shrunk by before Tobii sees it: 3 gives
    // 700x520, 2 gives 1050x780. 0 when unavailable (not Android, camera not started).
    public int DownsampleFactor
    {
        get
        {
            if (Application.platform != RuntimePlatform.Android || pluginClass == null)
                return 0;
            return pluginClass.CallStatic<int>("getDownsampleFactor");
        }
    }

    // Takes effect on the next frame and recreates the Tobii processor, clearing calibration.
    // Diagnostic: hold the camera at a fixed focus distance, or go back to autofocus.
    public bool SetManualFocus(float diopters)
    {
        if (pluginClass == null)
            return false;
        return pluginClass.CallStatic<bool>("setManualFocus", diopters);
    }

    // Diagnostic: one autofocus pass on a region of the image (normalised 0-1, y down), then hold.
    public bool TriggerRegionAutoFocus(Rect region)
    {
        if (pluginClass == null)
            return false;
        return pluginClass.CallStatic<bool>("triggerRegionAutoFocus", region.xMin, region.yMin, region.xMax, region.yMax);
    }

    public void RestoreAutoFocus()
    {
        pluginClass?.CallStatic("restoreAutoFocus");
    }

    public bool SetDownsampleFactor(int factor)
    {
        if (Application.platform != RuntimePlatform.Android || pluginClass == null)
            return false;
        return pluginClass.CallStatic<bool>("setDownsampleFactor", factor);
    }

    public void TriggerAutoFocus()
    {
        if (Application.platform == RuntimePlatform.Android && pluginClass != null && isInitialized)
        {
            try
            {
                pluginClass.CallStatic("triggerAutoFocus");
                Debug.Log("TriggerAutoFocus called from C#");
            }
            catch (Exception e)
            {
                Debug.LogError($"Error calling triggerAutoFocus: {e.Message}");
            }
        }
    }
}