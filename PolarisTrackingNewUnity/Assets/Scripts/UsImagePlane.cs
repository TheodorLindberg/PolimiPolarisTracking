// UsImagePlane.cs — receive OpenIGTLink IMAGE messages and show them on the
// tracked probe, in the plane given by the image's own ImageToProbe matrix.
//
// Setup:
//   1. Put this on any GameObject. Drag the tracked probe-marker Transform
//      (ProbeTool, the object PolarisApply moves) into "Probe".
//   2. Put UsGray.shader in the project, and either assign a material using it
//      or add it to Project Settings > Graphics > Always Included Shaders.
//   3. Player Settings > Publishing Settings > Capabilities: InternetClient,
//      PrivateNetworkClientServer.
//   4. Set Host to the PC's IP (the server prints it at startup).
//
// Works with us_sim_server.py, PLUS Server (Image embedded in the Probe frame)
// and 3D Slicer. Handles OpenIGTLink header v1 and v2/v3.

using System;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

public class UsImagePlane : MonoBehaviour
{
    [Header("Connection")]
    public string host = "192.168.1.100";
    public int port = 18944;
    public string imageDeviceName = "Image";

    [Header("Scene")]
    [Tooltip("Transform of the tracked probe marker. The image becomes its child.")]
    public Transform probe;
    [Tooltip("Material using Unlit/UsGray. Created automatically if empty.")]
    public Material material;
    [Tooltip("Unity units per millimetre. Must match PolarisReceiver.unitsPerMm (0.01 = 1 unit is 10 cm).")]
    public float unitsPerMm = 0.01f;

    [Header("Calibration convention")]
    [Tooltip("Off: ImageToProbe is given in the probe's Unity local axes (as in us_sim_server.py).\n" +
             "On: it comes from PLUS/Slicer (right-handed): z gets flipped.")]
    public bool calibrationIsRightHanded = false;

    [Header("Status (read-only)")]
    public bool connected;
    public float receivedFps;
    public Vector2Int imageSize;
    public float pixelSpacingMm;
    public int frameVersion { get; private set; }
    public byte[] latestPixels { get; private set; }
    public Matrix4x4 latestImageToProbeMm { get; private set; }
    public Transform ProbeTransform => probe;

    // shared between network thread and main thread
    readonly object frameLock = new object();
    byte[] pendingPixels;
    int pendingW, pendingH;
    Matrix4x4 pendingMatrixMm;
    bool hasNewFrame;

    Thread netThread;
    volatile bool running;
    TcpClient client;

    GameObject plane;
    Texture2D texture;
    int frameCounter;
    float fpsTimer;

    // ------------------------------------------------------------------ Unity

    void Start()
    {
        if (probe == null) probe = transform;

        plane = GameObject.CreatePrimitive(PrimitiveType.Quad);
        plane.name = "US image";
        Destroy(plane.GetComponent<Collider>());
        plane.transform.SetParent(probe, false);
        if (material == null) material = new Material(Shader.Find("Unlit/UsGray"));
        plane.GetComponent<Renderer>().material = material;
        plane.SetActive(false);

        running = true;
        netThread = new Thread(NetworkLoop) { IsBackground = true };
        netThread.Start();
    }

    void Update()
    {
        byte[] pixels = null;
        int w = 0, h = 0;
        Matrix4x4 mMm = Matrix4x4.identity;

        lock (frameLock)
        {
            if (hasNewFrame)
            {
                pixels = pendingPixels; w = pendingW; h = pendingH; mMm = pendingMatrixMm;
                hasNewFrame = false;
            }
        }

        if (pixels != null)
        {
            UploadTexture(pixels, w, h);
            PlacePlane(mMm, w, h);
            latestPixels = pixels;
            latestImageToProbeMm = mMm;
            frameVersion++;
            frameCounter++;
        }

        fpsTimer += Time.deltaTime;
        if (fpsTimer > 1f) { receivedFps = frameCounter / fpsTimer; frameCounter = 0; fpsTimer = 0; }
    }

    /// <summary>Returns the newest decoded image without copying its pixel buffer.</summary>
    public bool TryGetLatestFrame(out byte[] pixels, out int width, out int height,
                                  out Matrix4x4 imageToProbeMm, out int version)
    {
        pixels = latestPixels;
        width = imageSize.x;
        height = imageSize.y;
        imageToProbeMm = latestImageToProbeMm;
        version = frameVersion;
        return pixels != null && width > 0 && height > 0;
    }

    void OnDestroy()
    {
        running = false;
        try { client?.Close(); } catch { }
    }

    // -------------------------------------------------------- image placement

    void UploadTexture(byte[] pixels, int w, int h)
    {
        if (texture == null || texture.width != w || texture.height != h)
        {
            texture = new Texture2D(w, h, TextureFormat.R8, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            material.mainTexture = texture;
        }
        // OpenIGTLink row 0 = first row of the image; Unity texture row 0 = v=0.
        // The quad below is oriented so that v=0 is the row-0 side (transducer face).
        texture.LoadRawTextureData(pixels);
        texture.Apply(false);
    }

    // matrixMm maps pixel (i, j, 0, 1) -> probe coordinates in mm
    void PlacePlane(Matrix4x4 matrixMm, int w, int h)
    {
        Matrix4x4 m = matrixMm;
        if (calibrationIsRightHanded)
        {
            // right-handed (PLUS/VTK) -> Unity left-handed: mirror z on both sides
            Matrix4x4 flip = Matrix4x4.Scale(new Vector3(1, 1, -1));
            m = flip * m * flip;
        }

        Vector3 colStep = (Vector3)m.GetColumn(0) * unitsPerMm;   // units per column
        Vector3 rowStep = (Vector3)m.GetColumn(1) * unitsPerMm;   // units per row
        Vector3 origin = (Vector3)m.GetColumn(3) * unitsPerMm;    // centre of pixel (0,0)

        Vector3 x = colStep.normalized;
        Vector3 y = rowStep.normalized;
        Vector3 z = Vector3.Cross(x, y).normalized;

        // Quad: 1x1 in local XY, centred. local +x = columns, +y = rows (depth).
        // LookRotation(z, y) gives right = Cross(y, z) = x.
        Vector3 center = origin + colStep * (w - 1) * 0.5f + rowStep * (h - 1) * 0.5f;
        plane.transform.localPosition = center;
        plane.transform.localRotation = Quaternion.LookRotation(z, y);
        plane.transform.localScale = new Vector3(colStep.magnitude * w, rowStep.magnitude * h, 1f);
        plane.SetActive(true);

        imageSize = new Vector2Int(w, h);
        pixelSpacingMm = colStep.magnitude / Mathf.Max(unitsPerMm, 1e-6f);
    }

    // ----------------------------------------------------------- networking

    void NetworkLoop()
    {
        var header = new byte[58];
        while (running)
        {
            try
            {
                client = new TcpClient { NoDelay = true, ReceiveBufferSize = 1 << 20 };
                client.Connect(host, port);
                var stream = client.GetStream();
                connected = true;
                Debug.Log($"[UsImagePlane] connected to {host}:{port}");

                while (running)
                {
                    ReadExactly(stream, header, 58);
                    ushort version = ReadU16(header, 0);
                    string type = ReadString(header, 2, 12);
                    string device = ReadString(header, 14, 20);
                    long bodySize = (long)ReadU64(header, 42);

                    var body = new byte[bodySize];
                    ReadExactly(stream, body, (int)bodySize);

                    // v2/v3: body = extended header + content + metadata
                    int contentStart = 0, contentEnd = (int)bodySize;
                    if (version >= 2)
                    {
                        ushort extHeaderSize = ReadU16(body, 0);
                        ushort metaHeaderSize = ReadU16(body, 2);
                        uint metaSize = ReadU32(body, 4);
                        contentStart = extHeaderSize;
                        contentEnd = (int)bodySize - metaHeaderSize - (int)metaSize;
                    }

                    if (type == "IMAGE" && device == imageDeviceName)
                        ParseImage(body, contentStart, contentEnd);
                }
            }
            catch (Exception e)
            {
                if (running) Debug.LogWarning($"[UsImagePlane] {e.Message} — retrying");
            }
            connected = false;
            try { client?.Close(); } catch { }
            if (running) Thread.Sleep(1000);
        }
    }

    void ParseImage(byte[] b, int start, int end)
    {
        int p = start;
        // ushort headerVersion = ReadU16(b, p);
        byte components = b[p + 2];
        byte scalarType = b[p + 3];          // 3 = uint8
        int w = ReadU16(b, p + 6);
        int h = ReadU16(b, p + 8);
        int d = ReadU16(b, p + 10);

        if (components != 1 || scalarType != 3 || d != 1)
        {
            Debug.LogWarning($"[UsImagePlane] need 8-bit grayscale 2D, got comp={components} type={scalarType} d={d}");
            return;
        }

        // t (column step), s (row step), n, c (image CENTRE), mm
        var f = new float[12];
        for (int k = 0; k < 12; k++) f[k] = ReadF32(b, p + 12 + 4 * k);
        Vector3 t = new Vector3(f[0], f[1], f[2]);
        Vector3 s = new Vector3(f[3], f[4], f[5]);
        Vector3 n = new Vector3(f[6], f[7], f[8]);
        Vector3 c = new Vector3(f[9], f[10], f[11]);
        // OpenIGTLink stores the centre; convert to the position of pixel (0,0)
        Vector3 origin = c - t * (w - 1) * 0.5f - s * (h - 1) * 0.5f;

        var m = Matrix4x4.identity;
        m.SetColumn(0, new Vector4(t.x, t.y, t.z, 0));
        m.SetColumn(1, new Vector4(s.x, s.y, s.z, 0));
        m.SetColumn(2, new Vector4(n.x, n.y, n.z, 0));
        m.SetColumn(3, new Vector4(origin.x, origin.y, origin.z, 1));

        int pixelStart = p + 72;
        int count = w * h;
        if (end - pixelStart < count) { Debug.LogWarning("[UsImagePlane] short image"); return; }

        var pixels = new byte[count];
        Buffer.BlockCopy(b, pixelStart, pixels, 0, count);

        lock (frameLock)
        {
            pendingPixels = pixels; pendingW = w; pendingH = h; pendingMatrixMm = m;
            hasNewFrame = true;              // older unshown frame is simply dropped
        }
    }

    // ------------------------------------------------- big-endian helpers

    static void ReadExactly(NetworkStream s, byte[] buf, int n)
    {
        int got = 0;
        while (got < n)
        {
            int r = s.Read(buf, got, n - got);
            if (r <= 0) throw new Exception("connection closed");
            got += r;
        }
    }
    static ushort ReadU16(byte[] b, int o) => (ushort)((b[o] << 8) | b[o + 1]);
    static uint ReadU32(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);
    static ulong ReadU64(byte[] b, int o) => ((ulong)ReadU32(b, o) << 32) | ReadU32(b, o + 4);
    static float ReadF32(byte[] b, int o)
    {
        var tmp = new byte[4] { b[o + 3], b[o + 2], b[o + 1], b[o] };   // to little-endian
        return BitConverter.ToSingle(tmp, 0);
    }
    static string ReadString(byte[] b, int o, int len) => Encoding.ASCII.GetString(b, o, len).TrimEnd('\0');
}
