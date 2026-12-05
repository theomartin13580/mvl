using Photon.Deterministic;
using Quantum;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace NSMB.Tiles {
    /// <summary>
    /// A RuleTile that can match with both itself, and other defined "sibling" tiles.
    /// Credit: https://github.com/Unity-Technologies/2d-extras/issues/67#issuecomment-616013310
    /// </summary>
    [CreateAssetMenu(fileName = "New Sibling Rule Tile", menuName = "Sibling RuleTile", order = 0)]
    [ExecuteInEditMode]
    public class SiblingRuleTile : RuleTile<SiblingRuleTile.Neighbor> {

        public class Neighbor : TilingRuleOutput.Neighbor {
            public const int Self = 3;
            public const int NotSelf = 4;
        }

        //---Static Variables
        // Wrapping bounds (in tile coordinates), refreshed regularly so they never go stale
        // (e.g. after the map is resized in the editor, or after switching maps).
        private static int boundsCacheKey = int.MinValue;
        private static bool boundsWrap;
        private static int boundsXMin, boundsWidth;

        //---Serialized Variables
        [SerializeField] public List<TileBase> siblings;

        public override bool RuleMatch(int neighbor, TileBase other) {
            return neighbor switch {
                TilingRuleOutput.Neighbor.This => siblings.Contains(other) || other == this,
                TilingRuleOutput.Neighbor.NotThis => !siblings.Contains(other) && other != this,
                Neighbor.Self => other == this,
                Neighbor.NotSelf => other != this,
                _ => base.RuleMatch(neighbor, other),
            };
        }

        public override Vector3Int GetOffsetPosition(Vector3Int position, Vector3Int offset) {
            return Wrap(position + offset);
        }

        public override Vector3Int GetOffsetPositionReverse(Vector3Int position, Vector3Int offset) {
            return Wrap(position - offset);
        }

        private static Vector3Int Wrap(Vector3Int tile) {
            RefreshWrapBounds();
            if (!boundsWrap || boundsWidth <= 0) {
                return tile;
            }

            if (tile.x < boundsXMin) {
                tile.x += boundsWidth;
            } else if (tile.x >= boundsXMin + boundsWidth) {
                tile.x -= boundsWidth;
            }
            return tile;
        }

        private static void RefreshWrapBounds() {
            // Play mode: refresh once per frame. Edit mode: refresh every 0.1s (frameCount doesn't advance reliably).
            int key = Application.isPlaying ? Time.frameCount : (int) (Time.realtimeSinceStartup * 10);
            if (key == boundsCacheKey) {
                return;
            }
            boundsCacheKey = key;
            boundsWrap = false;

            QuantumMapData mapData = FindFirstObjectByType<QuantumMapData>(FindObjectsInactive.Include);
            Map map = mapData ? mapData.GetAsset(false) : null;
            if (!map || !QuantumUnityDB.TryGetGlobalAsset(map.UserAsset, out VersusStageData stage) || !stage.IsWrappingLevel) {
                return;
            }

            if (Application.isPlaying) {
                // In game: use the baked bounds, which the simulation (collisions) also uses.
                boundsXMin = stage.TileOrigin.X;
                boundsWidth = stage.TileDimensions.X;
            } else {
                // In the editor: use the live tilemap bounds, so edits outside the last-baked area look right immediately.
                TilemapAnimator animator = FindFirstObjectByType<TilemapAnimator>(FindObjectsInactive.Include);
                if (!animator || !animator.TryGetComponent(out Tilemap tilemap)) {
                    return;
                }
                BoundsInt cellBounds = tilemap.cellBounds;
                boundsXMin = cellBounds.xMin;
                boundsWidth = cellBounds.size.x;
            }
            boundsWrap = true;
        }
    }
}
