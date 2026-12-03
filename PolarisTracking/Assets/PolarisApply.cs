// Put on an object parented under the Polaris camera object. Each frame it sets
// localPosition / localRotation to the tool's pose in the camera frame.
// Put the visible model in a child object and rotate/offset that child to line the
// mesh up with the marker (that child's Transform is the model calibration).
using UnityEngine;

public class PolarisApply : MonoBehaviour
{
    public PolarisReceiver polarisReceiverObject;
    public PolarisReceiver.Tool toolToApply = PolarisReceiver.Tool.Probe;
    public bool applyPosition = true;
    [Tooltip("Hide this object's renderers (and its children's) while the tool is not visible.")]
    public bool hideWhenNotVisible = true;

    [Header("Debug")]
    [Tooltip("Draw the tracked marker frame's axes (red=X, green=Y, blue=Z) and show its pose on screen.")]
    public bool showDebug = false;
    [Tooltip("Length of the debug axes, in Unity units.")]
    public float debugAxisLength = 0.5f;

    string lastStatus = "no data";
    Renderer[] renderers;

    void Awake() => renderers = GetComponentsInChildren<Renderer>(true);

    void Update()
    {
        var receiver = polarisReceiverObject;
        if (receiver == null || !applyPosition) return;

        bool visible = receiver.IsVisible(toolToApply);
        if (hideWhenNotVisible)
            foreach (var r in renderers) if (r != null) r.enabled = visible;

        if (!receiver.HasTool(toolToApply)) { lastStatus = "no data"; return; }
        if (!visible) { lastStatus = "NOT VISIBLE (holding last pose)"; return; }

        // Keep the last good pose when the matrix is invalid.
        if (!receiver.TryGetPose(toolToApply, out Vector3 pos, out Quaternion rot))
        {
            lastStatus = "INVALID MATRIX (holding last pose)";
            return;
        }

        lastStatus = "tracking";
        transform.localPosition = pos;
        transform.localRotation = rot;

        if (showDebug)
        {
            Vector3 p = transform.position;
            Debug.DrawRay(p, transform.right * debugAxisLength, Color.red);
            Debug.DrawRay(p, transform.up * debugAxisLength, Color.green);
            Debug.DrawRay(p, transform.forward * debugAxisLength, Color.blue);
        }
    }

    void OnDrawGizmos()
    {
        if (!showDebug) return;
        Gizmos.color = lastStatus == "tracking" ? Color.yellow : Color.gray;
        Gizmos.DrawWireSphere(transform.position, debugAxisLength * 0.1f);
    }

    void OnGUI()
    {
        if (!showDebug || !Application.isPlaying) return;
        Vector3 p = transform.localPosition;
        Vector3 e = transform.localEulerAngles;
        string text =
            $"{name} [{toolToApply}]: {lastStatus}\n" +
            $"pos in camera frame: {p.x:F3}, {p.y:F3}, {p.z:F3}\n" +
            $"rot in camera frame: {e.x:F1}, {e.y:F1}, {e.z:F1}\n" +
            $"world rot:           {transform.eulerAngles.x:F1}, {transform.eulerAngles.y:F1}, {transform.eulerAngles.z:F1}";

        int idx = (int)toolToApply;
        GUI.Box(new Rect(10, 10 + idx * 80, 420, 75), GUIContent.none);
        GUI.Label(new Rect(16, 12 + idx * 80, 410, 75), text);
    }
}
