using NSMB.Entities.Player;
using NSMB.Utilities;
using Photon.Deterministic;
using Quantum;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace NSMB.Cameras {
    /// <summary>
    /// Immersion effects, view only (no effect on the game), built at runtime and cheap:
    ///  - ambient particles per stage theme around the camera (snow, embers, fine rain, gusts of air, pollen, sand);
    ///    nothing in the sewers and caves;
    /// - a dust puff when landing from a big fall, and small puffs while running on snow / sand;
    ///  - light: soft cloud shadows
    ///    drifting over the sunny stages;
    ///  - heat shimmer right above the lava, fading out with the height (HeatHaze);
    ///  - ghost house: faded Boos drifting behind the level, and lightning flashes.
    /// One particle system for the ambience, one for all the puffs, pooled sprites for the Boos.
    /// Owned by GameVisualFx: off with F9 / the lowest quality level, and in the menus.
    /// </summary>
    public unsafe class ImmersionFx : MonoBehaviour {

        private enum Theme { None, Grass, Sky, Beach, Jungle, Desert, Volcano, Snow, Ghost, Castle, Underground, Sewer }

        private const int AmbientOrder = -900;    // in front of the blocks (-1000), behind the players and objects
        private const int PuffOrder = -2;
        public static float LandingDustScale = 0.5f; // size of the landing dust (the triple jump one), 1 = original

        //---Private Variables
        private Theme theme = Theme.None;
        private string sceneName;
        private float nextSceneCheck, nextSearch;
        private Camera gameCamera;
        private QuantumEntityViewUpdater viewUpdater;
        private ParticleSystem ambient, puffs;
        private bool ambientOn;
        private readonly Dictionary<EntityRef, PlayerState> players = new();
        private readonly List<EntityRef> gone = new();
        private Image flash;
        private float nextLightning = 12, lightningTime = -1;

        private class PlayerState {
            public bool WasGrounded, WasTripleJump;
            public float LastVelocityY, NextStepPuff;
            public bool Seen;
        }

        public static ImmersionFx Create(Transform parent) {
            GameObject root = new("ImmersionFx");
            root.transform.SetParent(parent, false);
            var fx = root.AddComponent<ImmersionFx>();
            return fx;
        }

        public void OnDisable() {
            HideAll();
        }

        public void LateUpdate() {
            if (Time.unscaledTime >= nextSceneCheck) {
                nextSceneCheck = Time.unscaledTime + 1f;
                string active = SceneManager.GetActiveScene().name;
                string background = BackgroundNames();
                string key = active + "|" + background;
                if (key != sceneName) {
                    sceneName = key;
                    SetTheme(ThemeForBackground(background) ?? ThemeForScene(active));
                }
            }

            QuantumGame game = QuantumRunner.DefaultGame;
            Frame f = game?.Frames?.Predicted;
            if (theme == Theme.None || f == null || f.Map == null || !f.TryFindAsset(f.Map.UserAsset, out VersusStageData stage)) {
                HideAll();
                return;
            }

            if (Time.unscaledTime >= nextSearch || !gameCamera || !viewUpdater) {
                nextSearch = Time.unscaledTime + 1f;
                FindCamera();
                viewUpdater = FindFirstObjectByType<QuantumEntityViewUpdater>();
            }

            UpdateAmbient();
            UpdateHeat(f, stage);
            UpdateLights();
            UpdatePlayers(f, stage);
            UpdateBoos();
            UpdateLightning();
        }

        /// <summary>Heat shimmer above every lava area of the stage (none = off).</summary>
        private void UpdateHeat(Frame f, VersusStageData stage) {
            HeatHaze.ClearLavas();
            if (gameCamera) {
                foreach ((var entity, var liquid) in f.Unsafe.GetComponentBlockIterator<Liquid>()) {
                    if (liquid->LiquidType != LiquidType.Lava || !f.Unsafe.TryGetPointer(entity, out Transform2D* t)) {
                        continue;
                    }
                    float x = t->Position.X.AsFloat;
                    float half = liquid->WidthTiles * 0.25f; // centered, half a unit per tile
                    HeatHaze.AddLava(x - half, x + half, liquid->GetSurfaceHeight(t).AsFloat);
                }
                float halfHeight = gameCamera.orthographic ? gameCamera.orthographicSize : 4f;
                float wrap = stage.IsWrappingLevel ? (stage.StageWorldMax.X - stage.StageWorldMin.X).AsFloat : 0;
                HeatHaze.SetView(gameCamera.transform.position, new Vector2(halfHeight * gameCamera.aspect, halfHeight), wrap);
            }
            HeatHaze.SetActive(gameCamera && HeatHaze.LavaCount > 0);
        }

        private void HideAll() {
            HeatHaze.SetActive(false);
            foreach (var quad in lightQuads) {
                if (quad) {
                    quad.gameObject.SetActive(false);
                }
            }
            if (ambient && ambient.isPlaying) {
                ambient.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            foreach (var boo in boos) {
                boo.Renderer.enabled = false;
            }
            if (flash) {
                flash.enabled = false;
            }
        }

        private void FindCamera() {
            gameCamera = null;
            foreach (CameraAnimator animator in FindObjectsByType<CameraAnimator>(FindObjectsSortMode.None)) {
                if (animator.isActiveAndEnabled && animator.TryGetComponent(out Camera cam) && cam.isActiveAndEnabled) {
                    gameCamera = cam;
                    return;
                }
            }
            gameCamera = Camera.main;
        }

        // ---------------- Themes ----------------

        /// <summary>Names of the background images of the stage (lowercase), "" if there is none.</summary>
        private static string BackgroundNames() {
            var loop = NSMB.Background.BackgroundLoop.Instance;
            if (!loop || loop.gameObject.scene != SceneManager.GetActiveScene()) {
                return "";
            }
            var names = new System.Text.StringBuilder();
            foreach (SpriteRenderer sr in loop.GetComponentsInChildren<SpriteRenderer>(true)) {
                if (sr.sprite) {
                    string name = sr.sprite.name.ToLowerInvariant(); // (not the texture: packed into an atlas in builds)
                    if (names.Length == 0 || !names.ToString().Contains(name)) {
                        names.Append(name).Append(' ');
                    }
                }
            }
            return names.ToString();
        }

        /// <summary>Theme from the background images (the same art = the same ambience, whatever the stage name).</summary>
        private static Theme? ThemeForBackground(string bg) {
            if (string.IsNullOrEmpty(bg)) {
                return null;
            }
            if (bg.Contains("ghosthouse")) {
                return Theme.Ghost;
            }
            if (bg.Contains("volcano")) {
                return Theme.Volcano;
            }
            if (bg.Contains("snow")) {
                return Theme.Snow;
            }
            if (bg.Contains("desert")) {
                return Theme.Desert;
            }
            if (bg.Contains("cave")) {
                return Theme.Underground;
            }
            if (bg.Contains("pipe")) {
                return Theme.Sewer;
            }
            if (bg.Contains("castle")) {
                return Theme.Castle;
            }
            if (bg.Contains("beach")) {
                return Theme.Beach;
            }
            if (bg.Contains("jungle-bg")) { // (not "jungle-skylight": the beach maps use it too)
                return Theme.Jungle;
            }
            if (bg.Contains("sky-bg")) {
                return Theme.Sky;
            }
            if (bg.Contains("grass")) {
                return Theme.Grass;
            }
            return null;
        }

        private static Theme ThemeForScene(string scene) {
            string s = scene.ToLowerInvariant();
            if (s.Contains("menu") || s.Contains("intro") || s.Contains("loading")) {
                return Theme.None;
            }
            if (s.Contains("pipes")) {
                return Theme.Sewer;
            }
            if (s.Contains("volcano") || s.Contains("lava") || s == "smash_bros") {
                return Theme.Volcano;
            }
            if (s.Contains("snow") || s.Contains("ice") || s.Contains("mountain")) {
                return Theme.Snow;
            }
            if (s.Contains("ghost") || s == "smash_bros4") {
                return Theme.Ghost;
            }
            if (s.Contains("underground") || s.Contains("cave")) {
                return Theme.Underground;
            }
            if (s.Contains("castle") || s.Contains("brick") || s.Contains("goon") || s.Contains("bonus")) {
                return Theme.Castle;
            }
            if (s.Contains("desert")) {
                return Theme.Desert;
            }
            if (s.Contains("beach") || s.Contains("playa")) {
                return Theme.Beach;
            }
            if (s.Contains("jungle")) {
                return Theme.Jungle;
            }
            if (s.Contains("sky")) {
                return Theme.Sky;
            }
            return Theme.Grass;
        }

        private Color DustColor => theme switch {
            Theme.Snow => new Color(0.95f, 0.97f, 1f, 0.9f),
            Theme.Desert or Theme.Beach => new Color(0.95f, 0.85f, 0.6f, 0.85f),
            Theme.Volcano => new Color(0.35f, 0.3f, 0.3f, 0.8f),
            Theme.Ghost or Theme.Castle or Theme.Underground or Theme.Sewer => new Color(0.6f, 0.6f, 0.65f, 0.6f),
            _ => new Color(0.92f, 0.88f, 0.78f, 0.75f),
        };

        private void SetTheme(Theme newTheme) {
            theme = newTheme;
            players.Clear();
            nextLightning = Random.Range(8f, 16f);
            if (theme == Theme.None) {
                return;
            }
            EnsureSystems();
            ConfigureAmbient();
        }

        // ---------------- Ambient particles ----------------

        private void EnsureSystems() {
            if (!ambient) {
                ambient = CreateSystem("Ambient", 400, AmbientOrder);
            }
            if (!puffs) {
                puffs = CreateSystem("Puffs", 200, PuffOrder);
                var main = puffs.main;
                main.loop = true; // stays playing (no emission): Emit() is simulated
                var emission = puffs.emission;
                emission.enabled = false;
                var shape = puffs.shape;
                shape.enabled = false;
                SetFade(puffs, 0.05f, 0.5f);
                var size = puffs.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.EaseInOut(0, 0.6f, 1, 1.4f));
                var limit = puffs.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = 4f;
                limit.multiplyDragByParticleSize = false;
                puffs.GetComponent<ParticleSystemRenderer>().sharedMaterial = SmashVfx.GetMaterial(SmashVfx.GetSoftTexture(), false);
                puffs.Play();
            }
        }

        private ParticleSystem CreateSystem(string name, int max, int order) {
            GameObject go = new(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = max;
            main.startSpeed = 0;
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sortingOrder = order;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ps;
        }

        private static void SetFade(ParticleSystem ps, float fadeIn, float fadeOutStart, float alpha = 1) {
            var col = ps.colorOverLifetime;
            col.enabled = true;
            Gradient g = new();
            GradientAlphaKey[] keys = { new(0, 0), new(alpha, fadeIn), new(alpha, fadeOutStart), new(0, 1) };
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) }, keys);
            col.color = g;
        }

        private struct AmbientStyle {
            public float Rate, LifeMin, LifeMax, SizeMin, SizeMax;
            public Color ColorA, ColorB;
            public Vector2 VelMin, VelMax;
            public float Gravity, Noise, Alpha;
            public float Streaks; // > 0 = stretched along the movement (rain, wind), length per unit of speed
            public bool Additive;
        }

        private void ConfigureAmbient() {
            ambient.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); // the duration can only change while stopped
            ambientOn = false;
            AmbientStyle st = theme switch {
                Theme.Snow => new AmbientStyle { Rate = 45, LifeMin = 6, LifeMax = 9, SizeMin = 0.1f, SizeMax = 0.24f,
                    ColorA = Color.white, ColorB = new Color(0.85f, 0.92f, 1f), VelMin = new(-0.4f, -1.4f), VelMax = new(0.3f, -0.7f), Noise = 0.35f, Alpha = 0.9f },
                Theme.Volcano => new AmbientStyle { Rate = 22, LifeMin = 3, LifeMax = 5, SizeMin = 0.08f, SizeMax = 0.18f,
                    ColorA = new Color(1f, 0.55f, 0.15f), ColorB = new Color(1f, 0.85f, 0.3f), VelMin = new(-0.3f, 0.5f), VelMax = new(0.3f, 1.4f), Noise = 0.5f, Alpha = 1f, Additive = true },
                // Fine rain, slightly slanted
                Theme.Jungle => new AmbientStyle { Rate = 90, LifeMin = 0.9f, LifeMax = 1.4f, SizeMin = 0.025f, SizeMax = 0.04f,
                    ColorA = new Color(0.8f, 0.88f, 1f), ColorB = new Color(0.9f, 0.95f, 1f), VelMin = new(-1.8f, -12f), VelMax = new(-1.3f, -9f), Alpha = 0.35f, Streaks = 0.035f },
                Theme.Grass => new AmbientStyle { Rate = 12, LifeMin = 5, LifeMax = 8, SizeMin = 0.08f, SizeMax = 0.16f,
                    ColorA = new Color(1f, 0.95f, 0.7f), ColorB = new Color(1f, 1f, 0.9f), VelMin = new(0.1f, -0.15f), VelMax = new(0.4f, 0.2f), Noise = 0.3f, Alpha = 0.6f, Additive = true },
                // Little gusts of air: white streaks blowing across
                Theme.Sky => new AmbientStyle { Rate = 3, LifeMin = 1.2f, LifeMax = 1.9f, SizeMin = 0.05f, SizeMax = 0.09f,
                    ColorA = Color.white, ColorB = new Color(0.9f, 0.95f, 1f), VelMin = new(3f, -0.3f), VelMax = new(5f, 0.4f), Noise = 0.8f, Alpha = 0.45f, Streaks = 0.3f },
                Theme.Beach => new AmbientStyle { Rate = 10, LifeMin = 5, LifeMax = 8, SizeMin = 0.08f, SizeMax = 0.16f,
                    ColorA = new Color(1f, 0.97f, 0.85f), ColorB = Color.white, VelMin = new(0.2f, -0.1f), VelMax = new(0.6f, 0.15f), Noise = 0.25f, Alpha = 0.55f, Additive = true },
                Theme.Desert => new AmbientStyle { Rate = 30, LifeMin = 2, LifeMax = 3.5f, SizeMin = 0.06f, SizeMax = 0.12f,
                    ColorA = new Color(0.95f, 0.8f, 0.5f), ColorB = new Color(0.85f, 0.65f, 0.4f), VelMin = new(2.5f, -0.2f), VelMax = new(4.5f, 0.2f), Noise = 0.4f, Alpha = 0.6f },
                Theme.Castle => new AmbientStyle { Rate = 10, LifeMin = 5, LifeMax = 8, SizeMin = 0.07f, SizeMax = 0.13f,
                    ColorA = new Color(1f, 0.85f, 0.6f), ColorB = new Color(1f, 0.6f, 0.3f), VelMin = new(-0.15f, -0.05f), VelMax = new(0.15f, 0.35f), Noise = 0.3f, Alpha = 0.55f, Additive = true },
                _ => default,
            };
            if (st.Rate <= 0) {
                return; // nothing on this stage (sewers, caves, ghost house: Boos instead)
            }
            ambientOn = true;

            var main = ambient.main;
            main.loop = true;
            main.prewarm = true;
            main.duration = 5;
            main.startLifetime = new ParticleSystem.MinMaxCurve(st.LifeMin, st.LifeMax);
            main.startSize = new ParticleSystem.MinMaxCurve(st.SizeMin, st.SizeMax);
            main.gravityModifier = st.Gravity;
            float boost = st.Additive ? GameVisualFx.EffectBoost : 1;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(st.ColorA.r * boost, st.ColorA.g * boost, st.ColorA.b * boost, 1),
                new Color(st.ColorB.r * boost, st.ColorB.g * boost, st.ColorB.b * boost, 1));

            var emission = ambient.emission;
            emission.enabled = true;
            emission.rateOverTime = st.Rate;

            var shape = ambient.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;

            var velocity = ambient.velocityOverLifetime;
            velocity.enabled = st.VelMin != Vector2.zero || st.VelMax != Vector2.zero;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(st.VelMin.x, st.VelMax.x);
            velocity.y = new ParticleSystem.MinMaxCurve(st.VelMin.y, st.VelMax.y);
            velocity.z = new ParticleSystem.MinMaxCurve(0, 0);

            var noise = ambient.noise;
            noise.enabled = st.Noise > 0;
            noise.strength = st.Noise;
            noise.frequency = 0.35f;
            noise.scrollSpeed = 0.2f;
            noise.quality = ParticleSystemNoiseQuality.Low;

            SetFade(ambient, 0.15f, 0.75f, st.Alpha);

            var renderer = ambient.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = SmashVfx.GetMaterial(SmashVfx.GetSoftTexture(), st.Additive);
            renderer.renderMode = st.Streaks > 0 ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            renderer.velocityScale = st.Streaks;
            renderer.lengthScale = st.Streaks > 0 ? 1f : 2f;
            renderer.alignment = ParticleSystemRenderSpace.View;

            ambient.Clear();
        }

        // ---------------- Boos (ghost house background) ----------------

        private const int BooOrder = -1010; // behind the blocks (-1000), in front of the background decor
        private const int BooCount = 4;

        private class Boo {
            public SpriteRenderer Renderer;
            public Vector2 Position;
            public float Speed, Age, Life, Phase, Scale;
            public int Direction;
        }

        private Sprite[] booSprites;
        private readonly List<Boo> boos = new();

        /// <summary>A few faded Boos drifting slowly behind the level, appearing and vanishing.</summary>
        private void UpdateBoos() {
            bool show = theme == Theme.Ghost && gameCamera;
            if (show && booSprites == null) {
                booSprites = Resources.LoadAll<Sprite>("Particle/AmbientBoo");
                System.Array.Sort(booSprites, (a, b) => string.CompareOrdinal(a.name, b.name));
            }
            if (!show || booSprites.Length == 0) {
                foreach (var boo in boos) {
                    boo.Renderer.enabled = false;
                }
                return;
            }
            float halfHeight = gameCamera.orthographic ? gameCamera.orthographicSize : 4f;
            float halfWidth = halfHeight * gameCamera.aspect;
            Vector2 cam = gameCamera.transform.position;
            while (boos.Count < BooCount) {
                GameObject go = new("AmbientBoo");
                go.transform.SetParent(transform, false);
                var renderer = go.AddComponent<SpriteRenderer>();
                renderer.sortingOrder = BooOrder;
                // Staggered: they don't all appear at the same time
                boos.Add(new Boo { Renderer = renderer, Age = -Random.Range(0f, 8f), Life = 0 });
            }
            float dt = Time.deltaTime;
            foreach (var boo in boos) {
                boo.Age += dt;
                if (boo.Age >= boo.Life) {
                    // New Boo somewhere in the view, drifting across
                    boo.Direction = Random.value < 0.5f ? -1 : 1;
                    boo.Position = new Vector2(cam.x + Random.Range(-halfWidth, halfWidth) * 0.8f, cam.y + Random.Range(-halfHeight * 0.5f, halfHeight * 0.75f));
                    boo.Speed = Random.Range(0.25f, 0.6f);
                    boo.Life = Random.Range(7f, 12f);
                    boo.Age = -Random.Range(0f, 3f); // pause before showing up
                    boo.Phase = Random.Range(0f, 10f);
                    boo.Scale = Random.Range(0.9f, 1.4f);
                }
                if (boo.Age < 0) {
                    boo.Renderer.enabled = false;
                    continue;
                }
                boo.Position.x += boo.Direction * boo.Speed * dt;
                float fade = Mathf.Min(1, boo.Age / 1.5f, (boo.Life - boo.Age) / 1.5f);
                float bob = Mathf.Sin((Time.time + boo.Phase) * 1.6f) * 0.25f;
                int frame = Mathf.FloorToInt((Time.time + boo.Phase) * 2.5f) % Mathf.Min(2, booSprites.Length);
                boo.Renderer.enabled = true;
                boo.Renderer.sprite = booSprites[frame];
                boo.Renderer.flipX = boo.Direction > 0; // the sprite looks left
                boo.Renderer.color = new Color(0.75f, 0.8f, 1f, 0.35f * Mathf.Clamp01(fade));
                boo.Renderer.transform.position = new Vector3(boo.Position.x, boo.Position.y + bob, 0);
                boo.Renderer.transform.localScale = Vector3.one * boo.Scale;
            }
        }

        private void UpdateAmbient() {
            if (!ambient || !gameCamera) {
                return;
            }
            if (!ambientOn) {
                if (ambient.isPlaying) {
                    ambient.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
                return;
            }
            // The emission box covers the view (+ a margin), and follows the camera
            float halfHeight = gameCamera.orthographic ? gameCamera.orthographicSize : 4f;
            float halfWidth = halfHeight * gameCamera.aspect;
            Vector3 camPos = gameCamera.transform.position;
            ambient.transform.position = new Vector3(camPos.x, camPos.y, 0);
            var shape = ambient.shape;
            shape.scale = new Vector3(halfWidth * 2 + 4, halfHeight * 2 + 3, 1);
            if (!ambient.isPlaying) {
                ambient.Play();
            }
        }

        // ---------------- Players: landing dust ----------------

        private void UpdatePlayers(Frame f, VersusStageData stage) {
            foreach (var state in players.Values) {
                state.Seen = false;
            }
            float now = Time.time;
            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (!players.TryGetValue(entity, out PlayerState state)) {
                    state = new PlayerState();
                    players[entity] = state;
                }
                state.Seen = true;
                if (!f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics) || !f.Unsafe.TryGetPointer(entity, out PhysicsCollider2D* collider)) {
                    continue;
                }
                bool hidden = mario->IsDead || mario->IsRespawning || f.Exists(mario->CurrentPipe);
                Vector2 feet = ViewPosition(f, entity);
                float halfWidth = collider->Shape.Box.Extents.X.AsFloat;
                bool grounded = physics->IsTouchingGround;
                float velocityY = physics->Velocity.Y.AsFloat;

                if (!hidden) {
                    // Landing from a big fall: dust puff
                    // (not after a triple jump: the game already puts this dust there)
                    if (grounded && !state.WasGrounded && state.LastVelocityY < -4.5f && !physics->IsUnderwater
                        && !state.WasTripleJump && mario->JumpState != JumpState.TripleJump) {
                        // The game's own landing dust (same puffs as the slide / skid dust)
                        GameObject dust = Enums.PrefabParticle.Player_TripleJumpLandingDust.GetGameObject();
                        if (dust) {
                            SmashVfx.ScaleParticles(Instantiate(dust, new Vector3(feet.x, feet.y, -5), Quaternion.identity), LandingDustScale);
                        }
                    }
                    // Running on snow / sand: small puffs behind the feet
                    if (grounded && (theme is Theme.Snow or Theme.Desert or Theme.Beach) && Mathf.Abs(physics->Velocity.X.AsFloat) > 3.5f && now >= state.NextStepPuff && !physics->IsUnderwater) {
                        state.NextStepPuff = now + 0.12f;
                        float dir = -Mathf.Sign(physics->Velocity.X.AsFloat);
                        EmitPuff(feet + new Vector2(dir * halfWidth * 0.5f, 0.05f), new Vector2(dir * Random.Range(0.4f, 1f), Random.Range(0.3f, 0.8f)), Random.Range(0.12f, 0.2f), 0.45f);
                    }
                }
                state.WasGrounded = grounded;
                state.WasTripleJump = mario->JumpState == JumpState.TripleJump;
                state.LastVelocityY = velocityY;
            }

            gone.Clear();
            foreach (var pair in players) {
                if (!pair.Value.Seen) {
                    gone.Add(pair.Key);
                }
            }
            foreach (var entity in gone) {
                players.Remove(entity);
            }
        }

        private Vector2 ViewPosition(Frame f, EntityRef entity) {
            if (viewUpdater) {
                var view = viewUpdater.GetView(entity);
                if (view) {
                    return view.transform.position;
                }
            }
            return f.Unsafe.TryGetPointer(entity, out Transform2D* t) ? t->Position.ToUnityVector2() : Vector2.zero;
        }

        private void EmitPuff(Vector2 position, Vector2 velocity, float size, float life) {
            if (!puffs) {
                return;
            }
            var p = new ParticleSystem.EmitParams {
                position = new Vector3(position.x, position.y, 0),
                velocity = velocity,
                startSize = size,
                startLifetime = life,
                startColor = DustColor,
                applyShapeToPosition = false,
            };
            puffs.Emit(p, 1);
        }

        // ---------------- Light: cloud shadows ----------------

        private const int LightOrder = 44;        // over the level and the players, under the god rays (54) and hit effects
        private readonly List<MeshRenderer> lightQuads = new();
        private int lightQuadsUsed;
        private MaterialPropertyBlock block;

        private class CloudShadow {
            public Vector2 Position, Size;
            public float Speed, Age, Life;
        }
        private readonly CloudShadow[] cloudShadows = new CloudShadow[3];

        private void UpdateLights() {
            lightQuadsUsed = 0;
            UpdateCloudShadows();
            for (int i = lightQuadsUsed; i < lightQuads.Count; i++) {
                if (lightQuads[i].gameObject.activeSelf) {
                    lightQuads[i].gameObject.SetActive(false);
                }
            }
        }

        /// <summary>Sunny stages: big soft shadows of clouds drifting slowly across the level.</summary>
        private void UpdateCloudShadows() {
            if (theme is not (Theme.Grass or Theme.Sky or Theme.Beach) || !gameCamera) {
                return;
            }
            float halfHeight = gameCamera.orthographic ? gameCamera.orthographicSize : 4f;
            float halfWidth = halfHeight * gameCamera.aspect;
            Vector2 cam = gameCamera.transform.position;
            float dt = Time.deltaTime;
            for (int i = 0; i < cloudShadows.Length; i++) {
                CloudShadow cloud = cloudShadows[i] ??= new CloudShadow { Age = 1, Life = 0 };
                cloud.Age += dt;
                if (cloud.Age >= cloud.Life) {
                    // New cloud coming in from the left, somewhere in the view
                    cloud.Size = new Vector2(Random.Range(9f, 16f), Random.Range(5f, 8f));
                    cloud.Speed = Random.Range(0.5f, 0.9f);
                    float distance = halfWidth * 2 + cloud.Size.x;
                    cloud.Position = new Vector2(cam.x - halfWidth - cloud.Size.x * 0.5f, cam.y + Random.Range(-halfHeight, halfHeight) * 0.7f);
                    cloud.Life = distance / cloud.Speed;
                    cloud.Age = -Random.Range(0f, 12f) - i * 6f; // spaced out
                }
                if (cloud.Age < 0) {
                    continue;
                }
                cloud.Position.x += cloud.Speed * dt;
                float fade = Mathf.Clamp01(Mathf.Min(cloud.Age, cloud.Life - cloud.Age) / 3f);
                LightQuad(SmashVfx.GetSoftTexture(), false, cloud.Position, cloud.Size, new Color(0.05f, 0.06f, 0.16f, 0.13f * fade), Vector4.zero);
            }
        }

        private void LightQuad(Texture texture, bool additive, Vector2 center, Vector2 size, Color color, Vector4 tilingOffset) {
            if (lightQuadsUsed >= 32) {
                return;
            }
            if (lightQuadsUsed >= lightQuads.Count) {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(go.GetComponent<Collider>());
                go.name = "LightQuad";
                go.transform.SetParent(transform, false);
                var r = go.GetComponent<MeshRenderer>();
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.sortingOrder = LightOrder;
                lightQuads.Add(r);
            }
            MeshRenderer quad = lightQuads[lightQuadsUsed++];
            if (!quad.gameObject.activeSelf) {
                quad.gameObject.SetActive(true);
            }
            quad.sharedMaterial = SmashVfx.GetMaterial(texture, additive);
            quad.transform.position = new Vector3(center.x, center.y, 0);
            quad.transform.localScale = new Vector3(size.x, size.y, 1);
            if (additive) {
                float boost = GameVisualFx.EffectBoost;
                color = new Color(color.r * boost, color.g * boost, color.b * boost, color.a);
            }
            block ??= new MaterialPropertyBlock();
            block.Clear();
            block.SetColor("_BaseColor", color);
            block.SetColor("_Color", color);
            block.SetVector("_BaseMap_ST", tilingOffset == Vector4.zero ? new Vector4(1, 1, 0, 0) : tilingOffset);
            quad.SetPropertyBlock(block);
        }

        // ---------------- Lightning (ghost house) ----------------

        private void UpdateLightning() {
            if (theme != Theme.Ghost) {
                if (flash) {
                    flash.enabled = false;
                }
                return;
            }
            if (lightningTime < 0) {
                nextLightning -= Time.deltaTime;
                if (nextLightning <= 0) {
                    lightningTime = 0;
                    nextLightning = Random.Range(14f, 28f);
                }
                if (flash) {
                    flash.enabled = false;
                }
                return;
            }
            EnsureFlash();
            lightningTime += Time.deltaTime;
            // Double flash: bright, dim, bright again, fade
            float t = lightningTime;
            float a = t < 0.06f ? t / 0.06f * 0.4f
                : t < 0.14f ? Mathf.Lerp(0.4f, 0.08f, (t - 0.06f) / 0.08f)
                : t < 0.2f ? Mathf.Lerp(0.08f, 0.3f, (t - 0.14f) / 0.06f)
                : t < 0.8f ? Mathf.Lerp(0.3f, 0, (t - 0.2f) / 0.6f)
                : 0;
            flash.enabled = a > 0;
            flash.color = new Color(0.85f, 0.9f, 1f, a);
            if (t >= 0.8f) {
                lightningTime = -1;
            }
        }

        private void EnsureFlash() {
            if (flash) {
                return;
            }
            GameObject canvasGo = new("LightningCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -50; // under the game UI
            GameObject imageGo = new("Flash");
            imageGo.transform.SetParent(canvasGo.transform, false);
            flash = imageGo.AddComponent<Image>();
            flash.raycastTarget = false;
            var rect = flash.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            flash.enabled = false;
        }
    }
}
