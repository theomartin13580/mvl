using NSMB.Cameras;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// "Impact frame" for big Smash Bros hits: for a split second the whole screen becomes a radial burst (speed
    /// lines + lightning) centered on the hit, first in black & white (inverted), then red, then it fades out.
    /// One full-screen quad per game camera, in front of everything. Textures are generated once (SmashVfx).
    /// </summary>
    public class SmashImpactFrame : MonoBehaviour {

        private const float InvertedTime = 0.05f;  // black & white flash
        private const float RedTime = 0.11f;       // red burst
        private const float FadeTime = 0.08f;

        private Camera cam;
        private Vector3 worldCenter;
        private MeshRenderer quadRenderer;
        private MaterialPropertyBlock block;
        private Material redMaterial, invertedMaterial;
        private float time;

        /// <summary>Shows the impact frame on every game camera.</summary>
        public static void Play(Vector3 worldCenter) {
            foreach (CameraAnimator animator in FindObjectsByType<CameraAnimator>(FindObjectsSortMode.None)) {
                if (animator.TryGetComponent(out Camera camera) && camera.isActiveAndEnabled) {
                    Create(camera, worldCenter);
                }
            }
        }

        private static void Create(Camera camera, Vector3 worldCenter) {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "SmashImpactFrame";
            Destroy(go.GetComponent<Collider>());
            SmashImpactFrame frame = go.AddComponent<SmashImpactFrame>();
            frame.cam = camera;
            frame.worldCenter = worldCenter;
            frame.block = new MaterialPropertyBlock();
            frame.redMaterial = SmashVfx.GetMaterial(SmashVfx.GetImpactTexture(false), false);
            frame.invertedMaterial = SmashVfx.GetMaterial(SmashVfx.GetImpactTexture(true), false);
            frame.quadRenderer = go.GetComponent<MeshRenderer>();
            frame.quadRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            frame.quadRenderer.receiveShadows = false;
            SortingLayer[] layers = SortingLayer.layers;
            if (layers.Length > 0) {
                frame.quadRenderer.sortingLayerID = layers[^1].id; // above every sprite layer
            }
            frame.quadRenderer.sortingOrder = short.MaxValue;
            go.transform.rotation = Quaternion.Euler(0, 0, Random.Range(0f, 360f)); // a different burst each time
            frame.UpdateFrame();
        }

        public void LateUpdate() {
            time += Time.unscaledDeltaTime;
            if (time >= InvertedTime + RedTime + FadeTime || !cam) {
                Destroy(gameObject);
                return;
            }
            UpdateFrame();
        }

        private void UpdateFrame() {
            // Cover the whole view, centered on the hit, just in front of the camera
            float height = cam.orthographic ? cam.orthographicSize * 2 : 20f;
            float size = Mathf.Max(height, height * cam.aspect) * 2.6f;
            Vector3 camPos = cam.transform.position;
            transform.position = new Vector3(worldCenter.x, worldCenter.y, camPos.z + cam.nearClipPlane + 0.5f);
            transform.localScale = new Vector3(size, size, 1);

            bool inverted = time < InvertedTime;
            quadRenderer.sharedMaterial = inverted ? invertedMaterial : redMaterial;
            float alpha = time < InvertedTime + RedTime ? 1f : 1f - (time - InvertedTime - RedTime) / FadeTime;
            // A slight zoom-in punch
            transform.localScale *= 1f + time * 0.6f;
            block.Clear();
            Color c = new(1, 1, 1, Mathf.Clamp01(alpha));
            block.SetColor("_BaseColor", c);
            block.SetColor("_Color", c);
            quadRenderer.SetPropertyBlock(block);
        }
    }
}
