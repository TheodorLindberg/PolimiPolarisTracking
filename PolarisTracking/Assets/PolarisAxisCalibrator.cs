// Lines up real-world directions with Unity's axes.
//
// Press "Record UP" and move the probe in a straight line from low to high
// (real-world up) during the recording. Then press "Record FORWARD" and move it in a
// straight line in the direction that should become Unity +Z (e.g. away from you, or
// towards the patient's head). "Apply" computes the rotation that maps those two
// directions onto Unity up / forward and puts it on rotationTarget.
//
// Which settings to use:
//   PolarisCameraPlacer in FollowMarker (marker at anchorTarget):
//       relativeToReferenceTool = on, referenceTool = the anchor tool,
//       rotationTarget = the placer's anchorTarget (an object under TrackingSpace).
//   PolarisCameraPlacer in Fixed (tracker at a known pose):
//       relativeToReferenceTool = off, rotationTarget = PolarisCamera.
// rotationTarget must be a child of TrackingSpace (same parent as PolarisCamera).
// In the editor the result is written back to the scene when Play stops: save the scene.
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class PolarisAxisCalibrator : MonoBehaviour
{
    public PolarisReceiver polarisReceiverObject;
    [Tooltip("The tool you move during recording.")]
    public PolarisReceiver.Tool movingTool = PolarisReceiver.Tool.Probe;
    [Tooltip("Measure the motion in the reference tool's frame (on) or the tracker's frame (off).")]
    public bool relativeToReferenceTool = true;
    public PolarisReceiver.Tool referenceTool = PolarisReceiver.Tool.Origin;
    [Tooltip("The Transform whose rotation is set by Apply.")]
    public Transform rotationTarget;
    public float recordSeconds = 3f;
    [Tooltip("The stroke must be at least this long.")]
    public float minTravelMm = 80f;

    [Header("Result (read only)")]
    [SerializeField] Vector3 upDirection;
    [SerializeField] Vector3 forwardDirection;
    [SerializeField] bool hasUp, hasForward;

    public string Status { get; private set; } = "idle";
    public bool IsRecording { get; private set; }
    public bool HasUp => hasUp;
    public bool HasForward => hasForward;

    public void RecordUp() => StartRecording(true);
    public void RecordForward() => StartRecording(false);

    void StartRecording(bool up)
    {
        if (!Application.isPlaying || IsRecording) return;
        if (polarisReceiverObject == null) { Status = "no receiver assigned"; return; }
        StartCoroutine(Record(up));
    }

    bool TrySample(out Vector3 p)
    {
        p = Vector3.zero;
        var rx = polarisReceiverObject;
        if (!rx.TryGetPose(movingTool, out Vector3 pos, out _)) return false;
        if (!relativeToReferenceTool) { p = pos; return true; }
        if (!rx.TryGetPose(referenceTool, out Vector3 rPos, out Quaternion rRot)) return false;
        p = Quaternion.Inverse(rRot) * (pos - rPos);
        return true;
    }

    IEnumerator Record(bool up)
    {
        IsRecording = true;
        string what = up ? "UP (low -> high)" : "FORWARD";
        var samples = new List<Vector3>();

        // Short countdown so you can get ready
        for (float t = 1.5f; t > 0; t -= Time.deltaTime)
        {
            Status = $"get ready to move {what} in {t:F1}s";
            yield return null;
        }

        float end = Time.time + recordSeconds;
        while (Time.time < end)
        {
            Status = $"MOVE {what} now ({end - Time.time:F1}s, {samples.Count} samples)";
            if (TrySample(out Vector3 p)) samples.Add(p);
            yield return null;
        }
        IsRecording = false;

        if (samples.Count < 20)
        {
            Status = $"FAILED: tools visible in only {samples.Count} frames";
            yield break;
        }

        Vector3 dir = PrincipalDirection(samples, out float alongMm, out float offAxisMm);
        Vector3 travel = samples[samples.Count - 1] - samples[0];
        if (Vector3.Dot(dir, travel) < 0) dir = -dir;

        float unitsPerMm = Mathf.Max(polarisReceiverObject.unitsPerMm, 1e-6f);
        float travelMm = travel.magnitude / unitsPerMm;
        alongMm /= unitsPerMm; offAxisMm /= unitsPerMm;

        if (travelMm < minTravelMm)
        {
            Status = $"FAILED: moved only {travelMm:F0} mm from start to end (need {minTravelMm:F0})";
            yield break;
        }

        if (up) { upDirection = dir; hasUp = true; }
        else { forwardDirection = dir; hasForward = true; }

        string frame = relativeToReferenceTool ? $"{referenceTool} frame" : "tracker frame";
        Status = $"{(up ? "UP" : "FORWARD")} = ({dir.x:F3}, {dir.y:F3}, {dir.z:F3}) in {frame}; " +
                 $"travel {travelMm:F0} mm, wobble {offAxisMm:F1} mm vs spread {alongMm:F1} mm";
        if (hasUp && hasForward)
            Status += $"\nangle UP/FORWARD = {Vector3.Angle(upDirection, forwardDirection):F1}° (should be near 90)";
        Debug.Log("PolarisAxisCalibrator: " + Status);
    }

    // Main axis of a point cloud (power iteration on the covariance matrix).
    static Vector3 PrincipalDirection(List<Vector3> pts, out float alongStd, out float offStd)
    {
        Vector3 mean = Vector3.zero;
        foreach (var p in pts) mean += p;
        mean /= pts.Count;

        float xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (var p in pts)
        {
            Vector3 d = p - mean;
            xx += d.x * d.x; xy += d.x * d.y; xz += d.x * d.z;
            yy += d.y * d.y; yz += d.y * d.z; zz += d.z * d.z;
        }
        Vector3 v = (pts[pts.Count - 1] - pts[0]).normalized;
        if (v == Vector3.zero) v = Vector3.up;
        for (int i = 0; i < 100; i++)
        {
            v = new Vector3(xx * v.x + xy * v.y + xz * v.z,
                            xy * v.x + yy * v.y + yz * v.z,
                            xz * v.x + yz * v.y + zz * v.z).normalized;
        }

        float along = 0, off = 0;
        foreach (var p in pts)
        {
            Vector3 d = p - mean;
            float a = Vector3.Dot(d, v);
            along += a * a;
            off += (d - a * v).sqrMagnitude;
        }
        alongStd = Mathf.Sqrt(along / pts.Count);
        offStd = Mathf.Sqrt(off / pts.Count);
        return v;
    }

    public void Apply()
    {
        if (rotationTarget == null) { Status = "no rotationTarget assigned"; return; }
        if (!hasUp) { Status = "record UP first"; return; }

        // A placer that moves rotationTarget every frame would overwrite the result.
        var placer = rotationTarget.GetComponent<PolarisCameraPlacer>();
        if (placer != null && placer.mode != PolarisCameraPlacer.Mode.Fixed)
        {
            Status = $"{rotationTarget.name} is moved by its PolarisCameraPlacer ({placer.mode}), which would overwrite " +
                     "the rotation. Set the placer to Fixed, or (to stay relative to a marker) set rotationTarget " +
                     "to the placer's anchorTarget and turn relativeToReferenceTool on.";
            Debug.LogWarning("PolarisAxisCalibrator: " + Status);
            return;
        }
        if (placer == null && relativeToReferenceTool == false && rotationTarget.GetComponentInChildren<PolarisApply>() == null)
            Debug.LogWarning("PolarisAxisCalibrator: relativeToReferenceTool is off, so rotationTarget should be PolarisCamera.");

        Quaternion q;
        if (hasForward)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(forwardDirection, upDirection);
            if (fwd.sqrMagnitude < 1e-6f) { Status = "FORWARD is parallel to UP: record it again"; return; }
            // Rotation that takes up -> Vector3.up and forward -> Vector3.forward
            q = Quaternion.Inverse(Quaternion.LookRotation(fwd.normalized, upDirection));
        }
        else
        {
            // Only UP known: smallest rotation that makes it vertical (heading unchanged)
            q = Quaternion.FromToRotation(upDirection, Vector3.up);
        }

        rotationTarget.localRotation = q;
        PolarisPlayModeSave.SaveTransform(rotationTarget);
        Vector3 e = q.eulerAngles;
        Status = $"applied rotation ({e.x:F1}, {e.y:F1}, {e.z:F1}) to {rotationTarget.name}";
        Debug.Log("PolarisAxisCalibrator: " + Status);
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(PolarisAxisCalibrator))]
public class PolarisAxisCalibratorEditor : Editor
{
    public override bool RequiresConstantRepaint() => Application.isPlaying;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var c = (PolarisAxisCalibrator)target;
        EditorGUILayout.Space();

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play mode to calibrate.", MessageType.Info);
            return;
        }

        EditorGUILayout.HelpBox(c.Status, MessageType.None);
        using (new EditorGUI.DisabledScope(c.IsRecording))
        {
            if (GUILayout.Button("1. Record UP (move low -> high)", GUILayout.Height(28))) c.RecordUp();
            if (GUILayout.Button("2. Record FORWARD", GUILayout.Height(28))) c.RecordForward();
            using (new EditorGUI.DisabledScope(!c.HasUp))
                if (GUILayout.Button("3. Apply", GUILayout.Height(28))) c.Apply();
        }
    }
}
#endif
