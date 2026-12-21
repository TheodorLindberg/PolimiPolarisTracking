#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class CreateMedicalImagingScene
{
    const string ScenePath = "Assets/Scenes/MedicalImaging.unity";

    [MenuItem("Medical Imaging/Create Desktop Viewer Scene")]
    /// <summary>Creates and saves a non-destructive desktop DICOM viewer scene.</summary>
    public static void Create()
    {
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject cameraObject = new GameObject("Main Camera", typeof(Camera));
        Camera camera = cameraObject.GetComponent<Camera>();
        cameraObject.transform.position = new Vector3(0f, 0f, -8f);
        cameraObject.transform.rotation = Quaternion.identity;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        cameraObject.tag = "MainCamera";

        GameObject registration = new GameObject("PatientRegistration");
        registration.transform.position = Vector3.zero;
        GameObject trackerObject = new GameObject("PolarisReceiver");
        PolarisReceiver receiver = trackerObject.AddComponent<PolarisReceiver>();
        GameObject probeObject = new GameObject("ProbeTool");
        probeObject.transform.SetParent(registration.transform, false);
        PolarisApply probeApply = probeObject.AddComponent<PolarisApply>();
        probeApply.polarisReceiverObject = receiver;
        probeApply.hideWhenNotVisible = false;
        GameObject usObject = new GameObject("UsImageReceiver");
        usObject.transform.SetParent(registration.transform, false);
        UsImagePlane usImage = usObject.AddComponent<UsImagePlane>();
        usImage.host = "127.0.0.1";
        usImage.port = 18944;
        usImage.probe = probeObject.transform;
        GameObject clientObject = new GameObject("DicomVolumeClient");
        clientObject.transform.SetParent(registration.transform, false);
        DicomVolumeClient client = clientObject.AddComponent<DicomVolumeClient>();
        client.loadOnStart = false;
        client.progressiveReveal = true;
        client.coverageResolution = 64;
        client.coverageUpdateInterval = 0.2f;
        client.coveragePlaneThicknessMm = 12f;
        client.enableUsReconstruction = true;
        client.usReconstructionResolution = 64;
        client.usMaxPixelsPerFrame = 16384;
        client.usPlaneThicknessMm = 3f;
        client.usThicknessSamples = 2;

        GameObject plane = GameObject.CreatePrimitive(PrimitiveType.Quad);
        plane.name = "TrackedUltrasoundSlice";
        plane.transform.SetParent(registration.transform, false);
        plane.transform.localPosition = Vector3.zero;
        DicomSliceViewer viewer = plane.AddComponent<DicomSliceViewer>();
        viewer.volumeClient = client;
        viewer.polarisReceiver = receiver;
        viewer.followTrackedProbe = false;
        viewer.axis = 2;

        Selection.activeGameObject = clientObject;
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.Refresh();
        EditorUtility.DisplayDialog("Medical Imaging", "Scene created. Assign a session ID to DicomVolumeClient, enable loadOnStart, and press Play.", "OK");
    }
}
#endif
