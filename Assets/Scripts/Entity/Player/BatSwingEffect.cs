using Quantum;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Triple T: the baseball bat a player holds in their hand.
    /// - Idle: the bat rests on the shoulder, attached to the wrist bone of the 3D model.
    /// - Swing (driven by the simulation's BatSwinger.SwingFrames, so it follows rollbacks):
    ///   wind-up, fast swing with a motion trail, follow-through, then back to rest.
    ///   The arm bone is rotated too, so the character really swings it.
    /// The bat is a low-poly 3D model generated at runtime (flat shaded, 8 sides), no art asset needed.
    /// </summary>
    public unsafe class BatSwingEffect : MonoBehaviour {

        //---Swing keyframes (bat angle in screen space, degrees from "forward"; arm rotation offset)
        // Swing progress (0..1) is split into: wind-up, swing, follow-through, recovery.
        private const float WindupEnd = 0.18f, SwingEnd = 0.45f, FollowEnd = 0.7f;
        private const float RestAngle = 115f, WindupAngle = 160f, SwingAngle = -45f;
        private const float RestArm = 0f, WindupArm = 35f, SwingArm = -95f;

        private const float BatLengthUnits = 1f; // mesh length at scale 1
        private const float BatSizeComparedToPlayer = 1.35f; // bat length = player height x this
        private const float GripOffset = 0.14f; // where the hand holds the bat, from the knob (in bat lengths)

        private static Mesh batMesh;
        private static Material[] batMaterials;
        private static Material trailMaterial;

        //---Private
        private QuantumGame game;
        private EntityRef entity;
        private MarioPlayerAnimator parent;
        private Transform pivot, tip;
        private MeshRenderer meshRenderer;
        private TrailRenderer trail;

        private Transform hand, arm;
        private GameObject cachedModel;
        private Quaternion lastArmRotation;
        private float lastArmOffset;
        private bool armModified;

        public static BatSwingEffect Create(QuantumGame game, EntityRef entity, MarioPlayerAnimator parent) {
            GameObject root = new("BaseballBat");
            BatSwingEffect bat = root.AddComponent<BatSwingEffect>();
            bat.game = game;
            bat.entity = entity;
            bat.parent = parent;

            bat.pivot = new GameObject("Bat").transform;
            bat.pivot.SetParent(root.transform, false);
            // The hand holds the grip, a bit above the knob.
            Transform meshObject = new GameObject("Mesh").transform;
            meshObject.SetParent(bat.pivot, false);
            meshObject.localPosition = new Vector3(-GripOffset, 0, 0);
            meshObject.gameObject.AddComponent<MeshFilter>().sharedMesh = GetMesh();
            bat.meshRenderer = meshObject.gameObject.AddComponent<MeshRenderer>();
            bat.meshRenderer.sharedMaterials = GetMaterials(parent);
            bat.meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            bat.meshRenderer.receiveShadows = false;

            // Motion trail at the tip of the bat
            bat.tip = new GameObject("Tip").transform;
            bat.tip.SetParent(bat.pivot, false);
            bat.tip.localPosition = new Vector3(BatLengthUnits * 0.85f - GripOffset, 0, 0);
            bat.trail = bat.tip.gameObject.AddComponent<TrailRenderer>();
            bat.trail.sharedMaterial = GetTrailMaterial();
            bat.trail.time = 0.12f;
            bat.trail.minVertexDistance = 0.02f;
            bat.trail.widthCurve = new AnimationCurve(new Keyframe(0, 0.25f), new Keyframe(1, 0f));
            bat.trail.colorGradient = new Gradient {
                colorKeys = new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(new Color(1f, 0.9f, 0.6f), 1) },
                alphaKeys = new[] { new GradientAlphaKey(0.8f, 0), new GradientAlphaKey(0f, 1) },
            };
            bat.trail.sortingOrder = 499;
            bat.trail.emitting = false;

            return bat;
        }

        public void OnDestroy() {
            RestoreArm();
        }

        public void LateUpdate() {
            Frame f = game?.Frames?.Predicted;
            if (!parent || f == null || !f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)) {
                Destroy(gameObject);
                return;
            }

            GameObject model = parent.ModelRoot;
            bool visible = model && model.activeInHierarchy
                && HasBat(f, mario)
                && !mario->IsDead && !mario->IsRespawning && !f.Exists(mario->CurrentPipe)
                && f.Global->GameState >= GameState.Playing;

            // The animator rewrites the arm pose every frame; if it didn't, undo our previous offset.
            RestoreArm();

            if (!visible) {
                meshRenderer.enabled = false;
                trail.emitting = false;
                return;
            }
            meshRenderer.enabled = true;

            FindBones(model);

            // Swing progress from the simulation
            float progress = -1;
            if (f.Unsafe.TryGetPointer(entity, out BatSwinger* swinger) && swinger->SwingFrames > 0 && swinger->SwingDuration > 0) {
                progress = Mathf.Clamp01((swinger->SwingFrames - 1) / (float) swinger->SwingDuration);
            }
            Evaluate(progress, out float batAngle, out float armOffset, out bool emitting);

            // Smash Bros charged swing: the bat is pulled back further and shakes harder as the charge grows
            if (progress < 0 && swinger != null && swinger->Charging && SmashBrosGamemode.TryGet(f, out SmashBrosGamemode smash)) {
                float charge = Mathf.Clamp01(swinger->ChargeFrames / (float) Mathf.Max(1, (int) smash.MaxChargeFrames));
                batAngle = Mathf.Lerp(WindupAngle, WindupAngle + 30f, charge) + Mathf.Sin(Time.time * 60f) * (2f + charge * 6f);
                armOffset = WindupArm;
                emitting = charge >= 1f; // fully charged: the tip trails
            }

            bool right = mario->FacingRight;
            float direction = right ? 1 : -1;

            // Swing the arm (rotation around the camera axis, so it works whatever the bone's local axes are)
            if (arm && Mathf.Abs(armOffset) > 0.01f) {
                arm.rotation = Quaternion.AngleAxis(armOffset * direction, Vector3.forward) * arm.rotation;
                lastArmRotation = arm.rotation;
                lastArmOffset = armOffset * direction;
                armModified = true;
            }

            // Size relative to the character (small / big / mega)
            var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;
            float height = shape.Box.Extents.Y.AsFloat * 2;
            float scale = Mathf.Max(0.3f, height * BatSizeComparedToPlayer / BatLengthUnits);

            // Handle in the hand, in front of the model
            Vector3 handPosition = hand ? hand.position : model.transform.position + new Vector3(0.15f * direction, height * 0.45f, 0);
            handPosition.z = Mathf.Min(handPosition.z, model.transform.position.z) - 0.25f;
            transform.position = handPosition;
            transform.localScale = new Vector3(direction * scale, scale, 1);
            pivot.localRotation = Quaternion.Euler(0, 0, batAngle);

            if (emitting && !trail.emitting) {
                trail.Clear();
            }
            trail.emitting = emitting;
            trail.widthMultiplier = scale;
        }

        /// <summary>Does this player hold a bat? (Triple T gamemode, or the "Bat" powerup)</summary>
        public static bool HasBat(Frame f, MarioPlayer* mario) {
            return TripleTGamemode.IsActive(f) || mario->HasPowerup(PowerupState.BatPower);
        }

        // progress < 0 = not swinging (resting on the shoulder)
        private static void Evaluate(float progress, out float batAngle, out float armOffset, out bool emitting) {
            if (progress < 0) {
                batAngle = RestAngle; armOffset = RestArm; emitting = false;
                return;
            }
            if (progress < WindupEnd) {
                float t = EaseOut(progress / WindupEnd);
                batAngle = Mathf.Lerp(RestAngle, WindupAngle, t);
                armOffset = Mathf.Lerp(RestArm, WindupArm, t);
                emitting = false;
            } else if (progress < SwingEnd) {
                float t = EaseIn((progress - WindupEnd) / (SwingEnd - WindupEnd));
                batAngle = Mathf.Lerp(WindupAngle, SwingAngle, t);
                armOffset = Mathf.Lerp(WindupArm, SwingArm, t);
                emitting = true;
            } else if (progress < FollowEnd) {
                // Follow-through: small overshoot, then hold
                float t = (progress - SwingEnd) / (FollowEnd - SwingEnd);
                float overshoot = Mathf.Sin(t * Mathf.PI) * 12f;
                batAngle = SwingAngle - overshoot;
                armOffset = SwingArm - overshoot * 0.5f;
                emitting = t < 0.4f;
            } else {
                float t = EaseInOut((progress - FollowEnd) / (1 - FollowEnd));
                batAngle = Mathf.Lerp(SwingAngle, RestAngle, t);
                armOffset = Mathf.Lerp(SwingArm, RestArm, t);
                emitting = false;
            }
        }

        private static float EaseOut(float t) => 1 - (1 - t) * (1 - t);
        private static float EaseIn(float t) => t * t * t;
        private static float EaseInOut(float t) => t * t * (3 - 2 * t);

        private void RestoreArm() {
            if (!armModified) {
                return;
            }
            armModified = false;
            if (arm && Quaternion.Angle(arm.rotation, lastArmRotation) < 0.01f) {
                arm.rotation = Quaternion.AngleAxis(-lastArmOffset, Vector3.forward) * arm.rotation;
            }
        }

        // Finds the wrist / upper arm bones of the currently visible model (small and big models have their own).
        private void FindBones(GameObject modelRoot) {
            if (hand && arm && hand.gameObject.activeInHierarchy && cachedModel == modelRoot) {
                return;
            }
            cachedModel = modelRoot;
            hand = arm = null;

            // The hand that already holds items (propeller hat / hammer helmet) is the one to use.
            string handName = "wrist_r1";
            Transform[] all = modelRoot.GetComponentsInChildren<Transform>(true);
            foreach (Transform t in all) {
                if (t.name == "PropellerHatInHand" && t.parent) {
                    handName = t.parent.name;
                    break;
                }
            }
            string armName = handName.Replace("wrist", "arm");

            foreach (Transform t in all) {
                if (!t.gameObject.activeInHierarchy) {
                    continue;
                }
                if (!hand && t.name == handName) {
                    hand = t;
                } else if (!arm && t.name == armName) {
                    arm = t;
                }
            }
        }

        //---Low-poly 3D model, generated once
        // Profile of the bat along its length (X, from the knob to the end) -> radius. Length = 1.
        private static readonly Vector2[] Profile = {
            new(0.000f, 0.060f), // knob
            new(0.035f, 0.060f),
            new(0.060f, 0.032f), // handle
            new(0.300f, 0.035f),
            new(0.340f, 0.037f), // white tape
            new(0.550f, 0.055f),
            new(0.800f, 0.085f), // barrel
            new(0.960f, 0.088f),
            new(1.000f, 0.068f),
        };
        private const int Sides = 8;

        private static readonly Color GripColor = new(0.80f, 0.12f, 0.12f);
        private static readonly Color TapeColor = new(0.95f, 0.95f, 0.95f);
        private static readonly Color WoodColor = new(0.86f, 0.60f, 0.33f);
        private static readonly Color WoodEndColor = new(0.74f, 0.48f, 0.24f);
        private static readonly Vector3 FakeLightDirection = new Vector3(-0.4f, 0.8f, -0.6f).normalized;

        private static Color SegmentColor(int segment) {
            return segment switch {
                < 3 => GripColor,
                3 => TapeColor,
                _ => WoodColor,
            };
        }

        private static Mesh GetMesh() {
            if (batMesh) {
                return batMesh;
            }

            var vertices = new System.Collections.Generic.List<Vector3>();
            var colors = new System.Collections.Generic.List<Color>();
            var triangles = new System.Collections.Generic.List<int>();

            Vector3 Ring(int profileIndex, int side) {
                Vector2 p = Profile[profileIndex];
                float angle = (side % Sides) * Mathf.PI * 2 / Sides;
                return new Vector3(p.x, Mathf.Cos(angle) * p.y, Mathf.Sin(angle) * p.y);
            }

            // Flat shading: every face has its own vertices, shaded with a fixed fake light (unlit shader).
            void AddFace(Vector3[] corners, Color color) {
                Vector3 normal = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]).normalized;
                float light = 0.55f + 0.45f * Mathf.Max(0, Vector3.Dot(normal, -FakeLightDirection));
                Color shaded = new(color.r * light, color.g * light, color.b * light, 1);
                int start = vertices.Count;
                foreach (Vector3 corner in corners) {
                    vertices.Add(corner);
                    colors.Add(shaded);
                }
                for (int i = 1; i < corners.Length - 1; i++) {
                    triangles.Add(start);
                    triangles.Add(start + i);
                    triangles.Add(start + i + 1);
                }
            }

            // Sides
            for (int segment = 0; segment < Profile.Length - 1; segment++) {
                for (int side = 0; side < Sides; side++) {
                    AddFace(new[] {
                        Ring(segment, side), Ring(segment, side + 1),
                        Ring(segment + 1, side + 1), Ring(segment + 1, side),
                    }, SegmentColor(segment));
                }
            }

            // Caps (knob end and barrel end)
            Vector3[] knobCap = new Vector3[Sides];
            Vector3[] endCap = new Vector3[Sides];
            for (int side = 0; side < Sides; side++) {
                knobCap[side] = Ring(0, Sides - side);
                endCap[side] = Ring(Profile.Length - 1, side);
            }
            AddFace(knobCap, GripColor);
            AddFace(endCap, WoodEndColor);

            batMesh = new Mesh { name = "BaseballBat" };
            batMesh.SetVertices(vertices);
            batMesh.SetColors(colors);
            batMesh.SetTriangles(triangles, 0);
            batMesh.RecalculateNormals();
            batMesh.RecalculateBounds();

            // Make sure the faces point outwards (flip everything if the winding came out inverted).
            Vector3[] normals = batMesh.normals;
            Vector3 firstFaceCenter = (vertices[0] + vertices[2]) / 2;
            Vector3 outwards = new(0, firstFaceCenter.y, firstFaceCenter.z);
            if (Vector3.Dot(normals[0], outwards) < 0) {
                for (int i = 0; i < triangles.Count; i += 3) {
                    (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);
                }
                batMesh.SetTriangles(triangles, 0);
                batMesh.RecalculateNormals();
                // The fake lighting used the inverted normals: recolor.
                Vector3[] fixedNormals = batMesh.normals;
                for (int i = 0; i < colors.Count; i++) {
                    float oldLight = 0.55f + 0.45f * Mathf.Max(0, Vector3.Dot(-fixedNormals[i], -FakeLightDirection));
                    float newLight = 0.55f + 0.45f * Mathf.Max(0, Vector3.Dot(fixedNormals[i], -FakeLightDirection));
                    Color c = colors[i];
                    colors[i] = new Color(c.r / oldLight * newLight, c.g / oldLight * newLight, c.b / oldLight * newLight, 1);
                }
                batMesh.SetColors(colors);
            }
            return batMesh;
        }

        private static Material[] GetMaterials(MarioPlayerAnimator parent) {
            if (batMaterials != null && batMaterials[0]) {
                return batMaterials;
            }

            // Unlit + vertex colors (the shading is baked in the colors, see GetMesh).
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                ?? Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Sprites/Default");
            Material material = new(shader) { name = "BaseballBat" };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            batMaterials = new[] { material };
            return batMaterials;
        }

        private static Material GetTrailMaterial() {
            if (trailMaterial) {
                return trailMaterial;
            }
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Particles/Unlit");
            trailMaterial = new Material(shader) { name = "BaseballBatTrail" };
            return trailMaterial;
        }
    }
}
