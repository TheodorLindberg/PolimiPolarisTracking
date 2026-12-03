// Put on PolarisCamera: the scene object that stands for the physical Polaris tracker.
// The tracked tool objects (PolarisApply) are its children.
//
// Modes:
//   Fixed          The tracker has a fixed, known pose in the OR (table) frame: this
//                  object's Transform. Nothing is changed at runtime.
//   CalibrateOnce  Press "Calibrate" (Play mode). A marker placed at a known spot
//                  (anchorTarget) is averaged for calibrationSeconds, this object is
//                  placed so the marker lines up with anchorTarget, and the mode
//                  switches to Fixed. In the editor the result is written back to the
//                  scene when you stop Play: save the scene to keep it.
//   FollowMarker   Demo / testing: every frame, place this object so the anchor marker
//                  sits at anchorTarget (e.g. the patient marker at the origin).
//
// anchorTarget is where the anchor marker is in the scene, in the frame of this
// object's parent. Leave it empty to use the parent's origin. It must not be a child
// of this object. Don't scale this object or its parents.
using System.Collections;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class PolarisCameraPlacer : MonoBehaviour
{
    public enum Mode { Fixed, CalibrateOnce, FollowMarker }

    public Mode mode = Mode.FollowMarker;
    public PolarisReceiver polarisReceiverObject;
    [Tooltip("The marker that defines where the tracker is (table marker or patient marker).")]
    public PolarisReceiver.Tool anchorTool = PolarisReceiver.Tool.Origin;
    [Tooltip("Where the anchor marker is in the scene. Empty = at the parent's origin.")]
    public Transform anchorTarget;
    [Tooltip("CalibrateOnce: how long to average the marker pose.")]
    public float calibrationSeconds = 2f;

    public string Status { get; private set; } = "idle";
    public bool IsCalibrating { get; private set; }

    void Update()
    {
        if (mode != Mode.FollowMarker || IsCalibrating) return;

        var receiver = polarisReceiverObject;
        if (receiver == null) { Status = "no receiver assigned"; return; }

        // Keep the last placement while the marker is not visible.
        if (!receiver.TryGetPose(anchorTool, out Vector3 pos, out Quaternion rot))
        {
            Status = $"{anchorTool} not visible (holding last placement)";
            return;
        }

        Place(pos, rot, TargetPosition(), TargetRotation());
        Status = $"following {anchorTool}";
    }

    // Puts this object so that a marker at (markerPos, markerRot) in the tracker frame
    // ends up at (targetPos, targetRot) in the parent frame.
    void Place(Vector3 markerPos, Quaternion markerRot, Vector3 targetPos, Quaternion targetRot)
    {
        Quaternion camRot = targetRot * Quaternion.Inverse(markerRot);
        transform.localRotation = camRot;
        transform.localPosition = targetPos - camRot * markerPos;
    }

    // anchorTarget's pose in the parent frame (identity when empty)
    Vector3 TargetPosition()
    {
        if (anchorTarget == null) return Vector3.zero;
        return transform.parent != null
            ? transform.parent.InverseTransformPoint(anchorTarget.position)
            : anchorTarget.position;
    }

    Quaternion TargetRotation()
    {
        if (anchorTarget == null) return Quaternion.identity;
        return transform.parent != null
            ? Quaternion.Inverse(transform.parent.rotation) * anchorTarget.rotation
            : anchorTarget.rotation;
    }

    public void Calibrate()
    {
        if (!Application.isPlaying) { Debug.LogWarning("PolarisCameraPlacer: calibrate in Play mode."); return; }
        if (IsCalibrating) return;
        if (polarisReceiverObject == null) { Status = "no receiver assigned"; return; }
        if (anchorTarget != null && anchorTarget.IsChildOf(transform))
        {
            Status = "anchorTarget must not be a child of PolarisCamera";
            Debug.LogError("PolarisCameraPlacer: " + Status);
            return;
        }
        StartCoroutine(CalibrateRoutine());
    }

    IEnumerator CalibrateRoutine()
    {
        IsCalibrating = true;
        var receiver = polarisReceiverObject;

        Vector3 posSum = Vector3.zero;
        Vector4 rotSum = Vector4.zero;
        Quaternion first = Quaternion.identity;
        var samples = new System.Collections.Generic.List<Vector3>();

        float end = Time.time + calibrationSeconds;
        while (Time.time < end)
        {
            Status = $"calibrating... hold still ({end - Time.time:F1}s, {samples.Count} samples)";
            if (receiver.TryGetPose(anchorTool, out Vector3 pos, out Quaternion rot))
            {
                if (samples.Count == 0) first = rot;
                // q and -q are the same rotation: align signs before summing
                if (Quaternion.Dot(first, rot) < 0) rot = new Quaternion(-rot.x, -rot.y, -rot.z, -rot.w);
                rotSum += new Vector4(rot.x, rot.y, rot.z, rot.w);
                posSum += pos;
                samples.Add(pos);
            }
            yield return null;
        }

        IsCalibrating = false;
        if (samples.Count < 10)
        {
            Status = $"calibration FAILED: {anchorTool} visible in only {samples.Count} frames";
            Debug.LogError("PolarisCameraPlacer: " + Status);
            yield break;
        }

        Vector3 meanPos = posSum / samples.Count;
        Vector4 r = rotSum.normalized;
        Quaternion meanRot = new Quaternion(r.x, r.y, r.z, r.w);

        // Position jitter (RMS), in mm, as a quality indicator
        float sq = 0;
        foreach (var p in samples) sq += (p - meanPos).sqrMagnitude;
        float unitsPerMm = Mathf.Max(receiver.unitsPerMm, 1e-6f);
        float rmsMm = Mathf.Sqrt(sq / samples.Count) / unitsPerMm;

        Place(meanPos, meanRot, TargetPosition(), TargetRotation());
        mode = Mode.Fixed;

        Vector3 lp = transform.localPosition, le = transform.localEulerAngles;
        Status = $"calibrated from {samples.Count} samples, jitter {rmsMm:F2} mm RMS. Now Fixed.";
        Debug.Log($"PolarisCameraPlacer: {Status}\n" +
                  $"localPosition = ({lp.x:F4}, {lp.y:F4}, {lp.z:F4}), localEulerAngles = ({le.x:F3}, {le.y:F3}, {le.z:F3})");

        PolarisPlayModeSave.SaveTransform(transform);
        PolarisPlayModeSave.SavePlacerFixed(this);
    }

}

#if UNITY_EDITOR
[CustomEditor(typeof(PolarisCameraPlacer))]
public class PolarisCameraPlacerEditor : Editor
{
    public override bool RequiresConstantRepaint() => Application.isPlaying;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var placer = (PolarisCameraPlacer)target;

        EditorGUILayout.Space();
        if (Application.isPlaying)
            EditorGUILayout.HelpBox(placer.Status, MessageType.None);

        if (placer.mode == PolarisCameraPlacer.Mode.CalibrateOnce)
        {
            using (new EditorGUI.DisabledScope(!Application.isPlaying || placer.IsCalibrating))
            {
                if (GUILayout.Button(Application.isPlaying ? "Calibrate" : "Calibrate (enter Play mode)", GUILayout.Height(30)))
                    placer.Calibrate();
            }
        }
    }
}
#endif
