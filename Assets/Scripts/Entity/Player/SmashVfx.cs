using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Smash Bros visual effects made at runtime (no assets needed): particle bursts (sparks, dust), shockwave rings,
    /// glows and beams, with generated soft textures, plus the game's own Bob-omb explosion.
    /// Used by MorePowerupsEffect (hits, KOs, recovery jump, ledge grab) and BobombAnimator (bigger Mega explosion).
    /// </summary>
    public static class SmashVfx {

        private const int SortingOrder = 60;      // above the stage and the players
        private static Texture2D softTexture, ringTexture, beamTexture, starTexture, impactTexture, impactInvertedTexture;
        private static readonly Dictionary<(Texture, bool), Material> materials = new();
        private static GameObject explosionPrefab;
        private static bool explosionLoaded;

        //---Effects

        /// <summary>
        /// Particles flying from a point. Direction: angle (degrees) +- spread; 360 spread = all around.
        /// </summary>
        public static void Burst(Vector3 position, int count, Color colorA, Color colorB, float speedMin, float speedMax,
            float sizeMin, float sizeMax, float lifeMin, float lifeMax, float angle = 0, float spread = 360,
            bool stretched = false, float gravity = 0, float drag = 0.1f, bool additive = true, bool stars = false, Vector3 alongLine = default) {

            GameObject go = new("SmashBurst");
            go.transform.position = position;
            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.gravityModifier = gravity;
            main.maxParticles = Mathf.Max(count, 1);
            main.startSpeed = 0;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            Gradient fade = new();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0.9f, 0.4f), new GradientAlphaKey(0, 1) });
            colorOverLifetime.color = fade;

            var sizeOverLifetime = ps.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            sizeOverLifetime.size = stars
                // Twinkle: pops, shrinks, flashes again, vanishes
                ? new ParticleSystem.MinMaxCurve(1, new AnimationCurve(new Keyframe(0, 0.2f), new Keyframe(0.15f, 1.2f), new Keyframe(0.4f, 0.5f),
                    new Keyframe(0.6f, 1f), new Keyframe(1, 0)))
                : new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, 1, 1, 0.25f));
            if (stars) {
                var rotation = ps.rotationOverLifetime;
                rotation.enabled = true;
                rotation.z = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f);
            }

            if (drag > 0) {
                var limit = ps.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.limit = 0;
                limit.dampen = drag;
            }

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = GetMaterial(stars ? GetStarTexture() : GetSoftTexture(), additive);
            renderer.sortingOrder = SortingOrder;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (stretched) {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.035f;
                renderer.lengthScale = 1.2f;
            } else {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }

            ps.Play();
            for (int i = 0; i < count; i++) {
                float a = (angle + Random.Range(-spread * 0.5f, spread * 0.5f)) * Mathf.Deg2Rad;
                ParticleSystem.EmitParams p = new() {
                    position = position + alongLine * Random.value,
                    rotation = stars ? Random.Range(0f, 360f) : 0,
                    applyShapeToPosition = false,
                    velocity = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0) * Random.Range(speedMin, speedMax),
                    startSize = Random.Range(sizeMin, sizeMax),
                    startLifetime = Random.Range(lifeMin, lifeMax),
                    startColor = Color.Lerp(colorA, colorB, Random.value),
                };
                ps.Emit(p, 1);
            }
            Object.Destroy(go, lifeMax + 0.3f);
        }

        /// <summary>Expanding shockwave ring.</summary>
        public static void Ring(Vector3 position, Color color, float fromSize, float toSize, float duration, float squashY = 1f) {
            Quad("SmashRing", GetRingTexture(), true, position, 0, color,
                new Vector3(fromSize, fromSize * squashY, 1), new Vector3(toSize, toSize * squashY, 1), duration);
        }

        /// <summary>Soft round glow that pops and fades.</summary>
        public static void Glow(Vector3 position, Color color, float fromSize, float toSize, float duration) {
            Quad("SmashGlow", GetSoftTexture(), true, position, 0, color,
                new Vector3(fromSize, fromSize, 1), new Vector3(toSize, toSize, 1), duration);
        }

        /// <summary>Glowing beam starting at 'from', going 'length' along 'direction', thinning out.</summary>
        public static void Beam(Vector3 from, Vector3 direction, float length, float width, Color color, float duration) {
            direction.z = 0;
            direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.up;
            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            Quad("SmashBeam", GetSoftTexture(), true, from + direction * (length * 0.5f), angle, color,
                new Vector3(length, width, 1), new Vector3(length * 1.15f, width * 0.05f, 1), duration);
        }

        /// <summary>
        /// KO blast: a pillar of light shooting from 'origin' along 'direction' (toward the stage), made of a wide
        /// colored glow, a brighter inner beam and a white core; spiral rings travelling up the pillar; crystal shards
        /// and twinkling stars around it.
        /// </summary>
        public static void Pillar(Vector3 origin, Vector3 direction, Color main, Color accent, float length = 16f) {
            direction.z = 0;
            direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.up;
            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            Vector3 center = origin + direction * (length * 0.5f);

            // Pillar layers: appear fast (fade in), stretch out, then thin out
            Quad("SmashPillarGlow", GetSoftTexture(), true, center, angle, new Color(main.r, main.g, main.b, 0.75f),
                new Vector3(length * 0.6f, 4.2f, 1), new Vector3(length * 1.1f, 0.4f, 1), 0.9f, fadeIn: 0.08f);
            Quad("SmashPillar", GetBeamTexture(), true, center, angle, new Color(main.r, main.g, main.b, 1f),
                new Vector3(length * 0.7f, 2.2f, 1), new Vector3(length * 1.15f, 0.15f, 1), 0.8f, fadeIn: 0.06f);
            Quad("SmashPillarAccent", GetBeamTexture(), true, center + Perpendicular(direction) * 0.35f, angle, new Color(accent.r, accent.g, accent.b, 0.9f),
                new Vector3(length * 0.65f, 0.6f, 1), new Vector3(length * 1.1f, 0.05f, 1), 0.65f, fadeIn: 0.08f);
            Quad("SmashPillarCore", GetBeamTexture(), true, center, angle, Color.white,
                new Vector3(length * 0.75f, 0.9f, 1), new Vector3(length * 1.2f, 0.04f, 1), 0.6f, fadeIn: 0.05f);

            // Base: flash + flat shockwaves (ellipses across the pillar)
            Glow(origin, Color.white, 1f, 5f, 0.3f);
            for (int i = 0; i < 2; i++) {
                Quad("SmashPillarBaseRing", GetRingTexture(), true, origin, angle, i == 0 ? main : accent,
                    new Vector3(0.6f, 1.6f, 1), new Vector3(2.4f, 7f + i * 2f, 1), 0.45f + i * 0.15f, delay: i * 0.06f);
            }

            // Spiral rings climbing the pillar, spinning and widening
            for (int i = 0; i < 5; i++) {
                float from = 1f + i * 1.6f;
                Vector3 start = origin + direction * from;
                Vector3 end = origin + direction * (from + 4f);
                Color c = Color.Lerp(main, accent, i % 2 == 0 ? 0.2f : 0.8f);
                Quad("SmashPillarSpiral", GetRingTexture(), true, start, angle, c,
                    new Vector3(0.5f, 2.2f, 1), new Vector3(0.9f, 4.2f, 1), 0.55f, moveTo: end, spin: 0, delay: i * 0.05f, fadeIn: 0.15f);
            }

            // Crystal shards shooting along the pillar, and twinkling stars around it
            Burst(origin, 14, main, accent, 10, 22, 0.14f, 0.24f, 0.3f, 0.6f, angle, 18, stretched: true, drag: 0.08f,
                alongLine: direction * 2f);
            Burst(origin, 22, Color.white, Color.Lerp(main, Color.white, 0.5f), 0.5f, 3f, 0.35f, 0.75f, 0.6f, 1.1f, angle, 360,
                drag: 0.3f, stars: true, alongLine: direction * (length * 0.7f));
        }

        private static Vector3 Perpendicular(Vector3 d) => new(-d.y, d.x, 0);

        /// <summary>The game's Bob-omb explosion (smoke, sparks, flash), scaled.</summary>
        public static GameObject Explosion(Vector3 position, float scale) {
            if (!explosionLoaded) {
                explosionLoaded = true;
                explosionPrefab = Resources.Load<GameObject>("Particle/Explosion");
            }
            if (!explosionPrefab) {
                return null;
            }
            GameObject explosion = Object.Instantiate(explosionPrefab, position, Quaternion.identity);
            ScaleParticles(explosion, scale);
            return explosion;
        }

        /// <summary>
        /// Scales a particle effect. Its particle systems use the "Local" scaling mode (each one only follows its
        /// own scale), so scaling the root alone does nothing: switch them to "Hierarchy" first.
        /// </summary>
        public static void ScaleParticles(GameObject root, float scale) {
            if (!root || Mathf.Approximately(scale, 1f)) {
                return;
            }
            foreach (ParticleSystem ps in root.GetComponentsInChildren<ParticleSystem>(true)) {
                var main = ps.main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            }
            root.transform.localScale *= scale;
        }

        //---Internals

        public static void Quad(string name, Texture texture, bool additive, Vector3 position, float angle, Color color,
            Vector3 fromScale, Vector3 toScale, float duration, Vector3? moveTo = null, float spin = 0, float delay = 0, float fadeIn = 0) {

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Object.Destroy(go.GetComponent<Collider>());
            MeshRenderer r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = GetMaterial(texture, additive);
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortingOrder = SortingOrder;
            if (additive) {
                // Above white when the post-processing (HDR bloom) is on: the effect glows
                float boost = NSMB.Cameras.GameVisualFx.EffectBoost;
                color = new Color(color.r * boost, color.g * boost, color.b * boost, color.a);
            }
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0, 0, angle));
            SmashFx.Create(go.transform, r, color, fromScale, toScale, duration, moveTo, spin, delay, fadeIn);
        }

        public static Material GetMaterial(Texture texture, bool additive) {
            if (materials.TryGetValue((texture, additive), out Material cached) && cached) {
                return cached;
            }
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("Sprites/Default");
            Material m = new(shader) { name = additive ? "SmashVfxAdditive" : "SmashVfxAlpha" };
            if (m.HasProperty("_BaseMap")) {
                m.SetTexture("_BaseMap", texture);
            }
            if (m.HasProperty("_MainTex")) {
                m.SetTexture("_MainTex", texture);
            }
            if (m.HasProperty("_Surface")) {
                m.SetFloat("_Surface", 1);
                m.SetFloat("_Blend", additive ? 2 : 0);
                m.SetFloat("_SrcBlend", (float) BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float) (additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
                m.SetFloat("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            if (m.HasProperty("_Cull")) {
                m.SetFloat("_Cull", (float) CullMode.Off);
            }
            m.renderQueue = (int) RenderQueue.Transparent;
            materials[(texture, additive)] = m;
            return m;
        }

        /// <summary>Soft round dot: white, alpha fading from the middle to the edge.</summary>
        public static Texture2D GetSoftTexture() {
            if (softTexture) {
                return softTexture;
            }
            softTexture = MakeTexture(64, r => {
                float a = Mathf.Clamp01(1f - r);
                return a * a;
            });
            return softTexture;
        }

        /// <summary>Thin soft ring.</summary>
        public static Texture2D GetRingTexture() {
            if (ringTexture) {
                return ringTexture;
            }
            ringTexture = MakeTexture(128, r => {
                float d = Mathf.Abs(r - 0.82f) / 0.14f;
                return Mathf.Clamp01(1f - d * d);
            });
            return ringTexture;
        }

        /// <summary>Beam: bright along its length, soft across, fading at both ends.</summary>
        private static Texture2D GetBeamTexture() {
            if (beamTexture) {
                return beamTexture;
            }
            const int w = 128, h = 64;
            beamTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SmashBeam" };
            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                float across = Mathf.Abs(y / (h - 1f) * 2f - 1f);           // 0 middle, 1 edge
                float a1 = Mathf.Pow(1f - across, 2.2f);
                for (int x = 0; x < w; x++) {
                    float along = x / (w - 1f);
                    float ends = Mathf.SmoothStep(0, 1, along / 0.12f) * Mathf.SmoothStep(0, 1, (1f - along) / 0.35f);
                    pixels[y * w + x] = new Color32(255, 255, 255, (byte) Mathf.RoundToInt(a1 * ends * 255));
                }
            }
            beamTexture.SetPixels32(pixels);
            beamTexture.Apply(false, true);
            return beamTexture;
        }

        /// <summary>Four-pointed twinkle star with a glow in the middle.</summary>
        public static Texture2D GetStarTexture() {
            if (starTexture) {
                return starTexture;
            }
            const int size = 64;
            starTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SmashStar" };
            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    float dx = Mathf.Abs(x - half) / half, dy = Mathf.Abs(y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float glow = Mathf.Pow(Mathf.Clamp01(1f - r * 2.2f), 2);
                    float rays = Mathf.Clamp01(1f - dx * 18f) * Mathf.Pow(Mathf.Clamp01(1f - dy), 3)
                        + Mathf.Clamp01(1f - dy * 18f) * Mathf.Pow(Mathf.Clamp01(1f - dx), 3);
                    float diag = Mathf.Clamp01(1f - Mathf.Abs(dx - dy) * 10f) * Mathf.Pow(Mathf.Clamp01(1f - r * 1.6f), 3) * 0.5f;
                    float a = Mathf.Clamp01(glow + rays + diag);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte) Mathf.RoundToInt(a * 255));
                }
            }
            starTexture.SetPixels32(pixels);
            starTexture.Apply(false, true);
            return starTexture;
        }

        /// <summary>
        /// Impact frame: radial speed lines and lightning bolts around a see-through center. Red / orange / white,
        /// or black lines on white (inverted) for the first flash.
        /// </summary>
        public static Texture2D GetImpactTexture(bool inverted) {
            if (inverted ? impactInvertedTexture : impactTexture) {
                return inverted ? impactInvertedTexture : impactTexture;
            }
            const int size = 512;
            const int bins = 720;
            System.Random rng = new(1234);
            float[] lines = new float[bins];
            for (int i = 0; i < bins; i++) {
                lines[i] = (float) rng.NextDouble();
            }
            // Smooth a little, then sharpen into streaks
            float[] streaks = new float[bins];
            for (int i = 0; i < bins; i++) {
                float v = lines[i] * 0.5f + lines[(i + 1) % bins] * 0.25f + lines[(i + bins - 1) % bins] * 0.25f;
                streaks[i] = Mathf.Pow(v, 3.5f) * 2.2f;
            }

            // Lightning bolts: jagged paths from near the center outward
            float[] bolt = new float[size * size];
            for (int b = 0; b < 7; b++) {
                float a = (float) rng.NextDouble() * Mathf.PI * 2;
                float r = 0.12f;
                while (r < 1.05f) {
                    a += ((float) rng.NextDouble() - 0.5f) * 0.25f;
                    float nr = r + 0.015f;
                    Vector2 p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r * 0.5f;
                    int cx = Mathf.RoundToInt((p.x + 0.5f) * (size - 1)), cy = Mathf.RoundToInt((p.y + 0.5f) * (size - 1));
                    int thick = r < 0.4f ? 2 : 1;
                    for (int oy = -thick - 2; oy <= thick + 2; oy++) {
                        for (int ox = -thick - 2; ox <= thick + 2; ox++) {
                            int px = cx + ox, py = cy + oy;
                            if (px < 0 || py < 0 || px >= size || py >= size) {
                                continue;
                            }
                            float d = Mathf.Sqrt(ox * ox + oy * oy);
                            float v = d <= thick ? 1f : Mathf.Clamp01(1f - (d - thick) / 2.5f) * 0.6f;
                            bolt[py * size + px] = Mathf.Max(bolt[py * size + px], v);
                        }
                    }
                    r = nr;
                }
            }

            Texture2D tex = new(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SmashImpact" };
            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    float dx = (x - half) / half, dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = (Mathf.Atan2(dy, dx) / (Mathf.PI * 2) + 1f) % 1f;
                    float streak = streaks[Mathf.Clamp((int) (ang * bins), 0, bins - 1)];
                    // Streaks start some distance from the center and get stronger outward
                    float line = Mathf.Clamp01(streak * Mathf.SmoothStep(0.08f, 0.45f, r));
                    float lightning = bolt[y * size + x];
                    // See-through center (the hit itself), opaque around it
                    float alpha = Mathf.SmoothStep(0.05f, 0.2f, r);

                    Color c;
                    if (inverted) {
                        float ink = Mathf.Clamp01(line * 1.3f + lightning);
                        c = Color.Lerp(Color.white, Color.black, ink);
                    } else {
                        Color baseColor = Color.Lerp(new Color(0.18f, 0f, 0.02f), new Color(0.75f, 0.04f, 0.04f), Mathf.SmoothStep(0.1f, 0.7f, r));
                        Color hot = Color.Lerp(new Color(1f, 0.45f, 0.15f), new Color(1f, 0.95f, 0.8f), line);
                        c = Color.Lerp(baseColor, hot, Mathf.Clamp01(line * 1.2f));
                        c = Color.Lerp(c, new Color(1f, 0.97f, 0.9f), lightning);
                    }
                    c.a = alpha;
                    pixels[y * size + x] = c;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            if (inverted) {
                impactInvertedTexture = tex;
            } else {
                impactTexture = tex;
            }
            return tex;
        }

        private static Texture2D impactStarTexture, slashTexture, speedLinesTexture;

        /// <summary>
        /// Comic "impact star": a spiky burst with sharp uneven points, white core, yellow, then orange-red points and a
        /// dark red edge.
        /// </summary>
        public static Texture2D GetImpactStarTexture() {
            if (impactStarTexture) {
                return impactStarTexture;
            }
            const int size = 256;
            System.Random rng = new(777);
            const int spikes = 15;
            float[] spikeAngle = new float[spikes], spikeLength = new float[spikes], spikeWidth = new float[spikes];
            for (int i = 0; i < spikes; i++) {
                spikeAngle[i] = (i + (float) rng.NextDouble() * 0.6f) / spikes * Mathf.PI * 2;
                spikeLength[i] = 0.55f + (float) rng.NextDouble() * 0.45f;
                spikeWidth[i] = 0.16f + (float) rng.NextDouble() * 0.14f;
            }
            impactStarTexture = MakeColorTexture(size, (dx, dy) => {
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Atan2(dy, dx);
                float edge = 0.3f;
                for (int i = 0; i < spikes; i++) {
                    float d = Mathf.Abs(Mathf.DeltaAngle(a * Mathf.Rad2Deg, spikeAngle[i] * Mathf.Rad2Deg)) * Mathf.Deg2Rad;
                    float s = Mathf.Clamp01(1f - d / spikeWidth[i]);
                    edge = Mathf.Max(edge, 0.3f + (spikeLength[i] - 0.3f) * s * s);
                }
                if (r > edge) {
                    return new Color(0, 0, 0, 0);
                }
                float t = r / edge;
                Color c = t < 0.45f ? Color.white
                    : t < 0.7f ? Color.Lerp(Color.white, new Color(1f, 0.92f, 0.25f), (t - 0.45f) / 0.25f)
                    : t < 0.9f ? Color.Lerp(new Color(1f, 0.92f, 0.25f), new Color(1f, 0.3f, 0.08f), (t - 0.7f) / 0.2f)
                    : new Color(0.55f, 0.03f, 0.03f);
                c.a = Mathf.Clamp01((edge - r) * size * 0.5f); // anti-aliased edge
                return c;
            });
            return impactStarTexture;
        }

        /// <summary>Flaming swing crescent: white leading edge, then yellow, orange and red, tapered ends. Bulges toward -X.</summary>
        public static Texture2D GetSlashTexture() {
            if (slashTexture) {
                return slashTexture;
            }
            slashTexture = MakeColorTexture(256, (dx, dy) => {
                // Between an outer circle and an inner circle shifted toward +X
                float outer = Mathf.Sqrt(dx * dx + dy * dy);
                float inner = Mathf.Sqrt((dx - 0.32f) * (dx - 0.32f) + dy * dy);
                const float outerR = 0.95f, innerR = 0.8f;
                if (outer > outerR || inner < innerR) {
                    return new Color(0, 0, 0, 0);
                }
                float fromLead = Mathf.Clamp01((outerR - outer) / 0.3f); // 0 at the leading (outer) edge
                Color c = fromLead < 0.2f ? Color.white
                    : fromLead < 0.5f ? Color.Lerp(Color.white, new Color(1f, 0.9f, 0.3f), (fromLead - 0.2f) / 0.3f)
                    : Color.Lerp(new Color(1f, 0.6f, 0.15f), new Color(0.9f, 0.1f, 0.05f), (fromLead - 0.5f) / 0.5f);
                float ends = Mathf.Clamp01((0.95f - Mathf.Abs(dy)) / 0.5f); // tapered tips
                float aa = Mathf.Clamp01(Mathf.Min(outerR - outer, inner - innerR) * 128f); // anti-aliased edges
                c.a = aa * Mathf.SmoothStep(0, 1, ends);
                return c;
            });
            return slashTexture;
        }

        /// <summary>White radial speed lines (alpha), see-through center, stronger outward.</summary>
        public static Texture2D GetSpeedLinesTexture() {
            if (speedLinesTexture) {
                return speedLinesTexture;
            }
            const int bins = 540;
            System.Random rng = new(4321);
            float[] lines = new float[bins];
            for (int i = 0; i < bins; i++) {
                lines[i] = Mathf.Pow((float) rng.NextDouble(), 7f) * 1.6f;
            }
            float[] start = new float[bins];
            for (int i = 0; i < bins; i++) {
                start[i] = 0.25f + (float) rng.NextDouble() * 0.35f; // each line starts at a different distance
            }
            speedLinesTexture = MakeColorTexture(512, (dx, dy) => {
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ang = (Mathf.Atan2(dy, dx) / (Mathf.PI * 2) + 1f) % 1f;
                int i = Mathf.Clamp((int) (ang * bins), 0, bins - 1);
                float a = Mathf.Clamp01(lines[i] * Mathf.SmoothStep(start[i], start[i] + 0.25f, r));
                return new Color(1, 1, 1, a);
            });
            return speedLinesTexture;
        }

        /// <summary>Texture from a color function of the position (-1..1 on both axes).</summary>
        private static Texture2D MakeColorTexture(int size, System.Func<float, float, Color> color) {
            Texture2D tex = new(size, size, TextureFormat.RGBA32, false) {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "SmashVfx",
            };
            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    pixels[y * size + x] = color((x - half) / half, (y - half) / half);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeTexture(int size, System.Func<float, float> alphaFromRadius) {
            Texture2D tex = new(size, size, TextureFormat.RGBA32, false) {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "SmashVfx",
            };
            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    float r = Mathf.Sqrt((x - half) * (x - half) + (y - half) * (y - half)) / half;
                    byte a = (byte) Mathf.RoundToInt(Mathf.Clamp01(alphaFromRadius(r)) * 255);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }
    }
}
