using UnityEngine;

/// <summary>Integrates tracked grayscale US frames into a persistent low-resolution volume.</summary>
[DefaultExecutionOrder(110)]
public sealed class UltrasoundVolumeAccumulator : MonoBehaviour
{
    public DicomVolumeClient volumeClient;
    public UsImagePlane usImagePlane;
    public bool autoFindUsImage = true;
    [Range(16, 128)] public int resolution = 64;
    [Range(1024, 65536)] public int maxPixelsPerFrame = 16384;
    [Min(0.1f)] public float planeThicknessMm = 3f;
    [Range(1, 8)] public int thicknessSamples = 2;
    public bool renderReconstruction = true;
    [Range(0.01f, 1f)] public float opacity = 0.45f;
    [Range(16, 256)] public int sampleCount = 128;

    [Header("Runtime telemetry")]
    public string status = "WAITING_FOR_US";
    public int framesIntegrated;
    public int samplesIntegrated;
    public int observedVoxels;
    public float observedFraction;

    public Texture3D IntensityTexture { get; private set; }
    public Texture3D CoverageTexture { get; private set; }

    byte[] intensity;
    byte[] weights;
    Transform volumeTransform;
    GameObject reconstructionObject;
    Material reconstructionMaterial;
    int lastFrameVersion = -1;

    /// <summary>Allocates reconstruction textures and prepares the optional ray-marched preview.</summary>
    void Start()
    {
        volumeTransform = transform;
        if (volumeClient == null && transform.parent != null)
            volumeClient = transform.parent.GetComponentInChildren<DicomVolumeClient>(true);
        resolution = Mathf.Clamp(resolution, 16, 128);
        maxPixelsPerFrame = Mathf.Clamp(maxPixelsPerFrame, 1024, 65536);
        thicknessSamples = Mathf.Clamp(thicknessSamples, 1, 8);
        int voxelCount = resolution * resolution * resolution;
        intensity = new byte[voxelCount];
        weights = new byte[voxelCount];
        IntensityTexture = CreateTexture("US reconstructed intensity");
        CoverageTexture = CreateTexture("US reconstructed coverage");
        UploadTextures();
        if (renderReconstruction) BuildRenderer();
    }

    /// <summary>Consumes each newly published US frame and splats it into volume-local voxels.</summary>
    void Update()
    {
        if (autoFindUsImage && usImagePlane == null)
            usImagePlane = FindObjectOfType<UsImagePlane>();
        if (usImagePlane == null)
        {
            status = "WAITING_FOR_US";
            return;
        }
        if (!usImagePlane.TryGetLatestFrame(out byte[] pixels, out int width, out int height,
                                           out Matrix4x4 imageToProbeMm, out int version))
        {
            status = "WAITING_FOR_FRAME";
            return;
        }
        if (version == lastFrameVersion)
        {
            status = framesIntegrated > 0 ? "READY" : "WAITING_FOR_FRAME";
            return;
        }
        if (usImagePlane.ProbeTransform == null)
        {
            status = "WAITING_FOR_PROBE";
            return;
        }
        IntegrateFrame(pixels, width, height, imageToProbeMm);
        lastFrameVersion = version;
        framesIntegrated++;
        status = "READY";
        UploadTextures();
    }

    /// <summary>Projects a downsampled image through the calibrated probe pose and updates weighted voxels.</summary>
    void IntegrateFrame(byte[] pixels, int width, int height, Matrix4x4 imageToProbeMm)
    {
        Matrix4x4 probeToWorld = usImagePlane.ProbeTransform.localToWorldMatrix;
        Matrix4x4 volumeWorldToLocal = volumeTransform.worldToLocalMatrix;
        Vector3 normalMm = ((Vector3)imageToProbeMm.GetColumn(2)).normalized;
        if (normalMm.sqrMagnitude < 1e-8f)
            normalMm = Vector3.forward;
        float spacingMm = usImagePlane.unitsPerMm;
        int stride = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt((float)(width * height) / maxPixelsPerFrame)));
        int layers = Mathf.Max(1, thicknessSamples);
        float layerStep = layers == 1 ? 0f : planeThicknessMm / (layers - 1);
        int touched = 0;

        for (int y = 0; y < height; y += stride)
        for (int x = 0; x < width; x += stride)
        {
            byte sample = pixels[x + y * width];
            Vector3 pixelProbeMm = imageToProbeMm.MultiplyPoint3x4(new Vector3(x, y, 0f));
            for (int layer = 0; layer < layers; layer++)
            {
                float offsetMm = layers == 1 ? 0f : layer * layerStep - planeThicknessMm * 0.5f;
                Vector3 probeMm = pixelProbeMm + normalMm * offsetMm;
                Vector3 world = probeToWorld.MultiplyPoint3x4(probeMm * spacingMm);
                Vector3 local = volumeWorldToLocal.MultiplyPoint3x4(world);
                if (Mathf.Abs(local.x) > 0.5f || Mathf.Abs(local.y) > 0.5f || Mathf.Abs(local.z) > 0.5f)
                    continue;
                int vx = Mathf.Clamp(Mathf.FloorToInt((local.x + 0.5f) * resolution), 0, resolution - 1);
                int vy = Mathf.Clamp(Mathf.FloorToInt((local.y + 0.5f) * resolution), 0, resolution - 1);
                int vz = Mathf.Clamp(Mathf.FloorToInt((local.z + 0.5f) * resolution), 0, resolution - 1);
                int index = vx + resolution * (vy + resolution * vz);
                int oldWeight = weights[index];
                int nextWeight = Mathf.Min(255, oldWeight + 1);
                intensity[index] = (byte)((intensity[index] * oldWeight + sample + nextWeight / 2) / nextWeight);
                if (oldWeight == 0) observedVoxels++;
                weights[index] = (byte)nextWeight;
                touched++;
            }
        }

        samplesIntegrated += touched;
        observedFraction = observedVoxels / (float)Mathf.Max(intensity.Length, 1);
    }

    /// <summary>Creates a point-filtered R8 texture for either accumulated intensity or coverage.</summary>
    Texture3D CreateTexture(string textureName)
    {
        return new Texture3D(resolution, resolution, resolution, TextureFormat.R8, false)
        {
            name = textureName,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear
        };
    }

    /// <summary>Uploads the CPU accumulation buffers to the GPU textures used by the preview.</summary>
    void UploadTextures()
    {
        IntensityTexture.SetPixelData(intensity, 0);
        CoverageTexture.SetPixelData(weights, 0);
        IntensityTexture.Apply(false, false);
        CoverageTexture.Apply(false, false);
        if (reconstructionMaterial != null)
        {
            reconstructionMaterial.SetTexture("_VolumeTex", IntensityTexture);
            reconstructionMaterial.SetTexture("_CoverageTex", CoverageTexture);
        }
    }

    /// <summary>Builds a transparent cube that ray-marches the accumulated US volume.</summary>
    void BuildRenderer()
    {
        reconstructionObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
        reconstructionObject.name = "USReconstructionVolume";
        reconstructionObject.transform.SetParent(transform, false);
        Collider collider = reconstructionObject.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        reconstructionMaterial = new Material(Shader.Find("Medical/UltrasoundVolumeRaymarch"));
        reconstructionMaterial.SetTexture("_VolumeTex", IntensityTexture);
        reconstructionMaterial.SetTexture("_CoverageTex", CoverageTexture);
        reconstructionMaterial.SetFloat("_Opacity", opacity);
        reconstructionMaterial.SetFloat("_SampleCount", sampleCount);
        reconstructionObject.GetComponent<MeshRenderer>().sharedMaterial = reconstructionMaterial;
    }

    /// <summary>Clears the accumulated US volume without changing its calibration or renderer.</summary>
    public void ResetReconstruction()
    {
        if (intensity == null) return;
        System.Array.Clear(intensity, 0, intensity.Length);
        System.Array.Clear(weights, 0, weights.Length);
        framesIntegrated = 0;
        samplesIntegrated = 0;
        observedVoxels = 0;
        observedFraction = 0f;
        lastFrameVersion = -1;
        status = "RESET";
        UploadTextures();
    }

    /// <summary>Releases textures, material state, and the generated reconstruction object.</summary>
    void OnDestroy()
    {
        if (IntensityTexture != null) Destroy(IntensityTexture);
        if (CoverageTexture != null) Destroy(CoverageTexture);
        if (reconstructionMaterial != null) Destroy(reconstructionMaterial);
        if (reconstructionObject != null) Destroy(reconstructionObject);
    }
}
