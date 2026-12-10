using NSMB.Entities.Player;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace NSMB.Cameras {
    /// <summary>
    /// "Shader pack" look for the whole game, built at runtime (no scene / prefab changes):
    ///  - color grading: warmer light, vivid colors, shadows tinted (violet, blue...) and highlights golden;
    ///  - bloom on the bright areas (sky, light, effects) for a soft glowing haze;
    ///  - an atmosphere layer on each game camera: light haze from the top, shadow toward the bottom, and slanted
    ///    light rays that sway slowly (god rays);
    ///  - one mood per stage theme (beach / sky golden, jungle green, volcano red, snow cold, ghost house night);
    ///  - "shock" pulses (chromatic aberration + lens distortion) on big hits and KOs, see Pulse().
    /// F9 turns it on / off (saved). Off on the "Very Low" quality level.
    /// </summary>
    [DefaultExecutionOrder(1000)] // after the cameras moved / the scroll camera got toggled
    public class GameVisualFx : MonoBehaviour {

        private const string PrefKey = "MvLO_PostFx";
        private const float HdrEffectBoost = 2f; // brightness multiplier of the additive hit effects (they glow more)
        private const float ColorStrength = 0.55f; // overall strength of the color grading (lower = closer to the original colors)

        //---Moods
        private struct Mood {
            public float Temperature, Tint, Saturation, Contrast, Exposure;
            public Color Filter, SplitShadows, SplitHighlights;
            public float BloomIntensity, BloomThreshold;
            public Color BloomTint;
            public Color Haze, Shadow; // alpha = strength
            public Color GodLight, GodShade; // god rays blocked by the stage (alpha = strength)
            public float SunX; // sun position across the stage, 0..1
            public bool NoGodRays;
            public float Vignette;
            public Color VignetteColor;
        }

        private static readonly Mood Golden = new() {
            Temperature = 22, Tint = 6, Saturation = 15, Contrast = 15, Exposure = 0.12f,
            Filter = new Color(1f, 0.97f, 0.92f), SplitShadows = new Color(0.42f, 0.32f, 0.75f), SplitHighlights = new Color(1f, 0.82f, 0.5f),
            BloomIntensity = 0.75f, BloomThreshold = 0.8f, BloomTint = new Color(1f, 0.9f, 0.75f),
            Haze = new Color(1f, 0.85f, 0.6f, 0.22f), Shadow = new Color(0.18f, 0.08f, 0.3f, 0.18f), GodLight = new Color(1f, 0.88f, 0.6f, 0.3f), GodShade = new Color(0.15f, 0.06f, 0.25f, 0.26f),
            SunX = 0.35f, Vignette = 0.18f, VignetteColor = new Color(0.12f, 0.03f, 0.15f),
        };
        private static readonly Mood Jungle = new() {
            Temperature = 10, Tint = -6, Saturation = 20, Contrast = 15, Exposure = 0.1f,
            Filter = new Color(0.97f, 1f, 0.9f), SplitShadows = new Color(0.2f, 0.35f, 0.45f), SplitHighlights = new Color(1f, 0.9f, 0.5f),
            BloomIntensity = 0.7f, BloomThreshold = 0.8f, BloomTint = new Color(0.95f, 1f, 0.75f),
            Haze = new Color(0.9f, 1f, 0.6f, 0.18f), Shadow = new Color(0.03f, 0.14f, 0.1f, 0.2f), GodLight = new Color(0.95f, 1f, 0.65f, 0.32f), GodShade = new Color(0.02f, 0.12f, 0.08f, 0.3f),
            SunX = 0.6f, Vignette = 0.2f, VignetteColor = new Color(0.02f, 0.08f, 0.05f),
        };
        private static readonly Mood Volcano = new() {
            Temperature = 35, Tint = 10, Saturation = 18, Contrast = 18, Exposure = 0.1f,
            Filter = new Color(1f, 0.9f, 0.82f), SplitShadows = new Color(0.45f, 0.1f, 0.2f), SplitHighlights = new Color(1f, 0.6f, 0.25f),
            BloomIntensity = 1f, BloomThreshold = 0.75f, BloomTint = new Color(1f, 0.7f, 0.45f),
            Haze = new Color(1f, 0.45f, 0.15f, 0.2f), Shadow = new Color(0.2f, 0.02f, 0.05f, 0.2f), GodLight = new Color(1f, 0.5f, 0.2f, 0.26f), GodShade = new Color(0.2f, 0.02f, 0.04f, 0.28f),
            SunX = 0.7f, Vignette = 0.22f, VignetteColor = new Color(0.15f, 0.02f, 0.02f),
        };
        private static readonly Mood Snow = new() {
            Temperature = -25, Tint = 0, Saturation = 8, Contrast = 10, Exposure = 0.12f,
            Filter = new Color(0.9f, 0.96f, 1f), SplitShadows = new Color(0.3f, 0.4f, 0.75f), SplitHighlights = new Color(0.85f, 0.95f, 1f),
            BloomIntensity = 0.85f, BloomThreshold = 0.78f, BloomTint = new Color(0.85f, 0.95f, 1f),
            Haze = new Color(0.75f, 0.9f, 1f, 0.22f), Shadow = new Color(0.05f, 0.1f, 0.25f, 0.15f), GodLight = new Color(0.8f, 0.95f, 1f, 0.3f), GodShade = new Color(0.05f, 0.1f, 0.28f, 0.24f),
            SunX = 0.3f, Vignette = 0.16f, VignetteColor = new Color(0.03f, 0.06f, 0.15f),
        };
        private static readonly Mood Night = new() {
            Temperature = -10, Tint = 12, Saturation = 5, Contrast = 8, Exposure = 0.25f,
            Filter = new Color(0.97f, 0.96f, 1f), SplitShadows = new Color(0.35f, 0.2f, 0.6f), SplitHighlights = new Color(0.8f, 0.85f, 1f),
            BloomIntensity = 0.9f, BloomThreshold = 0.75f, BloomTint = new Color(0.8f, 0.75f, 1f),
            Haze = new Color(0.6f, 0.5f, 0.95f, 0.16f), Shadow = new Color(0.08f, 0.02f, 0.15f, 0.15f), GodLight = new Color(0.75f, 0.75f, 1f, 0.28f), GodShade = new Color(0.06f, 0.02f, 0.14f, 0.2f),
            SunX = 0.5f, Vignette = 0.2f, VignetteColor = new Color(0.05f, 0.01f, 0.1f),
        };

        private static readonly Mood Sewer = new() {
            Temperature = -12, Tint = -14, Saturation = -5, Contrast = 10, Exposure = 0.15f,
            Filter = new Color(0.9f, 1f, 0.93f), SplitShadows = new Color(0.15f, 0.4f, 0.3f), SplitHighlights = new Color(0.8f, 1f, 0.8f),
            BloomIntensity = 0.6f, BloomThreshold = 0.85f, BloomTint = new Color(0.75f, 1f, 0.8f),
            Haze = new Color(0.55f, 0.85f, 0.6f, 0.1f), Shadow = new Color(0.05f, 0.2f, 0.12f, 0.22f), GodLight = new Color(0.7f, 1f, 0.75f, 0.18f), GodShade = new Color(0.02f, 0.12f, 0.08f, 0.2f),
            SunX = 0.5f, Vignette = 0.22f, VignetteColor = new Color(0.01f, 0.08f, 0.04f),
        };

        /// <summary>Mood of a scene, from its name (stage theme).</summary>
        private static Mood MoodForScene(string scene) {
            string s = scene.ToLowerInvariant();
            if (s.Contains("pipes")) {
                return Sewer; // light only comes through the gaps (covered level: no visible sun)
            }
            if (s.Contains("volcano") || s.Contains("lava") || s == "smash_bros") {
                return Volcano;
            }
            if (s.Contains("snow") || s.Contains("ice")) {
                return Snow;
            }
            if (s.Contains("ghost") || s.Contains("castle") || s.Contains("brick") || s.Contains("underground") || s.Contains("bonus") || s.Contains("goon") || s == "smash_bros4") {
                return Night;
            }
            if (s.Contains("jungle") || s.Contains("arena") || s.Contains("mma") || s == "smash_bros3") {
                return Jungle;
            }
            Mood mood = Golden;
            if (s.Contains("menu") || s.Contains("intro")) {
                mood.NoGodRays = true; // menus: just the colors
                mood.Haze.a *= 0.5f;
                mood.Shadow.a *= 0.5f;
            }
            return mood;
        }

        //---Static
        private static GameVisualFx instance;
        private static float pulse;

        /// <summary>Post-processing on: hit effects can be pushed above white to glow.</summary>
        public static bool Active => instance && instance.applied;

        /// <summary>Multiplier for additive effect colors (1 when the post-processing is off).</summary>
        public static float EffectBoost => Active ? HdrEffectBoost : 1f;

        /// <summary>A short "shock": chromatic aberration + lens distortion, strength 0..1.</summary>
        public static void Pulse(float strength) {
            pulse = Mathf.Max(pulse, Mathf.Clamp01(strength));
        }

        //---Private
        private Volume volume;
        private Bloom bloom;
        private ColorAdjustments color;
        private WhiteBalance whiteBalance;
        private SplitToning splitToning;
        private ShadowsMidtonesHighlights shadowsMidtones;
        private Vignette vignette;
        private ChromaticAberration chromatic;
        private LensDistortion distortion;
        private bool enabledByUser = true, applied;
        private float nextCameraSearch;
        private Mood mood = Golden;
        private GodRays godRays;
        private ImmersionFx immersion;
        private readonly Dictionary<Camera, AtmosphereLayer> layers = new();
        private readonly List<Camera> deadCameras = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init() {
            if (instance) {
                return;
            }
            GameObject root = new("GameVisualFx");
            DontDestroyOnLoad(root);
            instance = root.AddComponent<GameVisualFx>();
            instance.Build();
            // Named handlers, removed first: "Reload Domain" is off, statics survive between Play sessions
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            SceneManager.activeSceneChanged += OnActiveSceneChanged;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            instance.ApplyMood(MoodForScene(SceneManager.GetActiveScene().name));
        }

        private static void OnActiveSceneChanged(Scene previous, Scene scene) {
            if (instance) {
                instance.ApplyMood(MoodForScene(scene.name));
            }
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
            if (instance) {
                instance.ApplyMood(MoodForScene(SceneManager.GetActiveScene().name));
            }
        }

        private void Build() {
            enabledByUser = PlayerPrefs.GetInt(PrefKey, 1) == 1;

            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "GameVisualFx";
            bloom = profile.Add<Bloom>(true);
            bloom.scatter.Override(0.75f);
            bloom.highQualityFiltering.Override(false);
            color = profile.Add<ColorAdjustments>(true);
            whiteBalance = profile.Add<WhiteBalance>(true);
            splitToning = profile.Add<SplitToning>(true);
            splitToning.balance.Override(-10);
            shadowsMidtones = profile.Add<ShadowsMidtonesHighlights>(true);
            vignette = profile.Add<Vignette>(true);
            vignette.smoothness.Override(0.45f);
            chromatic = profile.Add<ChromaticAberration>(true);
            chromatic.intensity.Override(0);
            distortion = profile.Add<LensDistortion>(true);
            distortion.intensity.Override(0);
            distortion.scale.Override(1);

            volume = gameObject.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 50;
            volume.sharedProfile = profile;

            godRays = GodRays.Create(transform);
            immersion = ImmersionFx.Create(transform);
        }

        private void ApplyMood(Mood newMood) {
            mood = newMood;
            // Overall strength of the color grading (1 = full mood, 0 = original colors)
            float k = ColorStrength;
            Color gray = new(0.5f, 0.5f, 0.5f);
            whiteBalance.temperature.Override(mood.Temperature * k);
            whiteBalance.tint.Override(mood.Tint * k);
            color.saturation.Override(mood.Saturation * k);
            color.contrast.Override(mood.Contrast * k);
            color.postExposure.Override(mood.Exposure * k);
            color.colorFilter.Override(Color.Lerp(Color.white, mood.Filter, k));
            splitToning.shadows.Override(Color.Lerp(gray, mood.SplitShadows, k));
            splitToning.highlights.Override(Color.Lerp(gray, mood.SplitHighlights, k));
            // Darker, tinted shadows (w = brightness offset)
            Color sh = Color.Lerp(Color.white, mood.Shadow, 0.35f * k);
            shadowsMidtones.shadows.Override(new Vector4(sh.r, sh.g, sh.b, 0f));
            bloom.intensity.Override(mood.BloomIntensity);
            bloom.threshold.Override(mood.BloomThreshold);
            bloom.tint.Override(mood.BloomTint);
            vignette.intensity.Override(mood.Vignette * k);
            vignette.color.Override(mood.VignetteColor);
            godRays.SetMood(mood.GodLight, mood.GodShade, mood.SunX);
            foreach (var layer in layers.Values) {
                layer.SetMood(mood);
            }
        }

        public void LateUpdate() {
            // F9: on / off
            if (Keyboard.current != null && Keyboard.current.f9Key.wasPressedThisFrame) {
                enabledByUser = !enabledByUser;
                PlayerPrefs.SetInt(PrefKey, enabledByUser ? 1 : 0);
                PlayerPrefs.Save();
            }

            bool wanted = enabledByUser && QualitySettings.GetQualityLevel() > 0;
            volume.weight = wanted ? 1 : 0;
            applied = wanted;

            // Post-processing + HDR: only on the LAST active camera of each stack. On looping levels an overlay
            // camera (the other side of the level) draws after the base camera: post-processing on the base one
            // would only cover half of the screen. URP applies it on the whole accumulated image of the last one.
            foreach (Camera cam in Camera.allCameras) {
                if (!cam.TryGetComponent(out UniversalAdditionalCameraData data) || data.renderType != CameraRenderType.Base) {
                    continue;
                }
                Camera host = StackHost(cam, data);
                SetPostProcessing(cam, wanted && host == cam);
                if (data.cameraStack != null) {
                    foreach (Camera overlay in data.cameraStack) {
                        if (overlay) {
                            SetPostProcessing(overlay, wanted && host == overlay);
                        }
                    }
                }
            }

            // Atmosphere layer (haze, shadow) on each game camera (looked up twice a second), drawn by the last
            // camera of its stack so it covers the whole screen
            if (Time.unscaledTime >= nextCameraSearch) {
                nextCameraSearch = Time.unscaledTime + 0.5f;
                foreach (CameraAnimator animator in FindObjectsByType<CameraAnimator>(FindObjectsSortMode.None)) {
                    if (animator.TryGetComponent(out Camera cam) && !layers.ContainsKey(cam)) {
                        var layer = AtmosphereLayer.Create(cam);
                        layer.SetMood(mood);
                        layers[cam] = layer;
                    }
                }
            }
            deadCameras.Clear();
            foreach (var pair in layers) {
                if (!pair.Key || !pair.Value) {
                    deadCameras.Add(pair.Key);
                } else {
                    pair.Value.gameObject.SetActive(wanted);
                    if (wanted) {
                        Camera host = pair.Key.TryGetComponent(out UniversalAdditionalCameraData data) ? StackHost(pair.Key, data) : pair.Key;
                        pair.Value.AttachTo(host);
                    }
                }
            }
            foreach (Camera cam in deadCameras) {
                if (layers.TryGetValue(cam, out var layer) && layer) {
                    Destroy(layer.gameObject);
                }
                layers.Remove(cam);
            }

            // God rays blocked by the stage blocks
            bool showRays = wanted && !mood.NoGodRays;
            if (godRays.gameObject.activeSelf != showRays) {
                godRays.gameObject.SetActive(showRays);
            }
            // Ambient particles, player shadows, dust, glows, lightning
            if (immersion.gameObject.activeSelf != showRays) {
                immersion.gameObject.SetActive(showRays);
            }

            // Shock pulse fades out quickly (unscaled: also during the slow motion)
            if (pulse > 0) {
                pulse = Mathf.Max(0, pulse - Time.unscaledDeltaTime * 3.5f);
            }
            float eased = pulse * pulse;
            chromatic.intensity.value = eased * 0.8f;
            distortion.intensity.value = -eased * 0.35f;
        }

        /// <summary>Last enabled camera of a base camera's stack (the one that draws last).</summary>
        internal static Camera StackHost(Camera baseCamera, UniversalAdditionalCameraData data) {
            Camera host = baseCamera;
            if (data.cameraStack != null) {
                foreach (Camera overlay in data.cameraStack) {
                    if (overlay && overlay.isActiveAndEnabled) {
                        host = overlay;
                    }
                }
            }
            return host;
        }

        private static void SetPostProcessing(Camera cam, bool on) {
            if (!cam.TryGetComponent(out UniversalAdditionalCameraData data)) {
                return;
            }
            if (data.renderPostProcessing != on) {
                data.renderPostProcessing = on;
            }
            if (on && !cam.allowHDR) {
                cam.allowHDR = true;
            }
        }

        /// <summary>
        /// Quads stuck in front of a camera: light haze at the top, shadow at the bottom.
        /// Drawn under the hit effects (sorting order) so those stay vivid.
        /// </summary>
        private class AtmosphereLayer : MonoBehaviour {

            private const int SortingOrder = 55;
            private static Texture2D topGradient, bottomGradient;

            private Camera cam;
            private MeshRenderer haze, shadow;
            private MaterialPropertyBlock block;
            private Mood mood;

            public static AtmosphereLayer Create(Camera cam) {
                GameObject root = new("Atmosphere");
                root.transform.SetParent(cam.transform, false);
                AtmosphereLayer layer = root.AddComponent<AtmosphereLayer>();
                layer.cam = cam;
                layer.block = new MaterialPropertyBlock();
                layer.haze = layer.Quad("Haze", GetTopGradient(), true);
                layer.shadow = layer.Quad("Shadow", GetBottomGradient(), false);
                return layer;
            }

            public void SetMood(Mood newMood) {
                mood = newMood;
            }

            /// <summary>Moves the layer in front of the camera that draws last (same view size).</summary>
            public void AttachTo(Camera host) {
                if (host && cam != host) {
                    cam = host;
                    transform.SetParent(host.transform, false);
                }
            }

            private MeshRenderer Quad(string name, Texture texture, bool additive) {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(go.GetComponent<Collider>());
                go.name = name;
                go.transform.SetParent(transform, false);
                MeshRenderer r = go.GetComponent<MeshRenderer>();
                r.sharedMaterial = SmashVfx.GetMaterial(texture, additive);
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.sortingOrder = SortingOrder;
                return r;
            }

            public void LateUpdate() {
                if (!cam || !cam.orthographic) {
                    return;
                }
                float height = cam.orthographicSize * 2;
                float width = height * cam.aspect;
                float distance = cam.nearClipPlane + 0.5f;
                transform.localPosition = new Vector3(0, 0, distance);
                transform.localRotation = Quaternion.identity;

                Place(haze, new Vector3(0, height * 0.2f, 0), new Vector3(width * 1.02f, height * 0.62f, 1), mood.Haze);
                Place(shadow, new Vector3(0, -height * 0.25f, 0), new Vector3(width * 1.02f, height * 0.52f, 1), mood.Shadow);
            }

            private void Place(MeshRenderer r, Vector3 localPosition, Vector3 scale, Color c) {
                r.transform.localPosition = localPosition;
                r.transform.localScale = scale;
                block.Clear();
                block.SetColor("_BaseColor", c);
                block.SetColor("_Color", c);
                r.SetPropertyBlock(block);
            }

            //---Textures (generated once)

            /// <summary>Strong at the top, fading to nothing at the bottom.</summary>
            private static Texture2D GetTopGradient() {
                return topGradient ? topGradient : topGradient = MakeTexture(4, 64, (u, v) => Mathf.Pow(v, 1.8f));
            }

            /// <summary>Strong at the bottom, fading to nothing at the top.</summary>
            private static Texture2D GetBottomGradient() {
                return bottomGradient ? bottomGradient : bottomGradient = MakeTexture(4, 64, (u, v) => Mathf.Pow(1 - v, 1.6f));
            }

            private static Texture2D MakeTexture(int w, int h, System.Func<float, float, float> alpha) {
                Texture2D tex = new(w, h, TextureFormat.RGBA32, false) {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    name = "Atmosphere",
                };
                Color32[] pixels = new Color32[w * h];
                for (int y = 0; y < h; y++) {
                    for (int x = 0; x < w; x++) {
                        float a = Mathf.Clamp01(alpha(x / (float) (w - 1), y / (float) (h - 1)));
                        pixels[y * w + x] = new Color32(255, 255, 255, (byte) Mathf.RoundToInt(a * 255));
                    }
                }
                tex.SetPixels32(pixels);
                tex.Apply(false, true);
                return tex;
            }
        }
    }
}
