using Quantum;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

/// <summary>
/// Makes a real 48x48 menu icon (like the vanilla "stage-xxx.png" icons) for each custom map, by rendering its scene:
/// a square view of the middle of the level, ground included. Saved in Assets/Sprites/UI/Menu/maps/custom/ and assigned
/// to the map's VersusStageData.Icon. Maps keep their current icon if the render fails.
/// Tools > MvLO > Maps > Generate Custom Map Icons.
/// </summary>
public static class MapIconGenerator {

    private const string OutputFolder = "Assets/Sprites/UI/Menu/maps/custom";
    private const int IconSize = 48;
    private const int RenderSize = 384;
    // Custom maps (scene name). The vanilla ones already have hand-made icons.
    private static readonly string[] Maps = { "playground", "arena", "GOON", "MMA", "lava", "triple_T", "bomb-bomb-battlefield" };

    [MenuItem("Tools/MvLO/Maps/Generate Custom Map Icons")]
    public static void GenerateMenu() {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
            return;
        }
        string[] openScenes = Enumerable.Range(0, SceneManager.sceneCount).Select(i => SceneManager.GetSceneAt(i).path).Where(p => !string.IsNullOrEmpty(p)).ToArray();
        Generate();
        if (openScenes.Length > 0) {
            EditorSceneManager.OpenScene(openScenes[0], OpenSceneMode.Single);
            foreach (string path in openScenes.Skip(1)) {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            }
        }
    }

    public static void Generate() {
        Directory.CreateDirectory(OutputFolder);
        var maps = AssetDatabase.FindAssets("t:Map").Select(g => AssetDatabase.LoadAssetAtPath<Map>(AssetDatabase.GUIDToAssetPath(g))).Where(m => m).ToArray();

        foreach (string sceneName in Maps) {
            Map map = maps.FirstOrDefault(m => m.Scene == sceneName);
            if (!map) {
                Debug.LogWarning($"[MapIcons] No map asset for scene {sceneName}.");
                continue;
            }
            VersusStageData stage = AssetDatabase.FindAssets("t:VersusStageData")
                .Select(g => AssetDatabase.LoadAssetAtPath<VersusStageData>(AssetDatabase.GUIDToAssetPath(g)))
                .FirstOrDefault(s => s && s.Guid == map.UserAsset.Id);
            string scenePath = AssetDatabase.FindAssets(sceneName + " t:Scene").Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == sceneName);
            if (!stage || scenePath == null) {
                Debug.LogWarning($"[MapIcons] Stage data or scene missing for {sceneName}.");
                continue;
            }

            try {
                Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                Texture2D icon = RenderScene(scene);
                if (!icon) {
                    continue;
                }
                string iconPath = $"{OutputFolder}/stage-{sceneName}.png";
                File.WriteAllBytes(iconPath, icon.EncodeToPNG());
                Object.DestroyImmediate(icon);

                AssetDatabase.ImportAsset(iconPath, ImportAssetOptions.ForceUpdate);
                if (AssetImporter.GetAtPath(iconPath) is TextureImporter importer) {
                    importer.textureType = TextureImporterType.Sprite;
                    importer.spriteImportMode = SpriteImportMode.Single;
                    importer.filterMode = FilterMode.Point;
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    importer.mipmapEnabled = false;
                    importer.spritePixelsPerUnit = 16;
                    importer.SaveAndReimport();
                }
                Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(iconPath);
                if (sprite) {
                    stage.Icon = sprite;
                    EditorUtility.SetDirty(stage);
                    AssetDatabase.SaveAssetIfDirty(stage);
                    Debug.Log($"[MapIcons] {sceneName}: icon generated.");
                }
            } catch (System.Exception e) {
                Debug.LogWarning($"[MapIcons] {sceneName}: {e.Message}");
            }
        }
        AssetDatabase.SaveAssets();
    }

    private static Texture2D RenderScene(Scene scene) {
        // Level area = union of the tilemaps
        Tilemap[] tilemaps = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Tilemap>(true)).ToArray();
        Bounds? levelBounds = null;
        foreach (Tilemap tilemap in tilemaps) {
            tilemap.CompressBounds();
            if (tilemap.cellBounds.size.x <= 0 || tilemap.cellBounds.size.y <= 0) {
                continue;
            }
            Bounds b = tilemap.localBounds;
            b = new Bounds(tilemap.transform.TransformPoint(b.center), Vector3.Scale(b.size, tilemap.transform.lossyScale));
            if (levelBounds is Bounds lb) {
                lb.Encapsulate(b);
                levelBounds = lb;
            } else {
                levelBounds = b;
            }
        }
        if (levelBounds is not Bounds bounds) {
            Debug.LogWarning($"[MapIcons] {scene.name}: no tilemap.");
            return null;
        }

        // Square view: as tall as the level (at most 14 units), centered horizontally, from the bottom
        float size = Mathf.Clamp(Mathf.Min(bounds.size.x, bounds.size.y), 6f, 14f);
        Vector3 center = new(bounds.center.x, bounds.min.y + size * 0.5f, -50f);

        Camera sceneCamera = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Camera>(true)).FirstOrDefault();
        GameObject cameraObject = new("MapIconCamera");
        SceneManager.MoveGameObjectToScene(cameraObject, scene);
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.orthographic = true;
        camera.orthographicSize = size * 0.5f;
        camera.aspect = 1f;
        camera.transform.position = center;
        camera.nearClipPlane = 0.01f;
        camera.farClipPlane = 1000f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = sceneCamera ? sceneCamera.backgroundColor : new Color(0.4f, 0.65f, 1f);
        camera.cullingMask = sceneCamera ? sceneCamera.cullingMask : ~0;

        RenderTexture rt = RenderTexture.GetTemporary(RenderSize, RenderSize, 24, RenderTextureFormat.ARGB32);
        camera.targetTexture = rt;
        camera.Render();

        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = rt;
        Texture2D big = new(RenderSize, RenderSize, TextureFormat.RGBA32, false);
        big.ReadPixels(new Rect(0, 0, RenderSize, RenderSize), 0, 0);
        big.Apply();
        RenderTexture.active = previous;
        camera.targetTexture = null;
        RenderTexture.ReleaseTemporary(rt);
        Object.DestroyImmediate(cameraObject);

        // Downscale (average of each block), then a 1 px dark border like the vanilla icons
        Texture2D icon = new(IconSize, IconSize, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        int block = RenderSize / IconSize;
        Color[] source = big.GetPixels();
        for (int y = 0; y < IconSize; y++) {
            for (int x = 0; x < IconSize; x++) {
                Color sum = Color.clear;
                for (int by = 0; by < block; by++) {
                    for (int bx = 0; bx < block; bx++) {
                        sum += source[(y * block + by) * RenderSize + x * block + bx];
                    }
                }
                Color c = sum / (block * block);
                c.a = 1f;
                if (x == 0 || y == 0 || x == IconSize - 1 || y == IconSize - 1) {
                    c = new Color(0.08f, 0.08f, 0.12f, 1f);
                }
                icon.SetPixel(x, y, c);
            }
        }
        icon.Apply();
        Object.DestroyImmediate(big);
        return icon;
    }
}
