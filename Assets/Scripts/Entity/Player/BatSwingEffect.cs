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
        // Swing progress (0..1): wind-up, short hold (anticipation), swing, follow-through, recovery (spring back to rest).
        private const float WindupEnd = 0.16f, HoldEnd = 0.22f, SwingEnd = 0.42f, FollowEnd = 0.64f;
        private const float RestAngle = 115f, WindupAngle = 168f, SwingAngle = -50f;
        private const float RestArm = 0f, WindupArm = 40f, SwingArm = -100f;
        private const float SmearStretch = 0.16f; // bat stretched along its length at the fastest point of the swing
        private const float TurnSpeed = 14f;      // how fast the bat flips when the player turns around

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
        private Transform pivot, tip, meshObject;
        private float facing = 1; // smoothed -1..1
        private float idleTilt;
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
            bat.meshObject = meshObject;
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
            bat.trail.time = 0.1f;
            bat.trail.minVertexDistance = 0.01f;
            bat.trail.numCapVertices = 2;
            // Wide at the bat, thinning quickly: reads as a swoosh arc rather than a line
            bat.trail.widthCurve = new AnimationCurve(new Keyframe(0, 0.3f, 0, -0.2f), new Keyframe(0.35f, 0.18f), new Keyframe(1, 0f));
            bat.trail.colorGradient = new Gradient {
                colorKeys = new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(new Color(1f, 0.95f, 0.85f), 1) },
                alphaKeys = new[] { new GradientAlphaKey(0.7f, 0), new GradientAlphaKey(0.35f, 0.4f), new GradientAlphaKey(0f, 1) },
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

            // Swing progress from the simulation, smoothed between simulation frames (the view runs at the display rate).
            // During a hit pause the swing is frozen: no interpolation, the bat shakes instead.
            float progress = -1;
            bool hitstop = false;
            if (f.Unsafe.TryGetPointer(entity, out BatSwinger* swinger)) {
                hitstop = swinger->HitstopFrames > 0;
                if (swinger->SwingFrames > 0 && swinger->SwingDuration > 0) {
                    float frames = swinger->SwingFrames - 1;
                    if (!hitstop) {
                        frames = Mathf.Max(0, frames - 1 + game.InterpolationFactor);
                    }
                    progress = Mathf.Clamp01(frames / swinger->SwingDuration);
                }
            }
            Evaluate(progress, out float batAngle, out float armOffset, out bool emitting, out float smear);

            // Smash Bros charged swing: the bat is pulled back further and shakes harder as the charge grows
            if (progress < 0 && swinger != null && swinger->Charging && SmashBrosGamemode.TryGet(f, out SmashBrosGamemode smash)) {
                float charge = Mathf.Clamp01(swinger->ChargeFrames / (float) Mathf.Max(1, (int) smash.MaxChargeFrames));
                float pull = EaseOut(Mathf.Clamp01(swinger->ChargeFrames / 6f)); // quick pull back at the start of the charge
                batAngle = Mathf.Lerp(RestAngle, Mathf.Lerp(WindupAngle, WindupAngle + 30f, charge), pull)
                    + Mathf.Sin(Time.time * 60f) * (1f + charge * charge * 7f);
                armOffset = WindupArm * pull;
                emitting = charge >= 1f; // fully charged: the tip trails
            }

            // Idle: the bat rests loosely on the shoulder, tilting with the running speed and bobbing a little.
            if (progress < 0 && !(swinger != null && swinger->Charging)) {
                var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
                float speed = Mathf.Abs(physics->Velocity.X.AsFloat);
                float targetTilt = -Mathf.Clamp(speed * 2.5f, 0f, 18f) + (physics->IsTouchingGround ? 0f : 8f);
                idleTilt = Mathf.Lerp(idleTilt, targetTilt, 1 - Mathf.Exp(-10f * Time.deltaTime));
                batAngle += idleTilt + Mathf.Sin(Time.time * 4f) * 2f;
            } else {
                idleTilt = Mathf.Lerp(idleTilt, 0, 1 - Mathf.Exp(-10f * Time.deltaTime));
            }

            // Hit pause: the bat vibrates from the impact
            if (hitstop) {
                batAngle += Mathf.Sin(Time.time * 90f) * 4f;
                smear = 0;
            }

            bool right = mario->FacingRight;
            float targetFacing = right ? 1 : -1;
            // Turning around: the bat flips smoothly (through the side view) instead of popping
            facing = Mathf.MoveTowards(facing, targetFacing, TurnSpeed * Time.deltaTime);
            if (progress >= 0) {
                facing = targetFacing; // never during a swing: the arc must stay readable
            }
            float direction = targetFacing;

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
            float flip = Mathf.Sign(facing) * Mathf.Max(0.15f, Mathf.Abs(facing));
            transform.localScale = new Vector3(flip * scale, scale, 1);
            pivot.localRotation = Quaternion.Euler(0, 0, batAngle);
            // Smear: stretched along its length, slightly thinner, at the fastest point of the swing
            meshObject.localScale = new Vector3(1 + smear * SmearStretch, 1 - smear * SmearStretch * 0.5f, 1);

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
        private static void Evaluate(float progress, out float batAngle, out float armOffset, out bool emitting, out float smear) {
            smear = 0;
            if (progress < 0) {
                batAngle = RestAngle; armOffset = RestArm; emitting = false;
                return;
            }
            if (progress < WindupEnd) {
                // Wind-up: quick pull back
                float t = EaseOut(progress / WindupEnd);
                batAngle = Mathf.Lerp(RestAngle, WindupAngle, t);
                armOffset = Mathf.Lerp(RestArm, WindupArm, t);
                emitting = false;
            } else if (progress < HoldEnd) {
                // Anticipation: tiny extra pull, held for a moment before the release
                float t = (progress - WindupEnd) / (HoldEnd - WindupEnd);
                float extra = Mathf.Sin(t * Mathf.PI * 0.5f) * 6f;
                batAngle = WindupAngle + extra;
                armOffset = WindupArm + extra * 0.5f;
                emitting = false;
            } else if (progress < SwingEnd) {
                // Swing: accelerates hard, fastest (and most stretched) at the end
                float t = (progress - HoldEnd) / (SwingEnd - HoldEnd);
                float eased = EaseIn(t);
                batAngle = Mathf.Lerp(WindupAngle + 6f, SwingAngle, eased);
                armOffset = Mathf.Lerp(WindupArm + 3f, SwingArm, eased);
                emitting = t > 0.1f;
                smear = Mathf.Sin(t * Mathf.PI * 0.85f + 0.15f * Mathf.PI); // peaks late in the swing
            } else if (progress < FollowEnd) {
                // Follow-through: the bat keeps going past the swing angle, decelerates, then settles
                float t = (progress - SwingEnd) / (FollowEnd - SwingEnd);
                float overshoot = Mathf.Sin(EaseOut(t) * Mathf.PI) * 18f;
                batAngle = SwingAngle - overshoot;
                armOffset = SwingArm - overshoot * 0.5f;
                emitting = t < 0.35f;
                smear = Mathf.Max(0, 1 - t * 3f) * 0.6f;
            } else {
                // Recovery: back onto the shoulder with a small springy settle
                float t = (progress - FollowEnd) / (1 - FollowEnd);
                float eased = EaseOutBack(t);
                batAngle = Mathf.LerpUnclamped(SwingAngle, RestAngle, eased);
                armOffset = Mathf.LerpUnclamped(SwingArm, RestArm, Mathf.Min(1, eased));
                emitting = false;
            }
        }

        private static float EaseOutBack(float t) {
            const float c1 = 1.4f, c3 = c1 + 1;
            float u = t - 1;
            return 1 + c3 * u * u * u + c1 * u * u;
        }

        private static float EaseOut(float t) => 1 - (1 - t) * (1 - t);
        private static float EaseIn(float t) => t * t * t;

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
