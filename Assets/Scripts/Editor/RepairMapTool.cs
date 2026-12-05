using NSMB.Tiles;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Restores the main "Grid/Tilemap_Ground" tilemap of the open map from LevelTemplate, if it was deleted.
/// </summary>
public static class RepairMapTool {

    private const string TemplatePath = "Assets/Scenes/LevelTemplate.unity";

    [MenuItem("Tools/MvLO/Repair Open Map (Tilemap_Ground)")]
    public static void RepairOpenMap() {
        Scene target = SceneManager.GetActiveScene();

        bool hasMainTilemap = target.GetRootGameObjects()
            .Any(root => root.GetComponentsInChildren<TilemapAnimator>(true).Length > 0);
        if (hasMainTilemap) {
            Debug.Log($"[RepairMap] {target.name} already has its main tilemap (Tilemap_Ground). Nothing to repair.");
            return;
        }

        Scene template = EditorSceneManager.OpenScene(TemplatePath, OpenSceneMode.Additive);
        try {
            TilemapAnimator templateTilemap = template.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<TilemapAnimator>(true))
                .FirstOrDefault();
            if (!templateTilemap) {
                Debug.LogError("[RepairMap] Could not find Tilemap_Ground in LevelTemplate.");
                return;
            }

            // Find (or create) the Grid in the open map.
            GameObject grid = target.GetRootGameObjects().FirstOrDefault(go => go.name == "Grid");
            if (!grid) {
                GameObject templateGrid = templateTilemap.transform.parent.gameObject;
                grid = Object.Instantiate(templateGrid);
                grid.name = "Grid";
                foreach (Transform child in grid.transform.Cast<Transform>().ToList()) {
                    Object.DestroyImmediate(child.gameObject);
                }
                SceneManager.MoveGameObjectToScene(grid, target);
            }

            GameObject copy = Object.Instantiate(templateTilemap.gameObject);
            copy.name = templateTilemap.gameObject.name;
            SceneManager.MoveGameObjectToScene(copy, target);
            copy.transform.SetParent(grid.transform, false);
            copy.transform.localPosition = templateTilemap.transform.localPosition;
            copy.transform.localRotation = templateTilemap.transform.localRotation;
            copy.transform.localScale = templateTilemap.transform.localScale;

            Undo.RegisterCreatedObjectUndo(copy, "Repair Tilemap_Ground");
            EditorSceneManager.MarkSceneDirty(target);
            Selection.activeGameObject = copy;
            Debug.Log($"[RepairMap] Restored {copy.name} in {target.name}. Save the scene (Ctrl+S).");
        } finally {
            EditorSceneManager.CloseScene(template, true);
            SceneManager.SetActiveScene(target);
        }
    }
}
