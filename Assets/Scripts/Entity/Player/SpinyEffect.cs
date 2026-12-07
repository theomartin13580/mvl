using Quantum;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Spiny powerup: a red spiky shell on the player's back.
    /// Reuses the Hammer Suit's back shell (the "HammerShell" object of the player prefab): same mesh, same place on the
    /// same bone, but attached to the model that is currently shown, recolored red, with white spikes on top.
    /// Uses a copy of the player's own material (so it's lit like the rest of the model) with a plain color texture.
    /// </summary>
    public unsafe class SpinyEffect : MonoBehaviour {

        private const string TemplateName = "HammerShell";
        private const float GrowSeconds = 0.25f;
        private static readonly Color ShellColor = new(0.86f, 0.18f, 0.08f, 1f);
        private static readonly Color SpikeColor = new(0.98f, 0.95f, 0.85f, 1f);

        private static Mesh spikeMesh;
        private static readonly int MainTex = Shader.PropertyToID("_MainTex");
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int OverallsMask = Shader.PropertyToID("_OverallsMask");
        private static readonly int ShirtMask = Shader.PropertyToID("_ShirtMask");
        private static readonly int CapMask = Shader.PropertyToID("_CapMask");

        private QuantumGame game;
        private EntityRef entity;
        private MarioPlayerAnimator parent;

        private Transform template;
        private string boneName;
        private Transform shell, bone;
        private Transform[] spikes;
        private Renderer[] renderers;
        private float grow;

        public static bool HasSpiny(MarioPlayer* mario) => mario->HasPowerup(PowerupState.SpinyPower);

        public static SpinyEffect Create(QuantumGame game, EntityRef entity, MarioPlayerAnimator parent) {
            Transform template = null;
            foreach (Transform t in parent.GetComponentsInChildren<Transform>(true)) {
                if (t.name == TemplateName && t.TryGetComponent(out MeshFilter _)) {
                    template = t;
                    break;
                }
            }
            if (!template || !template.parent) {
                return null;
            }

            GameObject root = new("SpinyEffect");
            SpinyEffect effect = root.AddComponent<SpinyEffect>();
            effect.game = game;
            effect.entity = entity;
            effect.parent = parent;
            effect.template = template;
            effect.boneName = template.parent.name;
            effect.Build();
            return effect;
        }

        private void Build() {
            MeshFilter templateFilter = template.GetComponent<MeshFilter>();
            MeshRenderer templateRenderer = template.GetComponent<MeshRenderer>();
            Material baseMaterial = templateRenderer ? templateRenderer.sharedMaterial : null;

            // Shell: same mesh as the hammer shell, red
            GameObject shellObject = new("SpinyShell");
            shell = shellObject.transform;
            shellObject.AddComponent<MeshFilter>().sharedMesh = templateFilter.sharedMesh;
            MeshRenderer shellRenderer = shellObject.AddComponent<MeshRenderer>();
            Material shellMaterial = CreateMaterial(baseMaterial, ShellColor);
            Material[] shellMaterials = new Material[Mathf.Max(1, templateFilter.sharedMesh ? templateFilter.sharedMesh.subMeshCount : 1)];
            for (int i = 0; i < shellMaterials.Length; i++) {
                shellMaterials[i] = shellMaterial;
            }
            shellRenderer.sharedMaterials = shellMaterials;

            // Spikes: cones on the outer side of the shell
            Material spikeMaterial = CreateMaterial(baseMaterial, SpikeColor);
            spikes = new Transform[5];
            for (int i = 0; i < spikes.Length; i++) {
                GameObject spike = new("Spike" + i);
                spike.transform.SetParent(shell, false);
                spike.AddComponent<MeshFilter>().sharedMesh = GetSpikeMesh();
                spike.AddComponent<MeshRenderer>().sharedMaterial = spikeMaterial;
                spikes[i] = spike.transform;
            }

            renderers = shellObject.GetComponentsInChildren<Renderer>();
            shell.SetParent(transform, false);
            shellObject.SetActive(false);
        }

        private static Material CreateMaterial(Material baseMaterial, Color color) {
            Texture2D texture = new(2, 2) { name = "SpinyColor", filterMode = FilterMode.Point };
            texture.SetPixels(new[] { color, color, color, color });
            texture.Apply();
            Texture2D black = new(2, 2) { name = "SpinyMask" };
            black.SetPixels(new[] { Color.black, Color.black, Color.black, Color.black });
            black.Apply();

            Material material;
            if (baseMaterial) {
                material = new Material(baseMaterial) { name = "SpinyShell" };
            } else {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Particles/Unlit");
                material = new Material(shader);
            }
            if (material.HasProperty(MainTex)) {
                material.SetTexture(MainTex, texture);
            }
            if (material.HasProperty(BaseMap)) {
                material.SetTexture(BaseMap, texture);
            }
            // no shirt / overalls / cap recoloring on the shell
            foreach (int mask in new[] { OverallsMask, ShirtMask, CapMask }) {
                if (material.HasProperty(mask)) {
                    material.SetTexture(mask, black);
                }
            }
            if (material.HasProperty("_BaseColor")) {
                material.SetColor("_BaseColor", Color.white);
            }
            return material;
        }

        public void LateUpdate() {
            Frame f = game?.Frames?.Predicted;
            if (!parent || f == null || !f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)) {
                Destroy(gameObject);
                if (shell) {
                    Destroy(shell.gameObject);
                }
                return;
            }
            if (!shell) {
                // our shell was on a bone of a model that got destroyed
                Destroy(gameObject);
                return;
            }

            GameObject modelRoot = parent.ModelRoot;
            bool active = HasSpiny(mario) && !mario->IsDead && modelRoot && modelRoot.activeInHierarchy && FindBone(modelRoot);
            grow = Mathf.MoveTowards(grow, active ? 1f : 0f, Time.deltaTime / GrowSeconds);

            bool visible = grow > 0.01f && bone && bone.gameObject.activeInHierarchy;
            if (shell.gameObject.activeSelf != visible) {
                shell.gameObject.SetActive(visible);
            }
            if (!visible) {
                return;
            }
            shell.localScale = template.localScale * EaseOutBack(grow);
        }

        private bool FindBone(GameObject modelRoot) {
            // Each powerup has its own model: attach the shell to the bone of the model that is shown.
            if (bone && bone.gameObject.activeInHierarchy && shell.parent == bone) {
                return true;
            }
            bone = null;
            foreach (Transform t in modelRoot.GetComponentsInChildren<Transform>(false)) {
                if (t.name == boneName && t != template.parent) {
                    bone = t;
                    break;
                }
            }
            if (!bone) {
                // the hammer suit model itself
                if (template.parent.gameObject.activeInHierarchy) {
                    bone = template.parent;
                } else {
                    return false;
                }
            }

            shell.SetParent(bone, false);
            shell.localPosition = template.localPosition;
            shell.localRotation = template.localRotation;
            shell.localScale = template.localScale;
            PlaceSpikes(modelRoot);
            return true;
        }

        private void PlaceSpikes(GameObject modelRoot) {
            Mesh mesh = shell.GetComponent<MeshFilter>().sharedMesh;
            if (!mesh) {
                return;
            }
            Bounds bounds = mesh.bounds;
            Vector3 ext = bounds.extents;

            // The thinnest axis of the shell is its "height": the spikes go on its outer side
            int axis = ext.x <= ext.y && ext.x <= ext.z ? 0 : (ext.y <= ext.z ? 1 : 2);
            Vector3 a = Vector3.zero; a[axis] = 1;
            Vector3 u = Vector3.zero; u[(axis + 1) % 3] = 1;
            Vector3 v = Vector3.zero; v[(axis + 2) % 3] = 1;

            // Outer side = away from the body (middle of the shoulders, or the bone)
            Vector3 body = bone.position;
            Transform armL = null, armR = null;
            foreach (Transform t in modelRoot.GetComponentsInChildren<Transform>(false)) {
                if (t.name == "arm_l1") {
                    armL = t;
                } else if (t.name == "arm_r1") {
                    armR = t;
                }
            }
            if (armL && armR) {
                body = (armL.position + armR.position) * 0.5f;
            }
            Vector3 centerWorld = shell.TransformPoint(bounds.center);
            if (Vector3.Dot(shell.TransformDirection(a), centerWorld - body) < 0) {
                a = -a;
            }

            float spikeLength = Mathf.Max(ext[(axis + 1) % 3], ext[(axis + 2) % 3]) * 0.55f;
            Vector3[] directions = {
                a,
                (a + u * 1.1f).normalized, (a - u * 1.1f).normalized,
                (a + v * 1.1f).normalized, (a - v * 1.1f).normalized,
            };
            for (int i = 0; i < spikes.Length; i++) {
                Vector3 d = directions[i];
                // point on the ellipsoid that fits the shell, normal of that ellipsoid
                Vector3 point = bounds.center + Vector3.Scale(d, ext) * 0.92f;
                Vector3 normal = new Vector3(d.x / Mathf.Max(ext.x, 1e-4f), d.y / Mathf.Max(ext.y, 1e-4f), d.z / Mathf.Max(ext.z, 1e-4f)).normalized;
                spikes[i].localPosition = point;
                spikes[i].localRotation = Quaternion.FromToRotation(Vector3.up, normal);
                spikes[i].localScale = new Vector3(spikeLength * 0.6f, spikeLength, spikeLength * 0.6f);
            }
        }

        private static float EaseOutBack(float t) {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3) + c1 * Mathf.Pow(t - 1f, 2);
        }

        public void OnDestroy() {
            if (shell) {
                Destroy(shell.gameObject);
            }
        }

        //---Spike mesh: a cone along +Y, base radius 0.5 at y=0, tip at y=1 (generated once)
        private static Mesh GetSpikeMesh() {
            if (spikeMesh) {
                return spikeMesh;
            }
            const int segments = 8;
            var vertices = new System.Collections.Generic.List<Vector3>();
            var normals = new System.Collections.Generic.List<Vector3>();
            var uvs = new System.Collections.Generic.List<Vector2>();
            var triangles = new System.Collections.Generic.List<int>();
            for (int i = 0; i < segments; i++) {
                float a0 = 2 * Mathf.PI * i / segments, a1 = 2 * Mathf.PI * (i + 1) / segments;
                Vector3 p0 = new(Mathf.Cos(a0) * 0.5f, 0, Mathf.Sin(a0) * 0.5f);
                Vector3 p1 = new(Mathf.Cos(a1) * 0.5f, 0, Mathf.Sin(a1) * 0.5f);
                Vector3 tip = Vector3.up;
                Vector3 n = Vector3.Cross(tip - p0, p1 - p0).normalized;
                if (Vector3.Dot(n, p0 + p1) < 0) {
                    n = -n;
                }
                int s = vertices.Count;
                vertices.Add(p0); vertices.Add(tip); vertices.Add(p1);
                normals.Add(n); normals.Add(n); normals.Add(n);
                uvs.Add(Vector2.zero); uvs.Add(Vector2.one * 0.5f); uvs.Add(Vector2.right);
                // winding: outward facing
                if (Vector3.Dot(Vector3.Cross(tip - p0, p1 - p0), n) > 0) {
                    triangles.Add(s); triangles.Add(s + 1); triangles.Add(s + 2);
                } else {
                    triangles.Add(s); triangles.Add(s + 2); triangles.Add(s + 1);
                }
            }
            spikeMesh = new Mesh { name = "SpinySpike" };
            spikeMesh.SetVertices(vertices);
            spikeMesh.SetNormals(normals);
            spikeMesh.SetUVs(0, uvs);
            spikeMesh.SetTriangles(triangles, 0);
            spikeMesh.RecalculateBounds();
            return spikeMesh;
        }
    }
}
