using UnityEngine;

/// <summary>Displays a windowed cross-section from a downloaded DICOM Texture3D.</summary>
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class DicomSliceViewer : MonoBehaviour
{
    [Header("Source")]
    public DicomVolumeClient volumeClient;
    public Shader sliceShader;

    [Header("Slice")]
    [Range(0f, 1f)] public float slice = 0.5f;
    [Range(0, 2)] public int axis = 2;
    public bool useSourceWindow = true;
    public float windowCenter = 0f;
    public float windowWidth = 1000f;
    public float unitsPerMm = 0.01f;

    [Header("Optional Polaris pose")]
    public bool followTrackedProbe;
    public PolarisReceiver polarisReceiver;
    public PolarisReceiver.Tool probeTool = PolarisReceiver.Tool.Probe;
    public Vector3 probeOffsetMm;
    public Vector3 probeRotationEuler;

    Material material;
    MeshRenderer meshRenderer;
    Transform volumeTransform;
    bool initialized;

    /// <summary>Subscribes to the client completion event.</summary>
    void Awake()
    {
        meshRenderer = GetComponent<MeshRenderer>();
        if (volumeClient != null) volumeClient.Loaded += Build;
    }

    /// <summary>Releases event subscriptions and GPU resources.</summary>
    void OnDestroy()
    {
        if (volumeClient != null) volumeClient.Loaded -= Build;
        if (material != null) Destroy(material);
    }

    /// <summary>Updates the shader controls and optional tracked-probe pose.</summary>
    void Update()
    {
        if (!initialized) return;
        if (volumeTransform == null)
            volumeTransform = transform.parent == null ? null : transform.parent.Find("DICOMFullVolume");
        if (followTrackedProbe && polarisReceiver != null &&
            polarisReceiver.TryGetPose(probeTool, out Vector3 position, out Quaternion rotation))
        {
            transform.localPosition = position + rotation * (probeOffsetMm * unitsPerMm);
            transform.localRotation = rotation * Quaternion.Euler(probeRotationEuler);
        }
        material.SetFloat("_Slice", slice);
        material.SetFloat("_Axis", axis);
        material.SetFloat("_UseWorldPlane", followTrackedProbe ? 1f : 0f);
        if (volumeTransform != null) material.SetMatrix("_VolumeWorldToLocal", volumeTransform.worldToLocalMatrix);
        UpdatePlaneScale();
        material.SetFloat("_WindowCenter", useSourceWindow ? volumeClient.Metadata.center : windowCenter);
        material.SetFloat("_WindowWidth", useSourceWindow ? volumeClient.Metadata.width : windowWidth);
    }

    /// <summary>Creates the GPU texture and assigns the volume-slice material.</summary>
    public void Build()
    {
        if (volumeClient == null || !volumeClient.Ready) return;
        DicomVolumeMetadata metadata = volumeClient.Metadata;
        Vector3Int dimensions = new Vector3Int(metadata.dimensions[0], metadata.dimensions[1], metadata.dimensions[2]);
        volumeTransform = transform.parent == null ? null : transform.parent.Find("DICOMFullVolume");
        material = new Material(sliceShader != null ? sliceShader : Shader.Find("Medical/VolumeSlice"));
        material.SetTexture("_VolumeTex", volumeClient.GetOrCreateTexture());
        material.SetVector("_Dimensions", new Vector4(dimensions.x, dimensions.y, dimensions.z, 0f));
        material.SetFloat("_Slice", slice);
        material.SetFloat("_Axis", axis);
        material.SetFloat("_UseWorldPlane", followTrackedProbe ? 1f : 0f);
        if (volumeTransform != null) material.SetMatrix("_VolumeWorldToLocal", volumeTransform.worldToLocalMatrix);
        material.SetFloat("_WindowCenter", useSourceWindow ? metadata.center : windowCenter);
        material.SetFloat("_WindowWidth", useSourceWindow ? metadata.width : windowWidth);
        meshRenderer.sharedMaterial = material;
        UpdatePlaneScale();
        initialized = true;
    }

    /// <summary>Fits the quad to the two physical dimensions perpendicular to the slice axis.</summary>
    void UpdatePlaneScale()
    {
        if (volumeClient == null || volumeClient.Metadata == null) return;
        int horizontal = axis == 0 ? 1 : 0;
        int vertical = axis == 2 ? 1 : 2;
        DicomVolumeMetadata metadata = volumeClient.Metadata;
        transform.localScale = new Vector3(metadata.dimensions[horizontal] * metadata.spacing_mm[horizontal] * unitsPerMm,
                                            metadata.dimensions[vertical] * metadata.spacing_mm[vertical] * unitsPerMm, 1f);
    }
}
