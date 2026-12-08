using JimmysUnityUtilities;
using NSMB.Tiles;
using Photon.Deterministic;
using Quantum;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using AssetObjectQuery = Quantum.AssetObjectQuery;

[assembly: QuantumMapBakeAssembly]
namespace NSMB.Quantum { 
    public class VersusStageBaker : MapDataBakerCallback {

        private static readonly StageTile.TileCollisionData Grid = new() {
            IsFullTile = true,
        };

        private static readonly FPVector2[] GridCoords = new FPVector2[] {
            new(FP._0_50, FP._0_50),
            new(FP._0_50, -FP._0_50),
            new(-FP._0_50, -FP._0_50),
            new(-FP._0_50, FP._0_50),
        };

        private QuantumMapData data;

        public override void OnBeforeBake(QuantumMapData data) {
            // Before BakePrototypes, so the map asset gets the up-to-date spawnpoints.
            PrototypePositionSync.Sync();
        }

        public override void OnBake(QuantumMapData data) {
            int changed = 0;
            foreach (var stageTile in FindAssetsByType<StageTile>()) {
                var shapes = stageTile.CollisionData.Shapes;
                if (shapes == null || shapes.Length != 1) {
                    continue;
                }

                if (shapes[0].Vertices.ContainsAll(GridCoords)) {
                    changed++;
                    stageTile.CollisionData = Grid;
                    EditorUtility.SetDirty(stageTile);
                }
            }
            if (changed != 0) {
                LogInfo($"{changed} StageTile(s) had a custom physics shape which was just a full grid. Migrated those custom shapes to 'IsFullTile' automatically. This should only appear once.");
            }

            this.data = data;
            var stage = QuantumUnityDB.GetGlobalAssetEditorInstance<VersusStageData>(data.GetAsset(true).UserAsset);
            if (!stage) {
                LogError("Scene does not have a VersusStageData instance as the Map's UserAsset", data);
                return;
            }
            
            GameObject tilemapGo = GameObject.FindFirstObjectByType<TilemapAnimator>().gameObject;
            if (!tilemapGo || !tilemapGo.TryGetComponent(out Tilemap tilemap)) {
                LogError("Could not find a main tilemap (one that has a TilemapAnimator component!)");
                return;
            }

            // --- Tilemap Settings
            tilemap.CompressBounds();
            stage.TilemapWorldPosition = tilemap.transform.position.ToFPVector2();
            if (!stage.OverrideAutomaticTilemapSettings) {
                stage.TileOrigin = new IntVector2(tilemap.cellBounds.xMin, tilemap.cellBounds.yMin);
                stage.TileDimensions = new IntVector2(tilemap.cellBounds.size.x, tilemap.cellBounds.size.y);
                LogInfo($"Automatically found stage dimensions: origin={stage.TileOrigin} size={stage.TileDimensions}");
            }

            // --- Camera Settings
            if (!stage.OverrideAutomaticCameraSettings) {
                stage.CameraMinPosition = stage.TilemapWorldPosition + ((FPVector2) stage.TileOrigin / 2);
                stage.CameraMaxPosition = stage.CameraMinPosition + ((FPVector2) stage.TileDimensions / 2);

                if (stage.IsWrappingLevel) {
                    stage.CameraMinPosition.X = -1000;
                    stage.CameraMaxPosition.X = 1000;
                }
                // Adjust so we don't see the absolute bottom of the stage.
                stage.CameraMinPosition += FPVector2.Up * FP._1_50;
                LogInfo($"Automatically found camera bounds: min={stage.CameraMinPosition} max={stage.CameraMaxPosition}");
            }

            // --- Bake Tilemap
            HashSet<AssetRef<StageTile>> uniqueTiles = new();
            BoundsInt stageBounds = new(stage.TileOrigin.X, stage.TileOrigin.Y, 0, stage.TileDimensions.X, stage.TileDimensions.Y, 1);
            TileBase[] stageTiles = tilemap.GetTilesBlock(stageBounds);
            stage.TileData = new StageTileInstance[stageTiles.Length];
            for (int i = 0; i < stageTiles.Length; i++) {
                Matrix4x4 mat = tilemap.GetTransformMatrix(
                    new Vector3Int(
                        i % stage.TileDimensions.X + stage.TileOrigin.X,
                        i / stage.TileDimensions.X + stage.TileOrigin.Y
                ));
                stage.TileData[i] = GetStageTileInstance(stageTiles[i], mat);
                uniqueTiles.Add(stage.TileData[i].Tile);
            }
            LogInfo($"Baked level data with {uniqueTiles.Count} unique tiles");

            // --- Bake Entities
            var bakingSteps = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(asm => asm.GetTypes())
                .Where(t => typeof(IQuantumBakeStep).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
                .Select(t => (IQuantumBakeStep) Activator.CreateInstance(t))
                .OrderBy(bs => bs.Order);

            foreach (var step in bakingSteps) {
                step.OnBake(data, stage);                
            }

            EditorUtility.SetDirty(stage);
        }

        private StageTileInstance GetStageTileInstance(TileBase tile, Matrix4x4 mat) {
            StageTileFlags flags = default;
            if (mat.lossyScale.x < 0) {
                flags |= StageTileFlags.MirrorX;
            }
            if (mat.lossyScale.y < 0) {
                flags |= StageTileFlags.MirrorY;
            }
            return new StageTileInstance {
                Tile = GetStageTile(tile),
                Rotation = (ushort) ((Mathf.Repeat(mat.rotation.eulerAngles.z, 360) / 360) * ushort.MaxValue),
                Flags = flags,
            };
        }

        private StageTile GetStageTile(TileBase tile) {
            if (!tile) {
                return default;
            }

            StageTile existingTile = QuantumUnityDB.Global.GetAssets(new AssetObjectQuery { Type = typeof(StageTile) })
                .Cast<StageTile>()
                .FirstOrDefault(st => st.Tile == tile);

            if (existingTile) {
                return existingTile;
            }

            // Creating StageTiles during a bake isn't supported (upstream CreateStageTile is unfinished and threw,
            // which aborted the bake halfway and left the rest of the map without collisions).
            // Skip the tile instead and tell the user how to fix it.
            Debug.LogError($"[VersusStageBaker] The tile \"{tile.name}\" has no StageTile, so it was baked as empty (invisible, no collision). " +
                "Use 'Tools > MvLO > Create Missing StageTiles For Open Map', then save the scene again.", tile);
            return default;
        }

        [MenuItem("Tools/MvLO/Create Missing StageTiles For Open Map")]
        public static void CreateMissingStageTilesForOpenMap() {
            TilemapAnimator animator = GameObject.FindFirstObjectByType<TilemapAnimator>(FindObjectsInactive.Include);
            if (!animator || !animator.TryGetComponent(out Tilemap tilemap)) {
                Debug.LogWarning("[VersusStageBaker] Open a map scene first (no main tilemap with a TilemapAnimator found).");
                return;
            }

            tilemap.CompressBounds();
            CreateMissingStageTiles(new HashSet<TileBase>(tilemap.GetTilesBlock(tilemap.cellBounds).Where(t => t)));
        }

        /// <summary>
        /// Every tile of the project (Resources/Tilemaps) that has no StageTile gets one, with the collision of its
        /// collider type (e.g. the blue / yellow / red pipe tiles, which had none: no collision once baked).
        /// </summary>
        [MenuItem("Tools/MvLO/Create Missing StageTiles For All Tiles (collisions)")]
        public static void CreateMissingStageTilesForAllTiles() {
            var allTiles = new HashSet<TileBase>(AssetDatabase.FindAssets("t:TileBase", new[] { "Assets/Resources/Tilemaps" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct()
                .Select(AssetDatabase.LoadMainAssetAtPath)
                .OfType<TileBase>());
            CreateMissingStageTiles(allTiles);
        }

        private static void CreateMissingStageTiles(HashSet<TileBase> usedTiles) {
            var existing = new HashSet<TileBase>(AssetDatabase.FindAssets($"t:{typeof(StageTile).Name}")
                .Select(AssetDatabase.GUIDToAssetPath)
                .SelectMany(AssetDatabase.LoadAllAssetsAtPath)
                .OfType<StageTile>()
                .Where(st => st.Tile)
                .Select(st => st.Tile));

            int created = 0, failed = 0;
            foreach (TileBase tile in usedTiles) {
                if (existing.Contains(tile)) {
                    continue;
                }

                StageTile.TileCollisionData collision;
                switch (tile) {
                case Tile t:
                    collision = GetTileCollisionData(t.colliderType, t.sprite);
                    break;
                case AnimatedTile at:
                    collision = GetTileCollisionData(at.m_TileColliderType, at.m_AnimatedSprites[0]);
                    break;
                case RuleTile rt when rt.m_DefaultColliderType != Tile.ColliderType.Sprite
                                   && rt.m_TilingRules.All(tr => tr.m_ColliderType == rt.m_DefaultColliderType):
                    collision = GetTileCollisionData(rt.m_DefaultColliderType, rt.m_DefaultSprite);
                    break;
                default:
                    Debug.LogError($"[VersusStageBaker] Can't automatically create a StageTile for \"{tile.name}\" ({tile.GetType().Name}). Select it and use 'Create StageTile' in the Inspector.", tile);
                    failed++;
                    continue;
                }

                StageTile newTile = ScriptableObject.CreateInstance<StageTile>();
                newTile.Tile = tile;
                newTile.name = tile.name + "StageTile";
                newTile.CollisionData = collision;
                AssetDatabase.AddObjectToAsset(newTile, AssetDatabase.GetAssetPath(tile));
                created++;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[VersusStageBaker] Created {created} missing StageTile(s)" + (failed > 0 ? $", {failed} failed (see errors)." : ".") + " Save the scene (Ctrl+S) to re-bake the map.");
        }

        public StageTile CreateStageTile(TileBase tile) {
            StageTile newTile = ScriptableObject.CreateInstance<StageTile>();
            newTile.Tile = tile;
            newTile.name = tile.name + "StageTile";

            switch (tile) {
            case Tile t: {
                newTile.CollisionData = GetTileCollisionData(t.colliderType, t.sprite);
                break;
            }
            case AnimatedTile at: {
                newTile.CollisionData = GetTileCollisionData(at.m_TileColliderType, at.m_AnimatedSprites[0]);
                break;
            }
            case RuleTile rt: {
                if (rt.m_DefaultColliderType == Tile.ColliderType.Sprite ||
                    rt.m_TilingRules.Any(tr => tr.m_ColliderType == Tile.ColliderType.Sprite)) {
                    // Does not support sprite collision
                    LogError("RuleTile \"Sprite\" collider mode is not supported!", rt);
                    throw new ArgumentException();
                }

                if (rt.m_TilingRules.Any(tr => tr.m_ColliderType != rt.m_DefaultColliderType)) {
                    // All tiles must have same collision type (the default set)
                    LogError("All RuleTile rules must have the same collision type as the default!", rt);
                    throw new ArgumentException();
                }

                newTile.CollisionData = GetTileCollisionData(rt.m_DefaultColliderType, rt.m_DefaultSprite);
                break;
            }
            default:
                LogError($"Tile {tile} is not currently supported!", tile);
                throw new ArgumentException();
            }

            /*
            string existingTilePath = AssetDatabase.GetAssetPath(tile);
            AssetDatabase.AddObjectToAsset(newTile, existingTilePath);
            AssetDatabase.SaveAssets();
            (var guid, var fileId) = AssetDatabaseUtils.GetGUIDAndLocalFileIdentifierOrThrow(newTile);
            newTile.Guid = QuantumUnityDBUtilities.CreateDeterministicAssetGuid(new GUID(guid), fileId);
            Debug.Log(newTile.Guid);
            QuantumUnityDB.Global.AddAsset(newTile);
            */
            throw new Exception("this shit's fucked, man");
            return newTile;
        }

        internal static StageTile.TileCollisionData GetTileCollisionData(Tile.ColliderType collider, Sprite sprite) {
            switch (collider) {
            case Tile.ColliderType.Grid:
                // Single full-tile square.
                return Grid;
            case Tile.ColliderType.Sprite:
                // Get from sprite
                StageTile.TileCollisionData data = new() {
                    Shapes = new StageTile.TileCollisionData.TileShape[sprite.GetPhysicsShapeCount()]
                };
                for (int i = 0; i < data.Shapes.Length; i++) {
                    List<Vector2> vertices = new();
                    sprite.GetPhysicsShape(i, vertices);
                    data.Shapes[i].Vertices = vertices
                        .Select(v2 => v2.ToFPVector2())
                        .ToArray();
                    FPVector2.MakeCounterClockWise(data.Shapes[i].Vertices);
                }
                return data;
            default:
            case Tile.ColliderType.None:
                // No shapes.
                return default;
            }
        }

        //---Helpers
        private void LogInfo(string message) {
            Debug.Log($"[VersusStageBaker] {message}");
        }

        private void LogError(string message, UnityEngine.Object focus = null) {
            Debug.LogWarning($"[VersusStageBaker] Unable to bake scene \"{data.GetAsset(true).ScenePath}\": {message}", focus);
        }

        // https://discussions.unity.com/t/getting-all-assets-of-the-specified-type/75031/5
        private static IEnumerable<T> FindAssetsByType<T>() where T : UnityEngine.Object {
            var guids = AssetDatabase.FindAssets($"t:{typeof(T)}");
            foreach (var t in guids) {
                var assetPath = AssetDatabase.GUIDToAssetPath(t);
                var asset = AssetDatabase.LoadAssetAtPath<T>(assetPath);
                if (asset != null) {
                    yield return asset;
                }
            }
        }

        private class TileBaseSorter : IComparer<TileBase> {
            public int Compare(TileBase x, TileBase y) {
                if (!x) {
                    return -1;
                }

                if (!y) {
                    return 1;
                }

                return x.name.CompareTo(y.name);
            }
        }
    }
}
