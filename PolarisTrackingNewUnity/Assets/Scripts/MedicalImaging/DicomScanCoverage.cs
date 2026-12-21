using UnityEngine;

/// <summary>Accumulates tracked-plane coverage in a low-resolution volume mask.</summary>
[DefaultExecutionOrder(100)]
public sealed class DicomScanCoverage : MonoBehaviour
{
    public DicomVolumeClient volumeClient;
    [Range(16, 128)] public int resolution = 64;
    [Min(0.02f)] public float updateInterval = 0.2f;
    [Min(1f)] public float planeThicknessMm = 12f;
    [Min(0.01f)] public float unitsPerMm = 0.01f;
    [Min(0.1f)] public float stationaryPositionMm = 1f;
    [Range(0.1f, 20f)] public float stationaryAngleDegrees = 1f;

    [Header("Runtime telemetry")]
    public float CoverageFraction;
    public float LastOverlapRatio;
    public float LastNewFraction;
    public string Classification = "WAITING";
    public int ObservedSamples;
    public int TotalSamples;

    public Texture3D CoverageTexture { get; private set; }

    byte[] mask;
    Transform sliceTransform;
    DicomVolumeRenderer volumeRenderer;
    float nextUpdate;
    bool hasPreviousPose;
    Vector3 previousPosition;
    Quaternion previousRotation;

    /// <summary>Resolves scene peers and allocates the persistent GPU coverage mask.</summary>
    void Start()
    {
        Transform parent = transform.parent == null ? transform : transform.parent;
        sliceTransform = parent.Find("TrackedUltrasoundSlice");
        volumeRenderer = GetComponent<DicomVolumeRenderer>();
        if (sliceTransform != null)
        {
            DicomSliceViewer viewer = sliceTransform.GetComponent<DicomSliceViewer>();
            if (viewer != null) unitsPerMm = viewer.unitsPerMm;
        }
        resolution = Mathf.Clamp(resolution, 16, 128);
        TotalSamples = resolution * resolution * resolution;
        mask = new byte[TotalSamples];
        CoverageTexture = new Texture3D(resolution, resolution, resolution, TextureFormat.R8, false)
        {
            name = "DICOM scan coverage",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Point
        };
        CoverageTexture.SetPixelData(mask, 0);
        CoverageTexture.Apply(false, false);
        volumeRenderer?.SetCoverageTexture(CoverageTexture);
    }

    /// <summary>Samples the tracked plane at a throttled cadence and updates coverage telemetry.</summary>
    void Update()
    {
        if (volumeClient == null || !volumeClient.Ready || sliceTransform == null || CoverageTexture == null || Time.unscaledTime < nextUpdate)
            return;
        nextUpdate = Time.unscaledTime + Mathf.Max(0.02f, updateInterval);
        volumeRenderer?.SetCoverageTexture(CoverageTexture);

        float thickness = planeThicknessMm * unitsPerMm / Mathf.Max(Mathf.Abs(sliceTransform.localScale.z), 0.0001f);
        Matrix4x4 volumeToPlane = sliceTransform.worldToLocalMatrix * transform.localToWorldMatrix;
        int touched = 0;
        int newlyObserved = 0;
        for (int z = 0; z < resolution; z++)
        for (int y = 0; y < resolution; y++)
        for (int x = 0; x < resolution; x++)
        {
            Vector3 localVolume = new Vector3((x + 0.5f) / resolution - 0.5f,
                                               (y + 0.5f) / resolution - 0.5f,
                                               (z + 0.5f) / resolution - 0.5f);
            Vector3 planeLocal = volumeToPlane.MultiplyPoint3x4(localVolume);
            if (Mathf.Abs(planeLocal.x) > 0.5f || Mathf.Abs(planeLocal.y) > 0.5f || Mathf.Abs(planeLocal.z) > thickness)
                continue;
            int index = x + resolution * (y + resolution * z);
            touched++;
            if (mask[index] == 0)
            {
                mask[index] = 255;
                newlyObserved++;
                ObservedSamples++;
            }
        }

        float overlap = touched == 0 ? 0f : (touched - newlyObserved) / (float)touched;
        LastOverlapRatio = overlap;
        LastNewFraction = touched == 0 ? 0f : newlyObserved / (float)touched;
        CoverageFraction = ObservedSamples / (float)Mathf.Max(TotalSamples, 1);
        bool stationary = hasPreviousPose &&
                          Vector3.Distance(previousPosition, sliceTransform.position) <= stationaryPositionMm * unitsPerMm &&
                          Quaternion.Angle(previousRotation, sliceTransform.rotation) <= stationaryAngleDegrees;
        Classification = touched == 0 ? "OUTSIDE" :
                         stationary ? "STATIONARY" :
                         overlap >= 0.9f ? "REVISITED" :
                         overlap <= 0.1f ? "NEW" : "PARTIAL";
        previousPosition = sliceTransform.position;
        previousRotation = sliceTransform.rotation;
        hasPreviousPose = true;
        CoverageTexture.SetPixelData(mask, 0);
        CoverageTexture.Apply(false, false);
    }

    /// <summary>Clears all accumulated observations while retaining the allocated GPU texture.</summary>
    public void ResetCoverage()
    {
        if (mask == null) return;
        System.Array.Clear(mask, 0, mask.Length);
        ObservedSamples = 0;
        CoverageFraction = 0f;
        LastOverlapRatio = 0f;
        LastNewFraction = 0f;
        Classification = "WAITING";
        hasPreviousPose = false;
        CoverageTexture.SetPixelData(mask, 0);
        CoverageTexture.Apply(false, false);
    }

    /// <summary>Releases the coverage texture owned by this component.</summary>
    void OnDestroy()
    {
        if (CoverageTexture != null) Destroy(CoverageTexture);
    }
}
