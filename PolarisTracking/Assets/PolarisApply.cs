// Sets this object's localPosition / localRotation from a Polaris tool every frame.
// The pose is relative to the Polaris camera (turned by the receiver's trackerUp /
// trackerForward), so make this object a child of the object that stands for the
// camera: that parent's position is where the Polaris is in the room.
//
// Put the visible model in a child object and rotate/offset that child to line the
// mesh up with the marker.
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class PolarisApply : MonoBehaviour
{
    public PolarisReceiver polarisReceiverObject;
    public PolarisReceiver.Tool toolToApply = PolarisReceiver.Tool.Probe;
    public bool applyPosition = true;
    [Tooltip("Hide this object's renderers (and its children's) while the pose is unavailable.")]
    public bool hideWhenNotVisible = true;

    [Header("Debug")]
    [Tooltip("Draw the tracked marker frame's axes (red=X, green=Y, blue=Z) and show its pose on screen.")]
    public bool showDebug = false;
    [Tooltip("Length of the debug axes, in Unity units (1 unit = 10 cm).")]
    public float debugAxisLength = 2f;

    string lastStatus = "no data";
    Renderer[] renderers;

    void Awake() => renderers = GetComponentsInChildren<Renderer>(true);

    void Update()
    {
        var receiver = polarisReceiverObject;
        if (receiver == null || !applyPosition) return;

        bool ok = receiver.TryGetPose(toolToApply, out Vector3 pos, out Quaternion rot);

        if (hideWhenNotVisible)
            foreach (var r in renderers) if (r != null) r.enabled = ok;

        // Keep the last good pose while the tool is not visible.
        if (!ok)
        {
            lastStatus = receiver.IsVisible(toolToApply) ? "no valid pose (holding last pose)"
                                                         : "NOT VISIBLE (holding last pose)";
            return;
        }

        lastStatus = "tracking";
        transform.localPosition = pos;
        transform.localRotation = rot;
    }

    // Axes of the tracked marker frame (red=X, green=Y, blue=Z), drawn on top of the
    // meshes in the Scene view, and in the Game view when its Gizmos button is on.
    void OnDrawGizmos()
    {
#if UNITY_EDITOR
        if (!showDebug) return;
        Vector3 p = transform.position;
        float len = debugAxisLength;
        bool tracking = !Application.isPlaying || lastStatus == "tracking";

        var oldZTest = Handles.zTest;
        Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
        Handles.color = tracking ? Color.red : Color.gray;
        Handles.DrawLine(p, p + transform.right * len, 4f);
        Handles.color = tracking ? Color.green : Color.gray;
        Handles.DrawLine(p, p + transform.up * len, 4f);
        Handles.color = tracking ? Color.blue : Color.gray;
        Handles.DrawLine(p, p + transform.forward * len, 4f);
        Handles.color = tracking ? Color.yellow : Color.gray;
        Handles.DrawWireDisc(p, Camera.current != null ? Camera.current.transform.forward : Vector3.up, len * 0.1f);
        Handles.Label(p + transform.up * len, $"{name}");
        Handles.zTest = oldZTest;
#endif
    }
//Red forward, green up, blue right  in polaris
    void OnGUI()
    {
        if (!showDebug || !Application.isPlaying) return;
        Vector3 p = transform.localPosition;
        Vector3 e = transform.localEulerAngles;
        string text =
            $"{name} [{toolToApply}]: {lastStatus}\n" +
            $"local pos: {p.x:F3}, {p.y:F3}, {p.z:F3}\n" +
            $"local rot: {e.x:F1}, {e.y:F1}, {e.z:F1}\n" +
            $"world rot: {transform.eulerAngles.x:F1}, {transform.eulerAngles.y:F1}, {transform.eulerAngles.z:F1}";

        int idx = (int)toolToApply;
        GUI.Box(new Rect(10, 10 + idx * 80, 460, 75), GUIContent.none);
        GUI.Label(new Rect(16, 12 + idx * 80, 450, 75), text);
    }
}
