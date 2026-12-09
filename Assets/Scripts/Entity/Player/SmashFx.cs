using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Short-lived Smash Bros effect (glow, ring, beam): grows from startScale to endScale while fading out (and
    /// optionally moving / spinning), then destroys itself. Created by SmashVfx.
    /// </summary>
    public class SmashFx : MonoBehaviour {

        private Renderer target;
        private MaterialPropertyBlock block;
        private Color color;
        private Vector3 startScale, endScale, startPosition, endPosition;
        private float duration, time, delay, spin, fadeInPortion;
        private bool moves;

        public static SmashFx Create(Transform t, Renderer renderer, Color color, Vector3 startScale, Vector3 endScale, float duration,
            Vector3? moveTo = null, float spin = 0, float delay = 0, float fadeInPortion = 0) {

            SmashFx fx = t.gameObject.AddComponent<SmashFx>();
            fx.target = renderer;
            fx.block = new MaterialPropertyBlock();
            fx.color = color;
            fx.startScale = startScale;
            fx.endScale = endScale;
            fx.duration = Mathf.Max(0.01f, duration);
            fx.startPosition = t.position;
            fx.endPosition = moveTo ?? t.position;
            fx.moves = moveTo.HasValue;
            fx.spin = spin;
            fx.delay = delay;
            fx.fadeInPortion = Mathf.Clamp(fadeInPortion, 0, 0.9f);
            if (renderer) {
                renderer.enabled = delay <= 0;
            }
            fx.Apply(0);
            return fx;
        }

        public void Update() {
            if (delay > 0) {
                delay -= Time.deltaTime;
                if (delay > 0) {
                    return;
                }
                if (target) {
                    target.enabled = true;
                }
            }
            time += Time.deltaTime;
            float p = time / duration;
            if (p >= 1) {
                Destroy(gameObject);
                return;
            }
            Apply(p);
        }

        private void Apply(float p) {
            float eased = 1f - (1f - p) * (1f - p);
            transform.localScale = Vector3.LerpUnclamped(startScale, endScale, eased);
            if (moves) {
                transform.position = Vector3.LerpUnclamped(startPosition, endPosition, eased);
            }
            if (spin != 0) {
                transform.Rotate(0, 0, spin * Time.deltaTime, Space.Self);
            }
            float alpha = fadeInPortion > 0 && p < fadeInPortion ? p / fadeInPortion : 1f - Mathf.Max(0, p - fadeInPortion) / (1f - fadeInPortion);
            Color c = color;
            c.a *= Mathf.Clamp01(alpha);
            block.Clear();
            block.SetColor("_BaseColor", c);
            block.SetColor("_Color", c);
            if (target) {
                target.SetPropertyBlock(block);
            }
        }
    }
}
