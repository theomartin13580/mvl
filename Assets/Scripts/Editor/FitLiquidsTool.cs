using NSMB.Entities.World;
using Quantum;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Tools > MvLO > Fit Liquids To Open Map: makes every liquid (Water / Poison / Lava prefab) of the open map
/// look like in the official maps:
///  - as wide as the whole level (no gap at the edges of a wrapping level),
///  - centered on the level, aligned on the tile grid, z = -8,
///  - deep enough that its bottom is never visible (otherwise a thin strip of water floats over the sky),
///  - physics collider resized to match.
/// The surface height is kept. Save the scene afterwards (Ctrl+S) to re-bake the map.
/// </summary>
public static class FitLiquidsTool {

    private const int TilesPerColliderBox = 8;

    [MenuItem("Tools/MvLO/Fit Liquids To Open Map (Ajuster l'eau a la map)")]
    public static void FitLiquids() => FitLiquidsInOpenScene(true);

    public static int FitLiquidsInOpenScene(bool interactive) {
        QuantumMapData mapData = Object.FindFirstObjectByType<QuantumMapData>();
        VersusStageData stage = mapData ? QuantumUnityDB.GetGlobalAssetEditorInstance<VersusStageData>(mapData.GetAsset(true).UserAsset) : null;
        if (!stage) {
            if (interactive) EditorUtility.DisplayDialog("Fit Liquids", "Ouvre d'abord une scene de map (avec un MapData et sa VersusStageData).", "OK");
            return 0;
        }

        QPrototypeLiquid[] liquids = Object.FindObjectsByType<QPrototypeLiquid>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (liquids.Length == 0) {
            if (interactive) EditorUtility.DisplayDialog("Fit Liquids", "Aucun liquide (eau / poison / lave) dans cette map.", "OK");
            return 0;
        }

        float levelMinX = stage.TilemapWorldPosition.X.AsFloat + stage.TileOrigin.X * 0.5f;
        int widthTiles = stage.TileDimensions.X;
        float centerX = levelMinX + widthTiles * 0.25f;
        float levelBottom = stage.TilemapWorldPosition.Y.AsFloat + stage.TileOrigin.Y * 0.5f;
        // Lowest point the camera can show, with a margin for screenshake / zoom.
        float lowestVisible = Mathf.Min(levelBottom, stage.CameraMinPosition.Y.AsFloat) - 2f;

        foreach (QPrototypeLiquid liquid in liquids) {
            Transform t = liquid.transform;
            float oldHeightUnits = liquid.Prototype.HeightTiles.AsFloat * 0.5f;
            // Keep the surface where the map designer put it, snapped to half a tile.
            float top = Mathf.Round((t.position.y + oldHeightUnits) * 4f) / 4f;
            float bottom = Mathf.Floor(Mathf.Min(t.position.y, lowestVisible) * 2f) / 2f;
            int heightTiles = Mathf.Max(2, Mathf.RoundToInt((top - bottom) * 2f));
            bottom = top - heightTiles * 0.5f;

            ApplyLiquidSize(liquid, new Vector2(centerX, bottom), widthTiles, heightTiles);
            Debug.Log($"[FitLiquids] {liquid.name}: {widthTiles}x{heightTiles} tiles, surface at y={top}, from x={levelMinX} to {levelMinX + widthTiles * 0.5f}.", liquid);
        }

        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        if (interactive) EditorUtility.DisplayDialog("Fit Liquids", $"{liquids.Length} liquide(s) ajuste(s).\nSauvegarde la scene (Ctrl+S) pour re-baker la map.", "OK");
        return liquids.Length;
    }

    /// <summary>
    /// Places and resizes a liquid: bottomCenter = middle of its bottom edge, sizes in tiles (1 tile = 0.5 unit).
    /// Updates the Quantum prototype, the physics collider and the visuals.
    /// </summary>
    public static void ApplyLiquidSize(QPrototypeLiquid liquid, Vector2 bottomCenter, int widthTiles, int heightTiles) {
        Transform t = liquid.transform;
        Undo.RecordObject(t, "Resize liquid");
        t.position = new Vector3(bottomCenter.x, bottomCenter.y, -8);

        SerializedObject so = new(liquid);
        so.FindProperty("Prototype.WidthTiles").intValue = widthTiles;
        so.FindProperty("Prototype.HeightTiles.RawValue").longValue = heightTiles * 65536L;
        so.ApplyModifiedProperties();

        if (liquid.TryGetComponent(out QuantumEntityPrototype entityPrototype)) {
            FitCollider(entityPrototype, widthTiles, heightTiles);
        }

        if (liquid.TryGetComponent(out LiquidAnimator animator)) {
            animator.OnValidate(); // resize the sprite / mask now, so the scene view shows the result
            EditorUtility.SetDirty(animator);
        }
        EditorUtility.SetDirty(liquid);
    }

    private static void FitCollider(QuantumEntityPrototype prototype, int widthTiles, int heightTiles) {
        SerializedObject so = new(prototype);
        SerializedProperty shape = so.FindProperty("PhysicsCollider.Shape2D");
        SerializedProperty compound = shape?.FindPropertyRelative("CompoundShapes");
        if (compound == null || !compound.isArray) {
            Debug.LogWarning("[FitLiquids] Collider not found, resize it by hand.", prototype);
            return;
        }

        float widthUnits = widthTiles * 0.5f;
        int boxes = Mathf.Max(1, Mathf.CeilToInt(widthTiles / (float) TilesPerColliderBox));
        float boxWidth = widthUnits / boxes;
        long halfHeightRaw = heightTiles * 65536L / 4; // height in units = tiles / 2, half of it = tiles / 4
        long halfWidthRaw = (long) (boxWidth * 0.5f * 65536f);

        // Whole-shape bounds (used for broadphase / gizmos)
        SetRaw(shape, "BoxExtents.X", (long) (widthUnits * 0.5f * 65536f));
        SetRaw(shape, "BoxExtents.Y", halfHeightRaw);
        SetRaw(shape, "PositionOffset.X", 0);
        SetRaw(shape, "PositionOffset.Y", halfHeightRaw);

        // Template: keep the first existing box's other settings (shape type, user tag...)
        compound.arraySize = boxes;
        for (int i = 0; i < boxes; i++) {
            SerializedProperty box = compound.GetArrayElementAtIndex(i);
            SerializedProperty type = box.FindPropertyRelative("ShapeType");
            if (type != null) {
                type.intValue = 4; // Box
            }
            float offsetX = -widthUnits * 0.5f + boxWidth * (i + 0.5f);
            SetRaw(box, "BoxExtents.X", halfWidthRaw);
            SetRaw(box, "BoxExtents.Y", halfHeightRaw);
            SetRaw(box, "PositionOffset.X", (long) (offsetX * 65536f));
            SetRaw(box, "PositionOffset.Y", halfHeightRaw);
        }
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(prototype);
    }

    private static void SetRaw(SerializedProperty parent, string path, long raw) {
        SerializedProperty p = parent.FindPropertyRelative(path + ".RawValue");
        if (p != null) {
            p.longValue = raw;
        }
    }
}
