using Quantum;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// BBL powerup: a cartoon oversized bottom on the player's 3D model.
    /// The model has no hip bone, so two low-poly "cheeks" (generated at runtime, flat shaded, overalls color)
    /// are placed behind the two thigh bones (leg_l1 / leg_r1) every frame. Size follows the model (mini / big),
    /// with a jiggle when moving and a big bounce when landing a ground pound.
    /// </summary>
    public unsafe class BblEffect : MonoBehaviour {

        private const float CheekSizeComparedToHips = 0.95f; // cheek radius = distance between the thighs x this
        private const float GrowSeconds = 0.35f;

        private static Mesh cheekMesh;
        private static Material material;

        private QuantumGame game;
        private EntityRef entity;
        private MarioPlayerAnimator parent;
        private Transform leftCheek, rightCheek;
        private MeshRenderer[] renderers;
        private MaterialPropertyBlock block;

        private Transform legL, legR;
        private GameObject cachedModel;
        private float grow, jiggle, jiggleVelocity, size = 1f;
        private bool wasGroundpounding;

        // Visual only: also shown during the Mega Mushroom ("Mega BBL"), when the fused BBL is paused.
        public static bool HasBbl(MarioPlayer* mario) => mario->CurrentPowerupState == PowerupState.BblPower || mario->FusedPowerup == PowerupState.BblPower;

        public static BblEffect Create(QuantumGame game, EntityRef entity, MarioPlayerAnimator parent) {
            GameObject root = new("BblEffect");
            BblEffect effect = root.AddComponent<BblEffect>();
            effect.game = game;
            effect.entity = entity;
            effect.parent = parent;
            effect.block = new MaterialPropertyBlock();
            effect.leftCheek = effect.CreateCheek("CheekL", root.transform);
            effect.rightCheek = effect.CreateCheek("CheekR", root.transform);
            effect.renderers = root.GetComponentsInChildren<MeshRenderer>();
            return effect;
        }

        private Transform CreateCheek(string name, Transform root) {
            GameObject cheek = new(name);
            cheek.transform.SetParent(root, false);
            cheek.AddComponent<MeshFilter>().sharedMesh = GetMesh();
            MeshRenderer meshRenderer = cheek.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = GetMaterial();
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            return cheek.transform;
        }

        public void LateUpdate() {
            Frame f = game?.Frames?.Predicted;
            if (!parent || f == null || !f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)) {
                Destroy(gameObject);
                return;
            }

            GameObject modelRoot = parent.ModelRoot;
            bool active = HasBbl(mario) && !mario->IsDead && modelRoot && modelRoot.activeInHierarchy && FindLegs(modelRoot);
            grow = Mathf.MoveTowards(grow, active ? 1f : 0f, Time.deltaTime / GrowSeconds);
            bool visible = grow > 0.01f && legL && legR && modelRoot && modelRoot.activeInHierarchy;
            foreach (var r in renderers) {
                r.enabled = visible;
            }
            if (!visible) {
                return;
            }

            // Jiggle: a damped spring, kicked by speed changes and ground pound landings.
            float speed = f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics) ? physics->Velocity.Magnitude.AsFloat : 0;
            if (wasGroundpounding && !mario->IsGroundpounding) {
                jiggleVelocity += 9f; // landed
            }
            wasGroundpounding = mario->IsGroundpounding;
            jiggleVelocity += speed * 0.4f * Mathf.Sin(Time.time * 25f) * Time.deltaTime * 10f;
            jiggleVelocity += -jiggle * 180f * Time.deltaTime;
            jiggleVelocity *= Mathf.Exp(-6f * Time.deltaTime);
            jiggle += jiggleVelocity * Time.deltaTime;
            jiggle = Mathf.Clamp(jiggle, -0.35f, 0.35f);

            // Placement: behind the thighs, in the model's own orientation.
            Vector3 left = legL.position, right = legR.position;
            Vector3 up = modelRoot.transform.up;
            Vector3 side = right - left;
            float hipWidth = Mathf.Max(0.01f, side.magnitude);
            side /= hipWidth;
            Vector3 back = -Vector3.Cross(side, up).normalized;
            // "Upgrade powerups": double BBL = even bigger
            float targetSize = mario->IsUpgraded(PowerupState.BblPower) ? 1.5f : 1f;
            size = Mathf.MoveTowards(size, targetSize, Time.deltaTime * 2f);
            float radius = hipWidth * CheekSizeComparedToHips * size * EaseOutBack(grow);
            Vector3 center = (left + right) * 0.5f + up * (radius * 0.25f) + back * (radius * 0.55f);

            Quaternion rotation = Quaternion.LookRotation(back, up);
            Vector3 scale = new Vector3(1f + jiggle * 0.5f, 1f - jiggle, 1f + jiggle * 0.5f) * radius * 2f;
            leftCheek.SetPositionAndRotation(center - side * (radius * 0.55f), rotation);
            rightCheek.SetPositionAndRotation(center + side * (radius * 0.55f), rotation);
            leftCheek.localScale = rightCheek.localScale = scale;

            // Color: the overalls color shown on the model (costume, or the other power's color)
            Color overalls = parent.BblCheekColor;
            block.SetColor("_BaseColor", overalls);
            block.SetColor("_Color", overalls);
            foreach (var r in renderers) {
                r.SetPropertyBlock(block);
            }
        }

        private bool FindLegs(GameObject modelRoot) {
            // Each powerup has its own model (small / big / shell...): find the legs of the one that is shown.
            if (cachedModel && cachedModel.activeInHierarchy && legL && legR && legL.gameObject.activeInHierarchy) {
                return true;
            }
            legL = legR = null;
            cachedModel = null;
            foreach (Transform t in modelRoot.GetComponentsInChildren<Transform>(false)) {
                if (t.name == "leg_l1") {
                    legL = t;
                } else if (t.name == "leg_r1") {
                    legR = t;
                }
                if (legL && legR) {
                    cachedModel = legL.root.gameObject;
                    return true;
                }
            }
            return false;
        }

        private static float EaseOutBack(float t) {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3) + c1 * Mathf.Pow(t - 1f, 2);
        }

        //---Mesh / material (generated once)
        private static Mesh GetMesh() {
            if (cheekMesh) {
                return cheekMesh;
            }
            // Low-poly UV sphere (radius 0.5), flat shaded: every triangle has its own vertices,
            // the lighting is baked in the vertex colors (light from the top-front-left).
            const int rings = 6, segments = 10;
            Vector3 Point(int ring, int segment) {
                float phi = Mathf.PI * ring / rings;
                float theta = 2f * Mathf.PI * segment / segments;
                return new Vector3(Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta)) * 0.5f;
            }
            var vertices = new System.Collections.Generic.List<Vector3>();
            var colors = new System.Collections.Generic.List<Color>();
            var triangles = new System.Collections.Generic.List<int>();
            Vector3 light = new Vector3(-0.4f, 0.8f, -0.45f).normalized;
            void Triangle(Vector3 a, Vector3 b, Vector3 c) {
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (Vector3.Dot(normal, a + b + c) < 0) { // keep outward-facing
                    (b, c) = (c, b);
                    normal = -normal;
                }
                float shade = 0.55f + 0.45f * Mathf.Max(0, Vector3.Dot(normal, light));
                Color color = new(shade, shade, shade, 1);
                int start = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                colors.Add(color); colors.Add(color); colors.Add(color);
                triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
            }
            for (int r = 0; r < rings; r++) {
                for (int s = 0; s < segments; s++) {
                    Vector3 a = Point(r, s), b = Point(r + 1, s), c = Point(r + 1, s + 1), d = Point(r, s + 1);
                    if (r > 0) {
                        Triangle(a, b, d);
                    }
                    if (r < rings - 1) {
                        Triangle(b, c, d);
                    }
                }
            }
            cheekMesh = new Mesh { name = "BblCheek" };
            cheekMesh.SetVertices(vertices);
            cheekMesh.SetColors(colors);
            cheekMesh.SetTriangles(triangles, 0);
            cheekMesh.RecalculateNormals();
            cheekMesh.RecalculateBounds();
            return cheekMesh;
        }

        private static Material GetMaterial() {
            if (material) {
                return material;
            }
            // Same shader as the baseball bat (unlit + vertex colors), tinted with _BaseColor / _Color.
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                ?? Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Sprites/Default");
            material = new Material(shader) { name = "BblCheek" };
            return material;
        }
    }
}
