using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

[Serializable]
/// <summary>Serializable physical geometry and display metadata for one volume.</summary>
public sealed class DicomVolumeMetadata
{
    public int[] dimensions;
    public string modality;
    public float[] spacing_mm;
    public float[] voxel_to_lps_mm;
    public float[] lps_mm_to_voxel;
    public string format;
    public string order;
    public float minimum;
    public float maximum;
    public float center;
    public float width;
}

[Serializable]
/// <summary>Serializable public session manifest returned by the receiver.</summary>
public sealed class DicomSession
{
    public string id;
    public string state;
    public string updated;
    public DicomVolumeMetadata volume;
}

/// <summary>Downloads one local receiver volume and exposes its little-endian samples.</summary>
public sealed class DicomVolumeClient : MonoBehaviour
{
    [Header("Backend")]
    public string baseUrl = "http://127.0.0.1:8000";
    public string sessionId;
    public bool loadOnStart;
    public bool showFullVolume = true;
    public bool progressiveReveal;
    [Range(16, 128)] public int coverageResolution = 64;
    [Min(0.02f)] public float coverageUpdateInterval = 0.2f;
    [Min(1f)] public float coveragePlaneThicknessMm = 12f;
    public bool enableUsReconstruction = true;
    [Range(16, 128)] public int usReconstructionResolution = 64;
    [Range(1024, 65536)] public int usMaxPixelsPerFrame = 16384;
    [Min(0.1f)] public float usPlaneThicknessMm = 3f;
    [Range(1, 8)] public int usThicknessSamples = 2;

    public DicomVolumeMetadata Metadata { get; private set; }
    public float[] Voxels { get; private set; }
    public Texture3D Texture { get; private set; }
    public bool Ready { get; private set; }
    public string LastError { get; private set; }
    public event Action Loaded;

    void Start()
    {
        if (loadOnStart && !string.IsNullOrWhiteSpace(sessionId))
            StartCoroutine(Load());
    }

    /// <summary>Starts loading the configured session from the receiver.</summary>
    public void LoadConfiguredSession()
    {
        StartCoroutine(Load());
    }

    /// <summary>Loads metadata first, validates the binary length, and decodes float samples.</summary>
    public IEnumerator Load()
    {
        Ready = false;
        LastError = null;
        string normalized = baseUrl.TrimEnd('/');
        using (UnityWebRequest sessionRequest = UnityWebRequest.Get(normalized + "/api/v1/sessions/" + sessionId))
        {
            yield return sessionRequest.SendWebRequest();
            if (sessionRequest.result != UnityWebRequest.Result.Success)
            {
                LastError = sessionRequest.error;
                yield break;
            }
            DicomSession session = JsonUtility.FromJson<DicomSession>(sessionRequest.downloadHandler.text);
            if (session == null || session.state != "ready" || session.volume == null)
            {
                LastError = "Session is not ready";
                yield break;
            }
            Metadata = session.volume;
        }

        using (UnityWebRequest volumeRequest = UnityWebRequest.Get(normalized + "/api/v1/sessions/" + sessionId + "/volume/data"))
        {
            volumeRequest.downloadHandler = new DownloadHandlerBuffer();
            yield return volumeRequest.SendWebRequest();
            if (volumeRequest.result != UnityWebRequest.Result.Success)
            {
                LastError = volumeRequest.error;
                yield break;
            }
            byte[] raw = volumeRequest.downloadHandler.data;
            if (raw == null || raw.Length != Metadata.dimensions[0] * Metadata.dimensions[1] * Metadata.dimensions[2] * 4)
            {
                LastError = "Volume payload length does not match metadata";
                yield break;
            }
            Voxels = new float[raw.Length / 4];
            Buffer.BlockCopy(raw, 0, Voxels, 0, raw.Length);
        }
        Ready = true;
        if (showFullVolume) EnsureFullVolume();
        Loaded?.Invoke();
    }

    /// <summary>Creates the shared GPU texture in the same x-fastest layout as the backend.</summary>
    public Texture3D GetOrCreateTexture()
    {
        if (Texture != null) return Texture;
        Texture = new Texture3D(Metadata.dimensions[0], Metadata.dimensions[1], Metadata.dimensions[2],
                                TextureFormat.RFloat, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            name = "DICOM volume"
        };
        Texture.SetPixelData(Voxels, 0);
        Texture.Apply(false, true);
        return Texture;
    }

    /// <summary>Creates a sibling volume box so the full dataset is visible without scene editing.</summary>
    void EnsureFullVolume()
    {
        Transform parent = transform.parent == null ? transform : transform.parent;
        Transform existing = parent.Find("DICOMFullVolume");
        GameObject volumeObject = existing == null ? GameObject.CreatePrimitive(PrimitiveType.Cube) : existing.gameObject;
        if (existing == null)
        {
            volumeObject.name = "DICOMFullVolume";
            volumeObject.transform.SetParent(parent, false);
        }
        DicomVolumeRenderer renderer = volumeObject.GetComponent<DicomVolumeRenderer>() ?? volumeObject.AddComponent<DicomVolumeRenderer>();
        renderer.volumeClient = this;
        renderer.progressiveReveal = progressiveReveal;
        DicomScanCoverage coverage = volumeObject.GetComponent<DicomScanCoverage>() ?? volumeObject.AddComponent<DicomScanCoverage>();
        coverage.volumeClient = this;
        coverage.resolution = coverageResolution;
        coverage.updateInterval = coverageUpdateInterval;
        coverage.planeThicknessMm = coveragePlaneThicknessMm;
        if (enableUsReconstruction)
        {
            UltrasoundVolumeAccumulator accumulator = volumeObject.GetComponent<UltrasoundVolumeAccumulator>() ?? volumeObject.AddComponent<UltrasoundVolumeAccumulator>();
            accumulator.volumeClient = this;
            accumulator.resolution = usReconstructionResolution;
            accumulator.maxPixelsPerFrame = usMaxPixelsPerFrame;
            accumulator.planeThicknessMm = usPlaneThicknessMm;
            accumulator.thicknessSamples = usThicknessSamples;
        }
    }

    void OnDestroy()
    {
        if (Texture != null) Destroy(Texture);
    }
}
