using Photon.Deterministic;
using Quantum;
using UnityEditor;
using UnityEngine;

namespace NSMB.Quantum {
    /// <summary>
    /// Scene view helpers for map editing:
    /// - shows the mouse world position (and tile coordinates) in the bottom-left corner,
    /// - draws a draggable "Spawn" handle that edits the map's player Spawnpoint directly.
    /// </summary>
    [InitializeOnLoad]
    public static class SpawnpointSceneHandle {

        private const float Snap = 0.25f;

        static SpawnpointSceneHandle() {
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private static void OnSceneGUI(SceneView sceneView) {
            if (Application.isPlaying) {
                return;
            }

            QuantumMapData mapData = UnityEngine.Object.FindFirstObjectByType<QuantumMapData>(FindObjectsInactive.Include);
            if (!mapData) {
                return;
            }

            // --- Mouse position readout
            Vector3 mouseWorld = HandleUtility.GUIPointToWorldRay(Event.current.mousePosition).origin;
            Handles.BeginGUI();
            GUI.Label(new Rect(10, sceneView.position.height - 50, 360, 22),
                $"Souris : X = {mouseWorld.x:0.00}   Y = {mouseWorld.y:0.00}   (case {Mathf.FloorToInt(mouseWorld.x * 2)}, {Mathf.FloorToInt(mouseWorld.y * 2)})",
                EditorStyles.helpBox);
            Handles.EndGUI();

            // --- Draggable spawnpoint handle
            Map map = mapData.GetAsset(true);
            if (!map || !QuantumUnityDB.TryGetGlobalAssetEditorInstance(map.UserAsset, out VersusStageData stage)) {
                return;
            }

            Vector3 spawn = new(stage.Spawnpoint.X.AsFloat, stage.Spawnpoint.Y.AsFloat, 0);
            float size = HandleUtility.GetHandleSize(spawn) * 0.15f;

            Handles.color = Color.cyan;
            Handles.Label(spawn + Vector3.up * size * 2.5f, "Spawn joueurs", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            Vector3 moved = Handles.FreeMoveHandle(spawn, size, Vector3.one * Snap, Handles.CircleHandleCap);
            if (EditorGUI.EndChangeCheck()) {
                Undo.RecordObject(stage, "Move Spawnpoint");
                float x = Mathf.Round(moved.x / Snap) * Snap;
                float y = Mathf.Round(moved.y / Snap) * Snap;
                stage.Spawnpoint = new FPVector2(FP.FromFloat_UNSAFE(x), FP.FromFloat_UNSAFE(y));
                EditorUtility.SetDirty(stage);
            }

            // --- Fixed camera: draw the visible area and a draggable center handle
            if (stage.LockCameraX || stage.LockCameraY) {
                FP zoom = stage.CameraZoomOut > 0 ? FPMath.Clamp(stage.CameraZoomOut, FP._0_50, 3) : FP._1;
                float halfHeight = 3.5f * zoom.AsFloat;            // camera size 7 * zoom, halved by the view
                float halfWidth = halfHeight * 16f / 9f;
                Vector3 camPos = new(stage.FixedCameraPosition.X.AsFloat, stage.FixedCameraPosition.Y.AsFloat, 0);

                Handles.color = Color.yellow;
                Vector3[] rect = {
                    camPos + new Vector3(-halfWidth, -halfHeight), camPos + new Vector3(-halfWidth, halfHeight),
                    camPos + new Vector3(halfWidth, halfHeight), camPos + new Vector3(halfWidth, -halfHeight),
                    camPos + new Vector3(-halfWidth, -halfHeight),
                };
                Handles.DrawPolyLine(rect);
                string camLabel = stage.LockCameraX && stage.LockCameraY ? "Caméra fixe"
                    : stage.LockCameraX ? "Caméra (gauche-droite bloqué, monte/descend)"
                    : "Caméra (haut-bas bloqué, suit gauche-droite)";
                Handles.Label(camPos + new Vector3(-halfWidth, halfHeight + HandleUtility.GetHandleSize(camPos) * 0.2f), camLabel, EditorStyles.boldLabel);

                EditorGUI.BeginChangeCheck();
                Vector3 camMoved = Handles.FreeMoveHandle(camPos, HandleUtility.GetHandleSize(camPos) * 0.12f, Vector3.one * Snap, Handles.RectangleHandleCap);
                if (EditorGUI.EndChangeCheck()) {
                    Undo.RecordObject(stage, "Move Fixed Camera");
                    float x = Mathf.Round(camMoved.x / Snap) * Snap;
                    float y = Mathf.Round(camMoved.y / Snap) * Snap;
                    stage.FixedCameraPosition = new FPVector2(FP.FromFloat_UNSAFE(x), FP.FromFloat_UNSAFE(y));
                    EditorUtility.SetDirty(stage);
                }
            }

            // Keep repainting so the mouse readout follows the cursor.
            if (Event.current.type == EventType.MouseMove) {
                sceneView.Repaint();
            }
        }
    }
}
