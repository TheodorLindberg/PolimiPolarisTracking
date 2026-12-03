// Changes made in Play mode are thrown away when Play stops. Calibration scripts call
// these methods to have their result written back to the scene object afterwards
// (in the editor only; it does nothing in a build). Save the scene to keep it.
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

public static class PolarisPlayModeSave
{
    // Keep this Transform's local position/rotation when Play stops.
    public static void SaveTransform(Transform t)
    {
#if UNITY_EDITOR
        if (!Application.isPlaying || t == null) return;
        var p = t.localPosition;
        var q = t.localRotation;
        Add("T", t, string.Join("|", S(p.x), S(p.y), S(p.z), S(q.x), S(q.y), S(q.z), S(q.w)));
#endif
    }

    // Set this placer to Fixed mode when Play stops.
    public static void SavePlacerFixed(PolarisCameraPlacer placer)
    {
#if UNITY_EDITOR
        if (!Application.isPlaying || placer == null) return;
        Add("F", placer.transform, "");
#endif
    }

#if UNITY_EDITOR
    const string Key = "PolarisPlayModeSave.Entries";
    const char EntrySep = '\n';

    static string S(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    static void Add(string kind, Transform t, string data)
    {
        string entry = string.Join("|", kind, t.gameObject.scene.path, HierarchyPath(t), data);
        string all = SessionState.GetString(Key, "");
        SessionState.SetString(Key, all.Length == 0 ? entry : all + EntrySep + entry);
    }

    [InitializeOnLoadMethod]
    static void Init() => EditorApplication.playModeStateChanged += OnPlayModeChanged;

    static void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change != PlayModeStateChange.EnteredEditMode) return;
        string all = SessionState.GetString(Key, "");
        SessionState.EraseString(Key);
        if (all.Length == 0) return;

        foreach (string entry in all.Split(EntrySep))
        {
            string[] f = entry.Split('|');
            if (f.Length < 3) continue;
            var scene = EditorSceneManager.GetSceneByPath(f[1]);
            if (!scene.IsValid() || !scene.isLoaded) continue;
            Transform t = FindByPath(scene, f[2]);
            if (t == null)
            {
                Debug.LogWarning($"Polaris: could not find {f[2]} to save the calibration.");
                continue;
            }

            if (f[0] == "T" && f.Length == 10)
            {
                Undo.RecordObject(t, "Polaris calibration");
                t.localPosition = new Vector3(F(f[3]), F(f[4]), F(f[5]));
                t.localRotation = new Quaternion(F(f[6]), F(f[7]), F(f[8]), F(f[9]));
                Debug.Log($"Polaris: calibration written to {f[2]}. Save the scene to keep it.");
            }
            else if (f[0] == "F")
            {
                var placer = t.GetComponent<PolarisCameraPlacer>();
                if (placer == null) continue;
                Undo.RecordObject(placer, "Polaris calibration");
                placer.mode = PolarisCameraPlacer.Mode.Fixed;
            }
            EditorSceneManager.MarkSceneDirty(scene);
        }
    }

    static string HierarchyPath(Transform t) =>
        t.parent == null ? t.name : HierarchyPath(t.parent) + "/" + t.name;

    static Transform FindByPath(UnityEngine.SceneManagement.Scene scene, string path)
    {
        string[] parts = path.Split('/');
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name != parts[0]) continue;
            Transform t = root.transform;
            for (int i = 1; i < parts.Length && t != null; i++) t = t.Find(parts[i]);
            if (t != null) return t;
        }
        return null;
    }
#endif
}
