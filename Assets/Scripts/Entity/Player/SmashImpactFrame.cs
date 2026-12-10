using NSMB.Cameras;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// "Impact frame" for big Smash Bros hits: for a split second the whole screen becomes a comic-style burst centered on
    /// the hit, in three layers (one set per game camera, in front of everything):
    ///  - background: radial streaks + lightning, first inverted (black on white), then red / orange, re-rolled every
    ///    few frames so it flickers like hand-drawn animation;
    ///  - a spiky impact star in the middle (black silhouette during the inverted part, then white / yellow / red);
    ///  - white speed lines rushing outward.
    /// Then everything zooms in a little and fades out. Textures are generated once (SmashVfx).
    /// </summary>
    public class SmashImpactFrame : MonoBehaviour {

        private const float FlashTime = 0.035f;    // inverted, star appears
        private const float InvertedTime = 0.075f; // end of the inverted part
        private const float RedTime = 0.3f;        // end of the red burst
        private const float FadeTime = 0.12f;
        private const float RerollTime = 0.04f;    // background re-rolled this often (flicker)

        private Camera cam;
        private Vector3 worldCenter;
        private float strength;
        private MeshRenderer background, star, lines;
        private MaterialPropertyBlock block;
        private Material redMaterial, invertedMaterial;
        private float time, nextReroll, starAngle;

        /// <summary>Shows the impact frame on every game camera. Strength 0..1 (size of the star, length).</summary>
        public static void Play(Vector3 worldCenter, float strength = 1f) {
            foreach (CameraAnimator animator in FindObjectsByType<CameraAnimator>(FindObjectsSortMode.None)) {
                if (animator.TryGetComponent(out Camera camera) && camera.isActiveAndEnabled) {
                    Create(camera, worldCenter, Mathf.Clamp01(strength));
                }
            }
        }

        private static void Create(Camera camera, Vector3 worldCenter, float strength) {
            GameObject root = new("SmashImpactFrame");
            SmashImpactFrame frame = root.AddComponent<SmashImpactFrame>();
            frame.cam = camera;
            frame.worldCenter = worldCenter;
            frame.strength = strength;
            frame.block = new MaterialPropertyBlock();
            frame.redMaterial = SmashVfx.GetMaterial(SmashVfx.GetImpactTexture(false), false);
            frame.invertedMaterial = SmashVfx.GetMaterial(SmashVfx.GetImpactTexture(true), false);
            frame.background = frame.Layer("Burst", frame.invertedMaterial, short.MaxValue - 2);
            frame.lines = frame.Layer("SpeedLines", SmashVfx.GetMaterial(SmashVfx.GetSpeedLinesTexture(), true), short.MaxValue - 1);
            frame.star = frame.Layer("Star", SmashVfx.GetMaterial(SmashVfx.GetImpactStarTexture(), false), short.MaxValue);
            frame.background.transform.localRotation = Quaternion.Euler(0, 0, Random.Range(0f, 360f));
            frame.lines.transform.localRotation = Quaternion.Euler(0, 0, Random.Range(0f, 360f));
            frame.starAngle = Random.Range(0f, 360f);
            frame.UpdateFrame();
        }

        private MeshRenderer Layer(string name, Material material, int order) {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(transform, false);
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            SortingLayer[] layers = SortingLayer.layers;
            if (layers.Length > 0) {
                r.sortingLayerID = layers[^1].id; // above every sprite layer
            }
            r.sortingOrder = order;
            return r;
        }

        public void LateUpdate() {
            time += Time.unscaledDeltaTime;
            if (time >= RedTime + FadeTime || !cam) {
                Destroy(gameObject);
                return;
            }
            UpdateFrame();
        }

        private void UpdateFrame() {
            // Whole view, centered on the hit, just in front of the camera
            float height = cam.orthographic ? cam.orthographicSize * 2 : 20f;
            float screen = Mathf.Max(height, height * cam.aspect);
            Vector3 camPos = cam.transform.position;
            transform.position = new Vector3(worldCenter.x, worldCenter.y, camPos.z + cam.nearClipPlane + 0.5f);
            float punch = 1f + time * 0.5f; // slight zoom-in
            transform.localScale = Vector3.one * punch;

            bool inverted = time < InvertedTime;
            float alpha = time < RedTime ? 1f : 1f - (time - RedTime) / FadeTime;
            alpha = Mathf.Clamp01(alpha);

            // Background: inverted, then red, re-rolled every few frames (flicker)
            background.sharedMaterial = inverted ? invertedMaterial : redMaterial;
            if (!inverted && time >= nextReroll) {
                nextReroll = time + RerollTime;
                background.transform.localRotation = Quaternion.Euler(0, 0, Random.Range(0f, 360f));
                background.transform.localScale = Vector3.one * screen * Random.Range(2.5f, 2.9f);
            } else if (inverted) {
                background.transform.localScale = Vector3.one * screen * 2.6f;
            }
            SetColor(background, new Color(1, 1, 1, alpha));

            // Impact star: pops in fast, black during the inverted part, then in color, wobbling
            float starSize = height * (0.32f + strength * 0.22f);
            float pop = Mathf.Clamp01(time / FlashTime);
            float wobble = 1f + Mathf.Sin(time * 70f) * 0.05f;
            star.transform.localScale = Vector3.one * starSize * Mathf.Lerp(0.4f, 1f, 1 - (1 - pop) * (1 - pop)) * wobble;
            star.transform.localRotation = Quaternion.Euler(0, 0, starAngle + time * 40f);
            star.transform.localPosition = new Vector3(0, 0, -0.02f);
            SetColor(star, inverted ? new Color(0, 0, 0, alpha) : new Color(1, 1, 1, alpha));

            // Speed lines: only once in color, rushing outward
            float linesTime = Mathf.Max(0, time - InvertedTime);
            lines.gameObject.SetActive(!inverted);
            lines.transform.localScale = Vector3.one * screen * (1.6f + linesTime * 5f);
            lines.transform.localPosition = new Vector3(0, 0, -0.01f);
            float boost = GameVisualFx.EffectBoost;
            SetColor(lines, new Color(boost, boost, boost, alpha * 0.9f));
        }

        private void SetColor(MeshRenderer r, Color c) {
            block.Clear();
            block.SetColor("_BaseColor", c);
            block.SetColor("_Color", c);
            r.SetPropertyBlock(block);
        }
    }
}
