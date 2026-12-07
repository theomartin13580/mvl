using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Batch helper: fits the liquids of the custom maps, re-bakes every enabled map, then builds the Linux zip.
/// Unity.exe -batchmode -quit -projectPath . -buildTarget Linux64 -executeMethod MapFixBatch.FixMapsAndBuildLinux
/// Also available as Tools > MvLO > Fix Maps And Build Linux Zip.
/// </summary>
public static class MapFixBatch {

    private static readonly string[] LiquidMaps = {
        "Assets/Scenes/Levels/arena.unity",
        "Assets/Scenes/Levels/triple_T.unity",
    };

    [MenuItem("Tools/MvLO/Fix Maps And Build Linux Zip")]
    public static void FixMapsAndBuildLinux() {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
            return;
        }

        foreach (string path in LiquidMaps) {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            int count = FitLiquidsTool.FitLiquidsInOpenScene(false);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[MapFixBatch] {path}: {count} liquid(s) fitted.");
        }

        Quantum.Editor.QuantumEditorAutoBaker.BakeEnabledScenes_MapData();
        AssetDatabase.SaveAssets();
        Debug.Log("[MapFixBatch] All enabled maps re-baked.");

        LinuxZipBuilder.BuildLinuxZip();
    }
}
