// Receives Polaris tool matrices over UDP (sent by main.py) and turns them into poses.
// Matrices arrive already left-handed, in millimetres, one per ROM file (same order).
//
// TryGetPose gives a tool's pose relative to the Polaris camera, with the camera's axes
// turned so that trackerUp becomes Unity +Y and trackerForward becomes Unity +Z.
// When the Polaris is moved or re-mounted, update trackerUp / trackerForward.
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

[DefaultExecutionOrder(-100)] // parse packets before PolarisApply reads them
public class PolarisReceiver : MonoBehaviour
{
    [Serializable] class ToolData { public bool visible; public float[] matrix; }
    [Serializable] class Packet { public ToolData[] tools; }

    public enum Tool { Origin = 0, Probe = 1 }

    public int port = 5005;
    [Tooltip("Unity units per millimetre (0.01 = 1 unit is 10 cm).")]
    public float unitsPerMm = 0.01f;
    [Tooltip("Log every received matrix (noisy).")]
    public bool logMatrices = false;

    [Header("Tracker orientation")]
    [Tooltip("The direction in the Polaris camera's frame (the 'unity' column of axis_test.py) " +
             "that is real-world UP. It becomes Unity +Y.")]
    public Vector3 trackerUp = Vector3.up;
    [Tooltip("The direction in the Polaris camera's frame that should become Unity +Z (forward). " +
             "Only its part at right angles to trackerUp is used.")]
    public Vector3 trackerForward = Vector3.forward;

    // Rotation that takes trackerUp -> Unity up and trackerForward -> Unity forward.
    public Quaternion TrackerRotation
    {
        get
        {
            if (trackerUp.sqrMagnitude < 1e-8f) return Quaternion.identity;
            Vector3 fwd = Vector3.ProjectOnPlane(trackerForward, trackerUp);
            if (fwd.sqrMagnitude < 1e-8f) return Quaternion.FromToRotation(trackerUp, Vector3.up);
            return Quaternion.Inverse(Quaternion.LookRotation(fwd.normalized, trackerUp.normalized));
        }
    }

    void OnValidate()
    {
        if (trackerUp.sqrMagnitude < 1e-8f)
            Debug.LogWarning("PolarisReceiver: trackerUp is zero, the tracker's axes are not turned.");
        else if (Vector3.ProjectOnPlane(trackerForward, trackerUp).sqrMagnitude < 1e-8f)
            Debug.LogWarning("PolarisReceiver: trackerForward is parallel to trackerUp, only trackerUp is used.");
    }

    public Matrix4x4[] Matrices { get; private set; } = new Matrix4x4[0];
    public bool[] Visible { get; private set; } = new bool[0];

    UdpClient client;
    Thread thread;
    string latestJson;
    readonly object jsonLock = new object();

    void OnEnable()
    {
        client = new UdpClient(port);
        thread = new Thread(ReceiveLoop) { IsBackground = true };
        thread.Start();
    }

    void ReceiveLoop()
    {
        var remote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (true)
            {
                string json = Encoding.UTF8.GetString(client.Receive(ref remote));
                lock (jsonLock) latestJson = json;
            }
        }
        catch (Exception) { /* socket closed */ }
    }

    void Update()
    {
        string json;
        lock (jsonLock) { json = latestJson; latestJson = null; }
        if (json == null) return;

        Packet packet = JsonUtility.FromJson<Packet>(json);
        int n = packet.tools.Length;
        var matrices = new Matrix4x4[n];
        var visible = new bool[n];

        for (int i = 0; i < n; i++)
        {
            float[] v = packet.tools[i].matrix;
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    matrices[i][r, c] = v[r * 4 + c]; // row-major from Python
            visible[i] = packet.tools[i].visible;

            if (logMatrices) Debug.Log($"Tool {(Tool)i}: Visible={visible[i]}, Matrix=\n{matrices[i]}");
        }

        Matrices = matrices;
        Visible = visible;
    }

    // Has data been received for this tool at all?
    public bool HasTool(Tool tool) => (int)tool >= 0 && (int)tool < Matrices.Length;

    public bool IsVisible(Tool tool) => HasTool(tool) && Visible[(int)tool];

    // Pose of the tool relative to the Polaris camera, turned by TrackerRotation
    // (position in Unity units).
    // False when there is no data, the tool is not visible, or the matrix is invalid.
    public bool TryGetPose(Tool tool, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        if (!IsVisible(tool)) return false;
        if (!TryMatrixToPose(Matrices[(int)tool], out position, out rotation)) return false;

        Quaternion turn = TrackerRotation;
        position = turn * (position * unitsPerMm);
        rotation = turn * rotation;
        return true;
    }

    // Matrix -> position/rotation. False on NaN/Inf or degenerate (e.g. all-zero) rotation.
    public static bool TryMatrixToPose(Matrix4x4 m, out Vector3 position, out Quaternion rotation)
    {
        position = m.GetColumn(3);
        rotation = Quaternion.identity;

        Vector3 forward = m.GetColumn(2);
        Vector3 up = m.GetColumn(1);

        if (!IsFinite(position) || !IsFinite(forward) || !IsFinite(up)) return false;
        if (forward.sqrMagnitude < 1e-8f || up.sqrMagnitude < 1e-8f) return false;
        if (Vector3.Cross(forward.normalized, up.normalized).sqrMagnitude < 1e-8f) return false;

        rotation = Quaternion.LookRotation(forward, up);
        return true;
    }

    static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    void OnDisable()
    {
        client?.Close();
        thread?.Join(100);
    }
}
