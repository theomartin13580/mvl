using NSMB.Tiles;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Scene view "donut block brush": click (or click-drag) to place DonutBlock prefabs on the tile grid,
/// Shift+click to remove them. Toggle with Tools > MvLO > Donut Block Painter.
/// The donut's Origin (where it comes back after falling) is synced with its position when the map is baked.
/// </summary>
[InitializeOnLoad]
public static class DonutPainterTool {

    private const string MenuPath = "Tools/MvLO/Donut Block Painter (Pinceau a blocs donut)";
    public const string PrefKey = "MvLO.DonutPainter.Enabled";
    private const string DonutPrefabPath = "Assets/QuantumUser/Resources/EntityPrototypes/World/DonutBlock.prefab";
    private const string DonutsParentName = "DonutBlocks";

    private static bool Enabled {
        get => EditorPrefs.GetBool(PrefKey, false);
        set => EditorPrefs.SetBool(PrefKey, value);
    }

    static DonutPainterTool() {
        SceneView.duringSceneGui += OnSceneGUI;
    }

    [MenuItem(MenuPath)]
    private static void Toggle() {
        Enabled = !Enabled;
        if (Enabled) {
            EditorPrefs.SetBool("MvLO.LiquidPainter.Enabled", false);
            // All brushes use the left click: only one at a time.
            EditorPrefs.SetBool("MvLO.CoinPainter.Enabled", false);
            EditorPrefs.SetBool("MvLO.BreakablePainter.Enabled", false);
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
        // Tiles are 0.5 units: snap to the center of the hovered cell.
        Vector3 cell = new(Mathf.Floor(world.x * 2) / 2 + 0.25f, Mathf.Floor(world.y * 2) / 2 + 0.25f, 0);

        // Preview: the tile the donut will occupy
        Color color = e.shift ? new Color(1, 0.3f, 0.3f, 0.9f) : new Color(1f, 0.55f, 0.2f, 0.9f);
        Handles.DrawSolidRectangleWithOutline(new Rect(cell.x - 0.25f, cell.y - 0.25f, 0.5f, 0.5f), new Color(color.r, color.g, color.b, 0.2f), color);
        Handles.BeginGUI();
        GUI.Label(new Rect(10, sceneView.position.height - 76, 460, 22),
            "Pinceau a blocs donut : clic = poser, Maj+clic = enlever (Tools > MvLO pour desactiver)", EditorStyles.helpBox);
        Handles.EndGUI();

        if (e.alt || e.button != 0) {
            return;
        }

        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) {
            if (e.shift) {
                RemoveDonutAt(cell);
            } else {
                PlaceDonutAt(cell);
            }
            e.Use();
        }

        if (e.type == EventType.MouseMove) {
            sceneView.Repaint();
        }
    }

    private static GameObject FindDonutAt(Scene scene, Vector3 cell) {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(DonutPrefabPath);
        return scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<Transform>(true))
            .Select(t => t.gameObject)
            .FirstOrDefault(go => PrefabUtility.IsAnyPrefabInstanceRoot(go)
                                  && PrefabUtility.GetCorrespondingObjectFromSource(go) == prefab
                                  && Vector2.Distance(go.transform.position, cell) < 0.2f);
    }

    private static void PlaceDonutAt(Vector3 cell) {
        Scene scene = SceneManager.GetActiveScene();
        if (FindDonutAt(scene, cell)) {
            return; // already a donut here
        }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(DonutPrefabPath);
        if (!prefab) {
            Debug.LogError($"[DonutPainter] Donut block prefab not found at {DonutPrefabPath}");
            return;
        }

        GameObject parent = scene.GetRootGameObjects().FirstOrDefault(go => go.name == DonutsParentName);
        if (!parent) {
            parent = new GameObject(DonutsParentName);
            Undo.RegisterCreatedObjectUndo(parent, "Create DonutBlocks parent");
        }

        GameObject donut = (GameObject) PrefabUtility.InstantiatePrefab(prefab, scene);
        Undo.RegisterCreatedObjectUndo(donut, "Place donut block");
        donut.transform.SetParent(parent.transform, true);
        donut.transform.position = cell;
    }

    private static void RemoveDonutAt(Vector3 cell) {
        GameObject donut = FindDonutAt(SceneManager.GetActiveScene(), cell);
        if (donut) {
            Undo.DestroyObjectImmediate(donut);
        }
    }
}
