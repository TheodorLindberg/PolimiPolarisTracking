using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SetupPolarisScene
{
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string ProbeModelPath = "Assets/US.fbx";

    public static void Configure()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var originTool = GameObject.Find("OriginTool");
        var probeTool = GameObject.Find("ProbeTool");

        if (originTool == null || probeTool == null)
            throw new System.InvalidOperationException("OriginTool or ProbeTool is missing from SampleScene.");

        ConfigureTool(originTool, PolarisReceiver.Tool.Origin);
        ConfigureTool(probeTool, PolarisReceiver.Tool.Probe);

        if (probeTool.transform.Find("US") == null)
        {
            var probeAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ProbeModelPath);
            if (probeAsset == null)
                throw new System.InvalidOperationException($"Probe model is missing at {ProbeModelPath}.");

            var probeModel = (GameObject)PrefabUtility.InstantiatePrefab(probeAsset, scene);
            probeModel.name = "US";
            probeModel.transform.SetParent(probeTool.transform, false);
            probeModel.transform.localPosition = Vector3.zero;
            probeModel.transform.localRotation = Quaternion.identity;
            probeModel.transform.localScale = Vector3.one;
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Debug.Log("Configured OriginTool, ProbeTool, and the US probe model.");
    }

    private static void ConfigureTool(GameObject toolObject, PolarisReceiver.Tool tool)
    {
        var apply = toolObject.GetComponent<PolarisApply>();
        if (apply == null)
            throw new System.InvalidOperationException($"{toolObject.name} has no PolarisApply component.");

        apply.toolToApply = tool;
        apply.applyPosition = true;
        apply.hideWhenNotVisible = true;
        apply.showDebug = true;
        EditorUtility.SetDirty(apply);
    }
}
