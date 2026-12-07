using NSMB.Entities.World;
using NSMB.Tiles;
using Quantum;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Scene view "liquid brush" (water / lava / poison), works like the breakable block brush:
/// click (or click-drag) = paint liquid on a tile, Shift+click = erase liquid from a tile.
/// Toggle with Tools > MvLO > Liquid Painter.
///
/// Liquids are Quantum entities shaped like rectangles, so the painted tiles of each liquid type are
/// regrouped automatically into as few rectangles as possible (one liquid object per rectangle).
/// Also creates the missing Lava prefab (Lava.prefab, variant of Water.prefab) the first time it's needed.
/// </summary>
[InitializeOnLoad]
public static class LiquidPainterTool {

    private const string MenuPath = "Tools/MvLO/Liquid Painter (Pinceau a liquides)";
    public const string PrefKey = "MvLO.LiquidPainter.Enabled";
    private const string TypePrefKey = "MvLO.LiquidPainter.Type";
    private const string LiquidsParentName = "Liquids";

    private const string Folder = "Assets/QuantumUser/Resources/EntityPrototypes/World/";
    private const string WaterPrefabPath = Folder + "Water.prefab";
    private const string PoisonPrefabPath = Folder + "Poison.prefab";
    private const string LavaPrefabPath = Folder + "Lava.prefab";
    private const string LavaMaterialPath = "Assets/Materials/2d/LavaMaterial.mat";
    private const string LavaSplashPath = "Assets/Resources/Particle/LavaSplash.prefab";

    private static readonly string[] TypeNames = { "Eau", "Lave", "Poison" };

    private static Vector2Int? lastPaintedCell;

    private static bool Enabled {
        get => EditorPrefs.GetBool(PrefKey, false);
        set => EditorPrefs.SetBool(PrefKey, value);
    }

    private static int SelectedType {
        get => Mathf.Clamp(EditorPrefs.GetInt(TypePrefKey, 0), 0, TypeNames.Length - 1);
        set => EditorPrefs.SetInt(TypePrefKey, value);
    }

    static LiquidPainterTool() {
        SceneView.duringSceneGui += OnSceneGUI;
    }

    [MenuItem(MenuPath)]
    private static void Toggle() {
        Enabled = !Enabled;
        if (Enabled) {
            // All brushes use the left click: only one at a time.
            EditorPrefs.SetBool("MvLO.CoinPainter.Enabled", false);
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

    [MenuItem("Tools/MvLO/Create Lava Prefab (Creer le prefab de lave)")]
    private static void CreateLavaPrefabMenu() {
        GameObject lava = GetOrCreateLavaPrefab();
        if (lava) {
            Selection.activeObject = lava;
            EditorGUIUtility.PingObject(lava);
        }
    }

    //---Lava prefab
    public static GameObject GetOrCreateLavaPrefab() {
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(LavaPrefabPath);
        if (existing) {
            return existing;
        }

        GameObject water = AssetDatabase.LoadAssetAtPath<GameObject>(WaterPrefabPath);
        if (!water) {
            Debug.LogError($"[LiquidPainter] {WaterPrefabPath} not found, can't create the lava prefab.");
            return null;
        }

        // Same setup as the lava of the official volcano map (CustomVolcano): Water prefab with lava material, splashes and type.
        GameObject instance = (GameObject) PrefabUtility.InstantiatePrefab(water);
        try {
            instance.name = "Lava";

            if (instance.TryGetComponent(out QPrototypeLiquid liquid)) {
                SerializedObject so = new(liquid);
                SerializedProperty type = so.FindProperty("Prototype.LiquidType.Value") ?? so.FindProperty("Prototype.LiquidType");
                type.intValue = (int) LiquidType.Lava;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            Material lavaMaterial = AssetDatabase.LoadAssetAtPath<Material>(LavaMaterialPath);
            GameObject lavaSplash = AssetDatabase.LoadAssetAtPath<GameObject>(LavaSplashPath);
            LiquidAnimator animator = instance.GetComponentInChildren<LiquidAnimator>(true);
            if (animator) {
                SerializedObject so = new(animator);
                if (lavaSplash) {
                    so.FindProperty("splashPrefab").objectReferenceValue = lavaSplash;
                    so.FindProperty("splashExitPrefab").objectReferenceValue = lavaSplash;
                    so.FindProperty("lightSplashPrefab").objectReferenceValue = lavaSplash;
                }
                if (so.FindProperty("spriteRenderer").objectReferenceValue is SpriteRenderer renderer && lavaMaterial) {
                    renderer.sharedMaterial = lavaMaterial;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, LavaPrefabPath);
            Debug.Log($"[LiquidPainter] Created {LavaPrefabPath} (variant of Water.prefab).", prefab);
            return prefab;
        } finally {
            Object.DestroyImmediate(instance);
        }
    }

    private static GameObject GetPrefab(int type) {
        return type switch {
            1 => GetOrCreateLavaPrefab(),
            2 => AssetDatabase.LoadAssetAtPath<GameObject>(PoisonPrefabPath),
            _ => AssetDatabase.LoadAssetAtPath<GameObject>(WaterPrefabPath),
        };
    }

    private static Color TypeColor(int type) {
        return type switch {
            1 => new Color(1f, 0.4f, 0.1f, 0.9f),
            2 => new Color(0.6f, 0.2f, 0.8f, 0.9f),
            _ => new Color(0.2f, 0.5f, 1f, 0.9f),
        };
    }

    //---Scene GUI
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

        // --- Overlay: liquid picker + help
        Rect pickerRect = new(10, sceneView.position.height - 104, 300, 22);
        Rect helpRect = new(10, sceneView.position.height - 76, 460, 22);
        Handles.BeginGUI();
        int newType = EditorGUI.Popup(pickerRect, "Liquide :", SelectedType, TypeNames);
        if (newType != SelectedType) {
            SelectedType = newType;
        }
        GUI.Label(helpRect,
            "Pinceau a liquides : clic = poser, Maj+clic = enlever (Tools > MvLO pour desactiver)", EditorStyles.helpBox);
        Handles.EndGUI();

        // Don't paint when interacting with the overlay.
        if (pickerRect.Contains(e.mousePosition) || helpRect.Contains(e.mousePosition)) {
            return;
        }

        // Tiles are 0.5 units.
        Vector2 world = HandleUtility.GUIPointToWorldRay(e.mousePosition).origin;
        Vector2Int cell = new(Mathf.FloorToInt(world.x * 2), Mathf.FloorToInt(world.y * 2));

        // --- Preview
        Color color = e.shift ? new Color(1, 0.3f, 0.3f, 0.9f) : TypeColor(SelectedType);
        Handles.DrawSolidRectangleWithOutline(new Rect(cell.x * 0.5f, cell.y * 0.5f, 0.5f, 0.5f), new Color(color.r, color.g, color.b, 0.25f), color);

        if (e.type == EventType.MouseMove) {
            sceneView.Repaint();
        }

        if (e.type == EventType.MouseUp) {
            lastPaintedCell = null;
        }

        if (e.alt || e.button != 0) {
            return;
        }

        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) {
            if (lastPaintedCell != cell || e.type == EventType.MouseDown) {
                lastPaintedCell = cell;
                if (e.shift) {
                    EraseCell(cell);
                } else {
                    PaintCell(cell, SelectedType);
                }
            }
            e.Use();
        }
    }

    //---Painting
    private static void PaintCell(Vector2Int cell, int type) {
        var cellsByType = CollectCells(out var liquidsByType);
        if (cellsByType[type].Contains(cell)) {
            return; // already this liquid here
        }

        // A tile holds only one liquid: painting lava over water replaces the water there.
        for (int other = 0; other < TypeNames.Length; other++) {
            if (other != type && cellsByType[other].Remove(cell)) {
                Rebuild(other, cellsByType[other], liquidsByType[other]);
            }
        }

        cellsByType[type].Add(cell);
        Rebuild(type, cellsByType[type], liquidsByType[type]);
    }

    private static void EraseCell(Vector2Int cell) {
        var cellsByType = CollectCells(out var liquidsByType);
        for (int type = 0; type < TypeNames.Length; type++) {
            if (cellsByType[type].Remove(cell)) {
                Rebuild(type, cellsByType[type], liquidsByType[type]);
            }
        }
    }

    /// <summary>
    /// The tiles currently covered by the liquids of the scene, per liquid type.
    /// </summary>
    private static HashSet<Vector2Int>[] CollectCells(out List<QPrototypeLiquid>[] liquidsByType) {
        var cells = new HashSet<Vector2Int>[TypeNames.Length];
        liquidsByType = new List<QPrototypeLiquid>[TypeNames.Length];
        for (int i = 0; i < TypeNames.Length; i++) {
            cells[i] = new();
            liquidsByType[i] = new();
        }

        Scene scene = SceneManager.GetActiveScene();
        foreach (QPrototypeLiquid liquid in Object.FindObjectsByType<QPrototypeLiquid>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)) {
            if (liquid.gameObject.scene != scene) {
                continue;
            }
            int type = Mathf.Clamp((int) liquid.Prototype.LiquidType, 0, TypeNames.Length - 1);
            liquidsByType[type].Add(liquid);

            // Liquid transform = middle of its bottom edge
            Vector3 pos = liquid.transform.position;
            int width = Mathf.Max(1, liquid.Prototype.WidthTiles);
            int height = Mathf.Max(1, Mathf.RoundToInt(liquid.Prototype.HeightTiles.AsFloat));
            int xMin = Mathf.RoundToInt(pos.x * 2 - width / 2f);
            int yMin = Mathf.RoundToInt(pos.y * 2);
            for (int x = 0; x < width; x++) {
                for (int y = 0; y < height; y++) {
                    cells[type].Add(new Vector2Int(xMin + x, yMin + y));
                }
            }
        }
        return cells;
    }

    /// <summary>
    /// Replaces the liquids of one type by rectangles covering exactly the given tiles.
    /// Rows are split in horizontal runs, then runs with the same span on consecutive rows are stacked.
    /// </summary>
    private static void Rebuild(int type, HashSet<Vector2Int> cells, List<QPrototypeLiquid> oldLiquids) {
        Undo.SetCurrentGroupName("Paint liquid");

        List<RectInt> rects = new();
        Dictionary<(int, int), int> openRects = new(); // (xMin, xMax) -> index in rects, for the previous row
        foreach (int y in cells.Select(c => c.y).Distinct().OrderBy(y => y)) {
            Dictionary<(int, int), int> nextOpen = new();
            int[] xs = cells.Where(c => c.y == y).Select(c => c.x).OrderBy(x => x).ToArray();
            int start = 0;
            for (int i = 1; i <= xs.Length; i++) {
                if (i < xs.Length && xs[i] == xs[i - 1] + 1) {
                    continue;
                }
                var span = (xs[start], xs[i - 1]);
                if (openRects.TryGetValue(span, out int index) && rects[index].yMax == y) {
                    RectInt r = rects[index];
                    r.height++;
                    rects[index] = r;
                } else {
                    index = rects.Count;
                    rects.Add(new RectInt(span.Item1, y, span.Item2 - span.Item1 + 1, 1));
                }
                nextOpen[span] = index;
                start = i;
            }
            openRects = nextOpen;
        }

        // Reuse the existing liquid objects when possible, create / delete the rest.
        GameObject prefab = null;
        int count = 0;
        foreach (RectInt rect in rects) {
            QPrototypeLiquid liquid;
            if (count < oldLiquids.Count) {
                liquid = oldLiquids[count];
            } else {
                prefab ??= GetPrefab(type);
                if (!prefab) {
                    Debug.LogError("[LiquidPainter] Liquid prefab not found.");
                    return;
                }
                liquid = CreateLiquidObject(prefab);
                if (!liquid) {
                    return;
                }
            }
            count++;

            Vector2 bottomCenter = new((rect.xMin + rect.width / 2f) * 0.5f, rect.yMin * 0.5f);
            FitLiquidsTool.ApplyLiquidSize(liquid, bottomCenter, rect.width, rect.height);
        }
        for (int i = count; i < oldLiquids.Count; i++) {
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(oldLiquids[i].gameObject);
            Undo.DestroyObjectImmediate(root ? root : oldLiquids[i].gameObject);
        }

        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
    }

    private static QPrototypeLiquid CreateLiquidObject(GameObject prefab) {
        Scene scene = SceneManager.GetActiveScene();
        GameObject parent = scene.GetRootGameObjects().FirstOrDefault(go => go.name == LiquidsParentName);
        if (!parent) {
            parent = new GameObject(LiquidsParentName);
            Undo.RegisterCreatedObjectUndo(parent, "Create Liquids parent");
        }

        GameObject go = (GameObject) PrefabUtility.InstantiatePrefab(prefab, scene);
        Undo.RegisterCreatedObjectUndo(go, "Place liquid");
        go.transform.SetParent(parent.transform, true);
        return go.GetComponent<QPrototypeLiquid>();
    }
}
