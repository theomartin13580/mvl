using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Replaces the "Backgrounds" object of the currently open map with a copy of another map's "Backgrounds".
/// </summary>
public class CopyBackgroundWindow : EditorWindow {

    private const string BackgroundsName = "Backgrounds";

    private string[] scenePaths;
    private string[] sceneNames;
    private int selected;

    [MenuItem("Tools/MvLO/Copy Background From Another Map")]
    public static void Open() {
        GetWindow<CopyBackgroundWindow>("Copy Background");
    }

    public void OnEnable() {
        scenePaths = AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Scenes/Levels" })
            .Select(AssetDatabase.GUIDToAssetPath)
            .OrderBy(p => p)
            .ToArray();
        sceneNames = scenePaths.Select(Path.GetFileNameWithoutExtension).ToArray();
        selected = System.Math.Max(0, System.Array.IndexOf(sceneNames, "DefaultCastle"));
    }

    public void OnGUI() {
        minSize = new Vector2(350, 110);
        EditorGUILayout.LabelField("Map ouverte : " + SceneManager.GetActiveScene().name);
        selected = EditorGUILayout.Popup("Copier le fond de", selected, sceneNames);
        EditorGUILayout.Space();
        if (GUILayout.Button("Remplacer le fond")) {
            CopyBackground(scenePaths[selected]);
        }
    }

    private static void CopyBackground(string sourcePath) {
        Scene target = SceneManager.GetActiveScene();
        if (target.path == sourcePath) {
            Debug.LogWarning("[CopyBackground] The source map is the map that is already open.");
            return;
        }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
            return;
        }

        Scene source = EditorSceneManager.OpenScene(sourcePath, OpenSceneMode.Additive);
        try {
            GameObject sourceBackgrounds = source.GetRootGameObjects().FirstOrDefault(go => go.name == BackgroundsName);
            if (!sourceBackgrounds) {
                Debug.LogError($"[CopyBackground] No root object named '{BackgroundsName}' in {sourcePath}.");
                return;
            }

            GameObject copy = Instantiate(sourceBackgrounds);
            copy.name = BackgroundsName;
            SceneManager.MoveGameObjectToScene(copy, target);

            GameObject old = target.GetRootGameObjects().FirstOrDefault(go => go.name == BackgroundsName && go != copy);
            if (old) {
                copy.transform.SetSiblingIndex(old.transform.GetSiblingIndex());
                DestroyImmediate(old);
            }

            EditorSceneManager.MarkSceneDirty(target);
            Debug.Log($"[CopyBackground] Background copied from {Path.GetFileNameWithoutExtension(sourcePath)} into {target.name}. Save the scene (Ctrl+S).");
        } finally {
            EditorSceneManager.CloseScene(source, true);
            SceneManager.SetActiveScene(target);
        }
    }
}
