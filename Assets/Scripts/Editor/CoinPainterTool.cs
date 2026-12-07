using NSMB.Tiles;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Scene view "coin brush": click (or click-drag) to place StageCoin prefabs on the tile grid,
/// Shift+click to remove them. Toggle with Tools > MvLO > Coin Painter.
/// </summary>
[InitializeOnLoad]
public static class CoinPainterTool {

    private const string MenuPath = "Tools/MvLO/Coin Painter (Pinceau a pieces)";
    private const string PrefKey = "MvLO.CoinPainter.Enabled";
    private const string CoinPrefabPath = "Assets/QuantumUser/Resources/EntityPrototypes/Coins/StageCoin.prefab";
    private const string CoinsParentName = "Coins";

    private static bool Enabled {
        get => EditorPrefs.GetBool(PrefKey, false);
        set => EditorPrefs.SetBool(PrefKey, value);
    }

    static CoinPainterTool() {
        SceneView.duringSceneGui += OnSceneGUI;
    }

    [MenuItem(MenuPath)]
    private static void Toggle() {
        Enabled = !Enabled;
        if (Enabled) {
            EditorPrefs.SetBool("MvLO.LiquidPainter.Enabled", false);
            // Both brushes use the left click: only one at a time.
            EditorPrefs.SetBool("MvLO.BreakablePainter.Enabled", false);
            EditorPrefs.SetBool("MvLO.DonutPainter.Enabled", false);
        }
        SceneView.RepaintAll();
    }

    [MenuItem(MenuPath, true)]
    private static bool ToggleValidate() {
        Menu.SetChecked(MenuPath, Enabled);
        return true;
    }

    private static void OnSceneGUI(SceneView sceneView) {
        if (!Enabled || Application.isPlaying) {
            return;
        }
        // Only in map scenes (they have the main tilemap).
        if (!Object.FindFirstObjectByType<TilemapAnimator>(FindObjectsInactive.Include)) {
            return;
        }

        Event e = Event.current;
        int controlId = GUIUtility.GetControlID(FocusType.Passive);
        if (e.type == EventType.Layout) {
            // Prevent normal click-selection while the brush is active.
            HandleUtility.AddDefaultControl(controlId);
        }

        Vector3 world = HandleUtility.GUIPointToWorldRay(e.mousePosition).origin;
        // Tiles are 0.5 units: snap to the center of the hovered cell (like official maps: x.25 / x.75).
        Vector3 cell = new(Mathf.Floor(world.x * 2) / 2 + 0.25f, Mathf.Floor(world.y * 2) / 2 + 0.25f, 0);

        // Preview
        Handles.color = e.shift ? new Color(1, 0.3f, 0.3f, 0.9f) : new Color(1, 0.85f, 0.1f, 0.9f);
        Handles.DrawWireDisc(cell, Vector3.forward, 0.22f);
        Handles.BeginGUI();
        GUI.Label(new Rect(10, sceneView.position.height - 76, 420, 22),
            "Pinceau a pieces : clic = poser, Maj+clic = enlever (Tools > MvLO pour desactiver)", EditorStyles.helpBox);
        Handles.EndGUI();

        if (e.alt || e.button != 0) {
            return;
        }

        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) {
            if (e.shift) {
                RemoveCoinAt(cell);
            } else {
                PlaceCoinAt(cell);
            }
            e.Use();
        }

        if (e.type == EventType.MouseMove) {
            sceneView.Repaint();
        }
    }

    private static GameObject FindCoinAt(Scene scene, Vector3 cell) {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CoinPrefabPath);
        return scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<Transform>(true))
            .Select(t => t.gameObject)
            .FirstOrDefault(go => PrefabUtility.IsAnyPrefabInstanceRoot(go)
                                  && PrefabUtility.GetCorrespondingObjectFromSource(go) == prefab
                                  && Vector2.Distance(go.transform.position, cell) < 0.2f);
    }

    private static void PlaceCoinAt(Vector3 cell) {
        Scene scene = SceneManager.GetActiveScene();
        if (FindCoinAt(scene, cell)) {
            return; // already a coin here
        }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CoinPrefabPath);
        if (!prefab) {
            Debug.LogError($"[CoinPainter] Coin prefab not found at {CoinPrefabPath}");
            return;
        }

        GameObject parent = scene.GetRootGameObjects().FirstOrDefault(go => go.name == CoinsParentName);
        if (!parent) {
            parent = new GameObject(CoinsParentName);
            Undo.RegisterCreatedObjectUndo(parent, "Create Coins parent");
        }

        GameObject coin = (GameObject) PrefabUtility.InstantiatePrefab(prefab, scene);
        Undo.RegisterCreatedObjectUndo(coin, "Place coin");
        coin.transform.SetParent(parent.transform, true);
        coin.transform.position = cell;
    }

    private static void RemoveCoinAt(Vector3 cell) {
        GameObject coin = FindCoinAt(SceneManager.GetActiveScene(), cell);
        if (coin) {
            Undo.DestroyObjectImmediate(coin);
        }
    }
}
