using Quantum;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace NSMB.Quantum {
    public class BigStarBakeStep : IQuantumBakeStep {
        int IQuantumBakeStep.Order => -1;
        void IQuantumBakeStep.OnBake(QuantumMapData data, VersusStageData stage) {
            GameObject[] starSpawns = GameObject.FindGameObjectsWithTag("StarSpawn");
            if (starSpawns.Length <= 0) {
                // Used to throw, which aborted the rest of the bake (the stage data was then never saved:
                // tiles/blocks from an older version of the map ended up in builds). Knockout-style maps
                // don't need stars, so just warn.
                stage.BigStarSpawnpoints = new Photon.Deterministic.FPVector2[0];
                return;
            } else if (starSpawns.Length > Constants.MaxStarSpawns) {
                throw new QuantumBakeException($"The stage data has a limit of {Constants.MaxStarSpawns} star spawns! (Found {starSpawns.Length}). To change this, modify '#define MaxStarSpawns' in BigStar.qtn");
            }

            stage.BigStarSpawnpoints =
                starSpawns
                    .Select(go => go.transform.position.ToFPVector2())
                    .Take(Constants.MaxStarSpawns)
                    .ToArray();

            Debug.Log($"Baked {stage.BigStarSpawnpoints.Length} Big Star spawns");
        }
    }

    /// <summary>
    /// Copies scene positions into prototype fields (enemy Spawnpoint, Donut Block Origin).
    /// Must run in OnBeforeBake: Quantum copies the prototypes into the map asset (BakePrototypes)
    /// BEFORE OnBake, so values written in OnBake were only picked up by the *next* bake
    /// (enemies respawned where they were before the last move).
    /// </summary>
    public static class PrototypePositionSync {
        public static void Sync() {
            var enemies = GameObject.FindObjectsByType<QPrototypeEnemy>(FindObjectsSortMode.None);
            foreach (var enemy in enemies) {
                enemy.Prototype.Spawnpoint = enemy.transform.position.ToFPVector2();
                EditorUtility.SetDirty(enemy);
            }
            if (enemies.Length > 0) {
                Debug.Log($"Baked {enemies.Length} enemy spawnpoints.");
            }

            var donutBlocks = GameObject.FindObjectsByType<QPrototypeDonutBlock>(FindObjectsSortMode.None);
            foreach (var donutBlock in donutBlocks) {
                donutBlock.Prototype.Origin = donutBlock.transform.position.ToFPVector2();
                EditorUtility.SetDirty(donutBlock);
            }
            if (donutBlocks.Length > 0) {
                Debug.Log($"Baked {donutBlocks.Length} Donut Blocks.");
            }
        }
    }
}
