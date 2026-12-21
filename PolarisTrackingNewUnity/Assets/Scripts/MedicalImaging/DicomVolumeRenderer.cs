using UnityEngine;

/// <summary>Ray-marches the complete downloaded Texture3D inside a transparent cube.</summary>
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class DicomVolumeRenderer : MonoBehaviour
{
    public DicomVolumeClient volumeClient;
    public Shader volumeShader;
    [Range(0f, 1f)] public float opacity = 0.04f;
    [Range(16, 256)] public int sampleCount = 128;
    public bool useSourceWindow = true;
    public bool progressiveReveal;
    public float windowCenter;
    public float windowWidth = 1000f;
    public float unitsPerMm = 0.01f;

    Material material;
    MeshRenderer meshRenderer;
    Texture3D coverageTexture;
    bool initialized;

    /// <summary>Initializes the built-in cube and subscribes to the volume client.</summary>
    void Awake()
    {
        meshRenderer = GetComponent<MeshRenderer>();
        MeshFilter filter = GetComponent<MeshFilter>();
        if (filter.sharedMesh == null) filter.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        if (volumeClient != null) volumeClient.Loaded += Build;
    }

    /// <summary>Builds immediately when the client was already ready before this component was added.</summary>
    void Start()
    {
        if (volumeClient != null && volumeClient.Ready) Build();
    }

    /// <summary>Releases the material subscription without destroying the client-owned texture.</summary>
    void OnDestroy()
    {
        if (volumeClient != null) volumeClient.Loaded -= Build;
        if (material != null) Destroy(material);
    }

    /// <summary>Updates ray-marching controls and the physical volume dimensions.</summary>
    void Update()
    {
        if (!initialized) return;
        material.SetFloat("_Opacity", opacity);
        material.SetFloat("_SampleCount", sampleCount);
        material.SetFloat("_ProgressiveReveal", progressiveReveal ? 1f : 0f);
        if (coverageTexture != null) material.SetTexture("_CoverageTex", coverageTexture);
        material.SetFloat("_WindowCenter", useSourceWindow ? volumeClient.Metadata.center : windowCenter);
        material.SetFloat("_WindowWidth", useSourceWindow ? volumeClient.Metadata.width : windowWidth);
    }

    /// <summary>Assigns the shared 3D texture and scales the cube in millimetres.</summary>
    public void Build()
    {
        if (volumeClient == null || !volumeClient.Ready) return;
        DicomVolumeMetadata metadata = volumeClient.Metadata;
        material = new Material(volumeShader != null ? volumeShader : Shader.Find("Medical/VolumeRaymarch"));
        material.SetTexture("_VolumeTex", volumeClient.GetOrCreateTexture());
        material.SetFloat("_Opacity", opacity);
        material.SetFloat("_SampleCount", sampleCount);
        material.SetFloat("_ProgressiveReveal", progressiveReveal ? 1f : 0f);
        material.SetFloat("_WindowCenter", useSourceWindow ? metadata.center : windowCenter);
        material.SetFloat("_WindowWidth", useSourceWindow ? metadata.width : windowWidth);
        if (coverageTexture != null) material.SetTexture("_CoverageTex", coverageTexture);
        meshRenderer.sharedMaterial = material;
        transform.localScale = new Vector3(metadata.dimensions[0] * metadata.spacing_mm[0] * unitsPerMm,
                                            metadata.dimensions[1] * metadata.spacing_mm[1] * unitsPerMm,
                                            metadata.dimensions[2] * metadata.spacing_mm[2] * unitsPerMm);
        initialized = true;
    }

    /// <summary>Assigns the persistent scan mask used by progressive reveal mode.</summary>
    public void SetCoverageTexture(Texture3D texture)
    {
        coverageTexture = texture;
        if (material != null && coverageTexture != null) material.SetTexture("_CoverageTex", coverageTexture);
    }
}
