using NSMB.Tiles;
using Quantum;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Scene view "breakable block brush": click (or click-drag) to paint a breakable block tile
/// (any StageTile of type BreakableBrickTile, e.g. BrownBrick) on the main tilemap,
/// Shift+click to remove breakable blocks (other tiles are left untouched).
/// Toggle with Tools > MvLO > Breakable Block Painter.
/// </summary>
[InitializeOnLoad]
public static class BreakableBlockPainterTool {

    private const string MenuPath = "Tools/MvLO/Breakable Block Painter (Pinceau a blocs cassables)";
    private const string PrefKey = "MvLO.BreakablePainter.Enabled";
    private const string SelectedTilePrefKey = "MvLO.BreakablePainter.SelectedTile";
    private const string CoinPainterPrefKey = "MvLO.CoinPainter.Enabled";
    private const string DefaultTileName = "BrownBrick";

    private static List<TileBase> breakableTiles;
    private static string[] breakableTileNames;

    private static bool Enabled {
        get => EditorPrefs.GetBool(PrefKey, false);
        set => EditorPrefs.SetBool(PrefKey, value);
    }

    static BreakableBlockPainterTool() {
        SceneView.duringSceneGui += OnSceneGUI;
        // New/renamed tile assets: rebuild the list next time it's needed.
        EditorApplication.projectChanged += () => breakableTiles = null;
    }

    [MenuItem(MenuPath)]
    private static void Toggle() {
        Enabled = !Enabled;
        if (Enabled) {
            EditorPrefs.SetBool("MvLO.LiquidPainter.Enabled", false);
            // Both brushes use the left click: only one at a time.
            EditorPrefs.SetBool(CoinPainterPrefKey, false);
            EditorPrefs.SetBool("MvLO.DonutPainter.Enabled", false);
        }
        SceneView.RepaintAll();
    }

    [MenuItem(MenuPath, true)]
    private static bool ToggleValidate() {
        Menu.SetChecked(MenuPath, Enabled);
        return true;
    }

    private static void LoadBreakableTiles() {
        // Exact BreakableBrickTile only: CoinTile / PowerupTile / RouletteTile derive from it but are "?" blocks.
        breakableTiles = AssetDatabase.FindAssets($"t:{nameof(StageTile)}")
            .Select(AssetDatabase.GUIDToAssetPath)
            .Distinct()
            .SelectMany(AssetDatabase.LoadAllAssetsAtPath)
            .OfType<BreakableBrickTile>()
            .Where(st => st.GetType() == typeof(BreakableBrickTile) && st.Tile)
            .Select(st => st.Tile)
            .Distinct()
            .OrderBy(t => t.name != DefaultTileName)
            .ThenBy(t => t.name)
            .ToList();
        breakableTileNames = breakableTiles.Select(t => t.name).ToArray();
    }

    private static int SelectedIndex {
        get {
            string name = EditorPrefs.GetString(SelectedTilePrefKey, DefaultTileName);
            int index = System.Array.IndexOf(breakableTileNames, name);
            return index < 0 ? 0 : index;
        }
        set => EditorPrefs.SetString(SelectedTilePrefKey, breakableTileNames[value]);
    }

    private static void OnSceneGUI(SceneView sceneView) {
        if (!Enabled || Application.isPlaying) {
            return;
        }
        // Only in map scenes (they have the main tilemap).
        TilemapAnimator animator = Object.FindFirstObjectByType<TilemapAnimator>(FindObjectsInactive.Include);
        if (!animator || !animator.TryGetComponent(out Tilemap tilemap)) {
            return;
        }

        if (breakableTiles == null) {
            LoadBreakableTiles();
        }

        Event e = Event.current;
        int controlId = GUIUtility.GetControlID(FocusType.Passive);
        if (e.type == EventType.Layout) {
            // Prevent normal click-selection while the brush is active.
            HandleUtility.AddDefaultControl(controlId);
        }

        // --- Overlay: tile picker + help
        Rect pickerRect = new(10, sceneView.position.height - 104, 300, 22);
        Rect helpRect = new(10, sceneView.position.height - 76, 460, 22);
        Handles.BeginGUI();
        if (breakableTiles.Count == 0) {
            GUI.Label(pickerRect, "Aucun bloc cassable (BreakableBrickTile) trouve", EditorStyles.helpBox);
        } else {
            int selected = SelectedIndex;
            int newSelected = EditorGUI.Popup(pickerRect, "Bloc :", selected, breakableTileNames);
            if (newSelected != selected) {
                SelectedIndex = newSelected;
            }
        }
        GUI.Label(helpRect,
            "Pinceau a blocs cassables : clic = poser, Maj+clic = enlever (Tools > MvLO pour desactiver)", EditorStyles.helpBox);
        Handles.EndGUI();

        // Don't paint when interacting with the overlay.
        if (pickerRect.Contains(e.mousePosition) || helpRect.Contains(e.mousePosition)) {
            return;
        }

        Vector3 world = HandleUtility.GUIPointToWorldRay(e.mousePosition).origin;
        Vector3Int cell = tilemap.WorldToCell(new Vector3(world.x, world.y, tilemap.transform.position.z));

        // --- Preview
        Vector3 center = tilemap.GetCellCenterWorld(cell);
        Vector3 size = Vector3.Scale(tilemap.layoutGrid.cellSize, tilemap.transform.lossyScale);
        Handles.color = e.shift ? new Color(1, 0.3f, 0.3f, 0.9f) : new Color(0.85f, 0.45f, 0.15f, 0.9f);
        Handles.DrawWireCube(center, new Vector3(size.x * 0.95f, size.y * 0.95f, 0));

        if (e.type == EventType.MouseMove) {
            sceneView.Repaint();
        }

        if (e.alt || e.button != 0 || breakableTiles.Count == 0) {
            return;
        }

        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) {
            if (e.shift) {
                RemoveBlockAt(tilemap, cell);
            } else {
                PlaceBlockAt(tilemap, cell, breakableTiles[SelectedIndex]);
            }
            e.Use();
        }
    }

    private static void PlaceBlockAt(Tilemap tilemap, Vector3Int cell, TileBase tile) {
        if (tilemap.GetTile(cell) == tile) {
            return; // already this block here
        }
        Undo.RecordObject(tilemap, "Place breakable block");
        tilemap.SetTile(cell, tile);
    }

    private static void RemoveBlockAt(Tilemap tilemap, Vector3Int cell) {
        TileBase current = tilemap.GetTile(cell);
        if (!current || !breakableTiles.Contains(current)) {
            return; // only erase breakable blocks, never ground/pipes/etc.
        }
        Undo.RecordObject(tilemap, "Remove breakable block");
        tilemap.SetTile(cell, null);
    }
}
