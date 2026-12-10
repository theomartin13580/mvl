using NSMB.Cameras;
using NSMB.Sound;
using NSMB.Utilities;
using NSMB.Utilities.Extensions;
using Photon.Deterministic;
using Quantum;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace NSMB.Entities.Player {
    /// <summary>
    /// View of the Triple T baseballs (TripleTBall entities, see TripleTSystem): a spinning ball with a trail that
    /// heats up with the rally (white, yellow, orange, red + glow), hit sounds that climb like a shell combo,
    /// sparks and shockwaves. Created once per scene while a game runs; the balls have no prefab.
    /// </summary>
    public unsafe class BaseballView : MonoBehaviour {

        private class Visual {
            public GameObject Root;
            public Transform Ball;
            public MeshRenderer Glow;
            public TrailRenderer Trail;
            public MeshRenderer Marker; // lethal ball: ring around the player it homes in on
            public LineRenderer Aim;    // dotted line: where the batted ball is going (up to one bounce)
            public TextMeshPro Label;   // rally count and speed above a batted ball
            public float LabelAlpha;
            public float Spin;
            public float LastGlowPulse;
        }

        private static BaseballView instance;
        private static Texture2D ballTexture, dotTexture;
        private static float maxSpeed = 30f; // speed of a "full power" ball (effects scale with it)
        private readonly Vector3[] aimPoints = new Vector3[3];
        private static TMP_FontAsset popupFont;

        private QuantumGame game;
        private readonly Dictionary<EntityRef, Visual> visuals = new();
        private readonly List<EntityRef> toRemove = new();
        private readonly List<(TextMeshPro text, float start, Vector3 from, Color color)> popups = new();
        private MaterialPropertyBlock block;
        private AudioSource stageSfx, fallbackSfx;

        private static readonly SoundEffect[] RallySounds = {
            SoundEffect.Enemy_Shell_Kick, SoundEffect.Enemy_Shell_Combo1, SoundEffect.Enemy_Shell_Combo2, SoundEffect.Enemy_Shell_Combo3,
            SoundEffect.Enemy_Shell_Combo4, SoundEffect.Enemy_Shell_Combo5, SoundEffect.Enemy_Shell_Combo6, SoundEffect.Enemy_Shell_Combo7,
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init() {
            // Named handler, removed first: "Reload Domain" is off, statics survive between Play sessions
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            TryCreate();
        }

        private static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) {
            TryCreate();
        }

        private static void TryCreate() {
            if (instance || QuantumRunner.DefaultGame is not QuantumGame running) {
                return;
            }
            GameObject root = new("BaseballView");
            instance = root.AddComponent<BaseballView>();
            instance.game = running;
            instance.block = new MaterialPropertyBlock();
            QuantumEvent.Subscribe<EventTripleTBallBatted>(instance, instance.OnBatted, QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventTripleTBallHitPlayer>(instance, instance.OnHitPlayer, QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventTripleTBallBounced>(instance, instance.OnBounced, QuantumViewUtils.FilterOutReplayFastForward);
        }

        public void OnDestroy() {
            if (instance == this) {
                instance = null;
            }
        }

        public void LateUpdate() {
            if (game == null || QuantumRunner.DefaultGame != game) {
                Destroy(gameObject);
                return;
            }
            Frame f = game.Frames.Predicted;
            Frame fp = game.Frames.PredictedPrevious;
            if (f == null) {
                return;
            }
            FPRadius(f, out float radius);
            if (f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset modeAsset) && modeAsset is TripleTGamemode mode) {
                maxSpeed = Mathf.Max(1f, (mode.IsLethal ? mode.LethalMaxSpeed : mode.BallMaxSpeed).AsFloat);
            }

            // Create / move the visuals
            foreach ((var entity, var ball) in f.Unsafe.GetComponentBlockIterator<TripleTBall>()) {
                if (!f.Unsafe.TryGetPointer(entity, out Transform2D* transform)) {
                    continue;
                }
                if (!visuals.TryGetValue(entity, out Visual visual)) {
                    visual = CreateVisual(radius);
                    visuals[entity] = visual;
                }
                Vector2 current = transform->Position.ToUnityVector2();
                Vector2 position = current;
                if (ball->HitstopFrames > 0) {
                    // Hit pause: the ball trembles
                    position += Random.insideUnitCircle * 0.06f;
                }
                if (fp != null && fp.Unsafe.TryGetPointer(entity, out Transform2D* previous)) {
                    Vector2 before = previous->Position.ToUnityVector2();
                    if ((current - before).sqrMagnitude < 4) { // not wrapped around the level
                        position = Vector2.Lerp(before, current, game.InterpolationFactor);
                    }
                }
                bool teleported = (visual.Ball.position - new Vector3(position.x, position.y, visual.Ball.position.z)).sqrMagnitude > 4;
                visual.Root.transform.position = new Vector3(position.x, position.y, -1f);
                if (teleported) {
                    visual.Trail.Clear();
                }
                UpdateLook(f, visual, ball, radius);
            }

            UpdatePopups();

            // Remove the visuals of balls that are gone
            toRemove.Clear();
            foreach (var pair in visuals) {
                if (!f.Exists(pair.Key)) {
                    toRemove.Add(pair.Key);
                }
            }
            foreach (EntityRef entity in toRemove) {
                Destroy(visuals[entity].Root);
                if (visuals[entity].Aim) {
                    Destroy(visuals[entity].Aim.gameObject);
                }
                if (visuals[entity].Marker) {
                    Destroy(visuals[entity].Marker.gameObject);
                }
                visuals.Remove(entity);
            }
        }

        private static void FPRadius(Frame f, out float radius) {
            radius = 0.25f;
            if (f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset) && asset is TripleTGamemode tripleT) {
                radius = tripleT.BallRadius.AsFloat;
            }
        }

        private Visual CreateVisual(float radius) {
            Visual visual = new() { Root = new GameObject("Baseball") };
            visual.Root.transform.SetParent(transform, false);

            // Glow behind the ball (rally)
            GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(glow.GetComponent<Collider>());
            glow.name = "Glow";
            glow.transform.SetParent(visual.Root.transform, false);
            glow.transform.localPosition = new Vector3(0, 0, 0.05f);
            visual.Glow = glow.GetComponent<MeshRenderer>();
            visual.Glow.sharedMaterial = SmashVfx.GetMaterial(SmashVfx.GetSoftTexture(), true);
            SetupRenderer(visual.Glow, 59);

            // The ball
            GameObject ballQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(ballQuad.GetComponent<Collider>());
            ballQuad.name = "Ball";
            ballQuad.transform.SetParent(visual.Root.transform, false);
            ballQuad.transform.localScale = Vector3.one * radius * 2.2f;
            var ballRenderer = ballQuad.GetComponent<MeshRenderer>();
            ballRenderer.sharedMaterial = SmashVfx.GetMaterial(GetBallTexture(), false);
            SetupRenderer(ballRenderer, 61);
            visual.Ball = ballQuad.transform;

            // Trail
            visual.Trail = visual.Root.AddComponent<TrailRenderer>();
            visual.Trail.sharedMaterial = SmashVfx.GetMaterial(Texture2D.whiteTexture, true);
            visual.Trail.time = 0.18f;
            visual.Trail.minVertexDistance = 0.05f;
            visual.Trail.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0));
            visual.Trail.widthMultiplier = radius * 1.6f;
            visual.Trail.shadowCastingMode = ShadowCastingMode.Off;
            visual.Trail.receiveShadows = false;
            visual.Trail.sortingOrder = 58;
            // Target marker (lethal ball): a ring around the targeted player
            GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(marker.GetComponent<Collider>());
            marker.name = "TargetMarker";
            marker.transform.SetParent(transform, false);
            visual.Marker = marker.GetComponent<MeshRenderer>();
            visual.Marker.sharedMaterial = SmashVfx.GetMaterial(SmashVfx.GetRingTexture(), true);
            SetupRenderer(visual.Marker, 57);
            marker.SetActive(false);

            visual.Trail.emitting = false;

            // Aim line: small dots scrolling toward where the ball goes
            GameObject aim = new("AimLine");
            aim.transform.SetParent(transform, false);
            visual.Aim = aim.AddComponent<LineRenderer>();
            visual.Aim.sharedMaterial = SmashVfx.GetMaterial(GetDotTexture(), false);
            visual.Aim.textureMode = LineTextureMode.Tile;
            visual.Aim.textureScale = new Vector2(0.5f, 1f);
            visual.Aim.widthMultiplier = 0.09f;
            visual.Aim.widthCurve = new AnimationCurve(new Keyframe(0, 1f), new Keyframe(1, 0.5f));
            visual.Aim.useWorldSpace = true;
            visual.Aim.shadowCastingMode = ShadowCastingMode.Off;
            visual.Aim.receiveShadows = false;
            visual.Aim.sortingOrder = 57;
            visual.Aim.enabled = false;

            // Label: rally count and speed
            GameObject label = new("Label");
            label.transform.SetParent(visual.Root.transform, false);
            label.transform.localPosition = new Vector3(0, radius + 0.35f, -0.2f);
            visual.Label = label.AddComponent<TextMeshPro>();
            TMP_FontAsset font = GetPopupFont();
            if (font) {
                visual.Label.font = font;
                visual.Label.fontSharedMaterial = font.material;
            }
            visual.Label.fontSize = 2.6f;
            visual.Label.alignment = TextAlignmentOptions.Center;
            visual.Label.textWrappingMode = TextWrappingModes.NoWrap;
            visual.Label.sortingOrder = 63;
            visual.Label.text = "";
            visual.Label.enabled = false;
            return visual;
        }

        private static void SetupRenderer(MeshRenderer renderer, int order) {
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortingOrder = order;
        }

        private void UpdateLook(Frame f, Visual visual, TripleTBall* ball, float radius) {
            bool live = f.Exists(ball->Owner) && !ball->Bunted;
            Color heat = RallyColor(live ? ball->Rally : 0);
            if (IsLethal(f)) {
                // Lethal ball: the color of its owner (who it is dangerous for), whiter the faster it goes
                heat = live ? Color.Lerp(OwnerColor(f, ball->Owner), Color.white, Mathf.Clamp01(ball->Speed.AsFloat / maxSpeed) * 0.5f) : Color.white;
            }

            // Spin with the speed (rolling)
            float vx = ball->Velocity.X.AsFloat;
            visual.Spin -= vx / Mathf.Max(0.05f, radius) * Mathf.Rad2Deg * Time.deltaTime;
            visual.Ball.localRotation = Quaternion.Euler(0, 0, visual.Spin);

            // Trail: only when batted, hotter with the rally
            visual.Trail.emitting = live;
            if (live) {
                Color end = heat;
                end.a = 0;
                visual.Trail.startColor = heat;
                visual.Trail.endColor = end;
                visual.Trail.time = 0.12f + Mathf.Min(ball->Rally, 8) * 0.03f;
            }

            // Glow: pulses when the rally gets hot
            float glowSize = live ? radius * (3f + Mathf.Min(ball->Rally, 8) * 0.5f) : 0;
            float pulse = 1 + Mathf.Sin(Time.time * 20) * 0.12f;
            visual.Glow.transform.localScale = Vector3.one * glowSize * pulse;
            Color glowColor = heat;
            glowColor.a = live ? 0.35f + Mathf.Min(ball->Rally, 8) * 0.06f : 0;
            float boost = GameVisualFx.EffectBoost; // glows with the bloom
            glowColor = new Color(glowColor.r * boost, glowColor.g * boost, glowColor.b * boost, glowColor.a);
            block.Clear();
            block.SetColor("_BaseColor", glowColor);
            block.SetColor("_Color", glowColor);
            visual.Glow.SetPropertyBlock(block);

            // Lethal ball: pulsing ring (ball's color) around the player it homes in on: "your turn to hit it!"
            Transform2D* targetTransform = null;
            PhysicsCollider2D* targetCollider = null;
            bool targeting = live && IsLethal(f)
                && f.Unsafe.TryGetPointer(ball->Target, out targetTransform)
                && f.Unsafe.TryGetPointer(ball->Target, out targetCollider);
            if (visual.Marker.gameObject.activeSelf != targeting) {
                visual.Marker.gameObject.SetActive(targeting);
            }
            if (targeting) {
                Vector2 center = (targetTransform->Position + targetCollider->Shape.Centroid).ToUnityVector2();
                visual.Marker.transform.position = new Vector3(center.x, center.y, -1f);
                float beat = 1f + Mathf.Sin(Time.time * 14f) * 0.12f;
                visual.Marker.transform.localScale = Vector3.one * 1.5f * beat;
                Color ring = heat;
                ring = new Color(ring.r * boost, ring.g * boost, ring.b * boost, 0.85f);
                block.Clear();
                block.SetColor("_BaseColor", ring);
                block.SetColor("_Color", ring);
                visual.Marker.SetPropertyBlock(block);
            }

            UpdateAim(f, visual, ball, radius, live, heat);
            UpdateLabel(visual, ball, live, heat);

            // Very hot: little sparks behind
            if (live && ball->Rally >= 5 && Time.time - visual.LastGlowPulse > 0.05f) {
                visual.LastGlowPulse = Time.time;
                Vector3 pos = visual.Root.transform.position + new Vector3(0, 0, -0.1f);
                float back = Mathf.Atan2(-ball->Velocity.Y.AsFloat, -vx) * Mathf.Rad2Deg;
                SmashVfx.Burst(pos, 2, Color.white, heat, 1, 3, 0.05f, 0.1f, 0.15f, 0.3f, back, 60, drag: 0.2f);
            }
        }

        /// <summary>
        /// Dotted line from a batted ball along its flight, stopping at the first wall and showing one bounce.
        /// Length grows with the speed (about a third of a second of flight), so a fast ball is announced further ahead.
        /// </summary>
        private void UpdateAim(Frame f, Visual visual, TripleTBall* ball, float radius, bool live, Color color) {
            Vector2 velocity = ball->Velocity.ToUnityVector2();
            float speed = velocity.magnitude;
            if (!live || speed < 0.5f) {
                visual.Aim.enabled = false;
                return;
            }
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            Vector2 direction = velocity / speed;
            Vector2 position = visual.Root.transform.position;
            float remaining = Mathf.Clamp(speed * 0.3f, 1.5f, 5f);
            int count = 0;
            aimPoints[count++] = new Vector3(position.x, position.y, -1f);
            for (int segment = 0; segment < 2 && remaining > 0.05f; segment++) {
                if (PhysicsObjectSystem.Raycast(f, stage, position.ToFPVector2(), direction.ToFPVector2(), FP.FromFloat_UNSAFE(remaining + radius), out PhysicsContact hit)) {
                    float distance = Mathf.Clamp(Vector2.Dot(hit.Position.ToUnityVector2() - position, direction) - radius, 0, remaining);
                    position += direction * distance;
                    aimPoints[count++] = new Vector3(position.x, position.y, -1f);
                    remaining -= distance;
                    Vector2 normal = hit.Normal.ToUnityVector2();
                    if (normal.sqrMagnitude < 0.01f) {
                        break;
                    }
                    direction = Vector2.Reflect(direction, normal.normalized);
                } else {
                    position += direction * remaining;
                    aimPoints[count++] = new Vector3(position.x, position.y, -1f);
                    break;
                }
            }
            visual.Aim.enabled = count >= 2;
            visual.Aim.positionCount = count;
            visual.Aim.SetPositions(aimPoints);
            visual.Aim.startColor = new Color(color.r, color.g, color.b, 0.6f);
            visual.Aim.endColor = new Color(color.r, color.g, color.b, 0f);
            block.Clear();
            block.SetVector("_BaseMap_ST", new Vector4(1, 1, -Time.time * 3f, 0)); // dots running forward
            visual.Aim.SetPropertyBlock(block);
        }

        /// <summary>"X3  18": rally count and speed above a batted ball, fading in / out.</summary>
        private static void UpdateLabel(Visual visual, TripleTBall* ball, bool live, Color color) {
            bool show = live && ball->Rally > 0;
            visual.LabelAlpha = Mathf.MoveTowards(visual.LabelAlpha, show ? 1f : 0f, Time.deltaTime * 6f);
            visual.Label.enabled = visual.LabelAlpha > 0.01f;
            if (!visual.Label.enabled) {
                return;
            }
            if (show) {
                string text = "X" + ball->Rally + "  " + Mathf.RoundToInt(ball->Speed.AsFloat);
                if (visual.Label.text != text) {
                    visual.Label.text = text;
                }
            }
            visual.Label.color = new Color(color.r, color.g, color.b, 0.9f * visual.LabelAlpha);
        }

        /// <summary>White, yellow, orange, then red as the rally goes on.</summary>
        private static Color RallyColor(int rally) {
            if (rally <= 0) {
                return Color.white;
            }
            Color[] steps = { Color.white, new(1f, 0.95f, 0.45f), new(1f, 0.6f, 0.15f), new(1f, 0.2f, 0.1f) };
            float t = Mathf.Clamp01((rally - 1) / 6f) * (steps.Length - 1);
            int i = Mathf.Min(Mathf.FloorToInt(t), steps.Length - 2);
            return Color.Lerp(steps[i], steps[i + 1], t - i);
        }

        // ---- Events ----

        private void OnBatted(EventTripleTBallBatted e) {
            Vector3 pos = new(e.Position.X.AsFloat, e.Position.Y.AsFloat, -1.5f);
            Frame f = e.Game.Frames.Predicted;
            if (IsLethal(f)) {
                OnLethalBatted(f, e, pos);
                return;
            }
            Color heat = RallyColor(e.Rally);
            PlaySfx(RallySounds[Mathf.Clamp(e.Rally - 1, 0, RallySounds.Length - 1)]);
            SmashVfx.Ring(pos, heat, 0.2f, 1.2f + Mathf.Min(e.Rally, 8) * 0.15f, 0.18f);
            SmashVfx.Burst(pos, 8 + Mathf.Min(e.Rally, 8) * 2, Color.white, heat, 3, 8, 0.06f, 0.14f, 0.12f, 0.28f, stretched: true, drag: 0.2f);
            if (e.Rally >= 4) {
                SmashVfx.Glow(pos, heat, 0.3f, 2f, 0.15f);
                CameraAnimator.TriggerScreenshake(0.05f + Mathf.Min(e.Rally, 10) * 0.01f);
            }
        }

        private void OnHitPlayer(EventTripleTBallHitPlayer e) {
            Vector3 pos = new(e.Position.X.AsFloat, e.Position.Y.AsFloat, -1.5f);
            if (e.Lethal) {
                // KO! Big flash, shockwave, "K.O." and the speed of the ball
                float speed = e.Speed.AsFloat;
                float power = Mathf.Clamp01(speed / maxSpeed);
                PlaySfx(SoundEffect.Player_Sound_Collision);
                PlaySfx(SoundEffect.Enemy_Generic_Stomp);
                SmashVfx.Glow(pos, Color.white, 0.5f, 3f + power * 2f, 0.3f);
                SmashVfx.Ring(pos, Color.white, 0.3f, 3f + power * 2f, 0.35f);
                SmashVfx.Ring(pos, new Color(1f, 0.3f, 0.2f), 0.2f, 2f + power * 1.5f, 0.45f);
                SmashVfx.Burst(pos, 26, Color.white, new Color(1f, 0.4f, 0.2f), 4, 12 + power * 6, 0.08f, 0.2f, 0.25f, 0.5f, stretched: true, drag: 0.12f, stars: true);
                CameraAnimator.TriggerScreenshake(0.25f + power * 0.25f);
                GameVisualFx.Pulse(0.6f + power * 0.4f);
                Popup("K.O.", pos + new Vector3(0, 0.9f, 0), new Color(1f, 0.35f, 0.25f), 9f);
                Popup(Mathf.RoundToInt(speed).ToString(), pos + new Vector3(0, 0.3f, 0), Color.white, 5f);
                return;
            }
            Color heat = RallyColor(Mathf.Max(1, e.Rally));
            PlaySfx(SoundEffect.Player_Sound_Collision);
            if (e.Rally >= 3) {
                PlaySfx(SoundEffect.World_Starcoin_Collect); // "ding" on a long rally
            }
            SmashVfx.Glow(pos, heat, 0.4f, 2.2f + Mathf.Min(e.Rally, 8) * 0.2f, 0.2f);
            SmashVfx.Ring(pos, Color.white, 0.3f, 2.4f, 0.25f);
            SmashVfx.Burst(pos, 18 + Mathf.Min(e.Rally, 8) * 2, Color.white, heat, 4, 11, 0.08f, 0.18f, 0.2f, 0.4f, stretched: true, drag: 0.15f, stars: e.Rally >= 3);
            CameraAnimator.TriggerScreenshake(0.12f + Mathf.Min(e.Rally, 8) * 0.03f);
            if (e.Rally >= 4) {
                GameVisualFx.Pulse(0.5f);
            }
            if (IsLethal(e.Game.Frames.Predicted)) {
                // Triple T "Launch" modes: the speed of the ball, and an impact frame on a fast one
                float power = Mathf.Clamp01(e.Speed.AsFloat / maxSpeed);
                Popup(Mathf.RoundToInt(e.Speed.AsFloat).ToString(), pos + new Vector3(0, 0.5f, 0), Color.white, 5f + power * 3f);
                if (power > 0.4f) {
                    SmashImpactFrame.Play(pos, power);
                }
            }
        }

        private void OnBounced(EventTripleTBallBounced e) {
            PlaySfx(SoundEffect.World_Block_Bump, 0.5f);
            Vector3 pos = new(e.Position.X.AsFloat, e.Position.Y.AsFloat, -1.5f);
            SmashVfx.Burst(pos, 4, Color.white, new Color(0.9f, 0.9f, 0.8f), 1, 3, 0.04f, 0.08f, 0.1f, 0.2f, drag: 0.3f);
        }

        // ---- Lethal ball ----

        private static bool IsLethal(Frame f) {
            return f != null && f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset) && asset is TripleTGamemode tripleT && tripleT.IsLethal;
        }

        private static Color OwnerColor(Frame f, EntityRef owner) {
            if (f.Unsafe.TryGetPointer(owner, out MarioPlayer* mario) && mario->PlayerRef.IsValid) {
                return Utils.GetPlayerColor(f, mario->PlayerRef, s: 0.85f, considerDisqualifications: false);
            }
            return Color.white;
        }

        /// <summary>Effects of a bat hit, by kind (0 normal, 1 smash, 2 bunt, 3 perfect counter, 4 super hit).</summary>
        private void OnLethalBatted(Frame f, EventTripleTBallBatted e, Vector3 pos) {
            Color color = OwnerColor(f, e.Batter);
            float speed = e.Speed.AsFloat;
            float power = Mathf.Clamp01(speed / maxSpeed);
            Vector3 above = pos + new Vector3(0, 0.7f, 0);

            if (e.Kind == 2) {
                // Bunt: soft
                PlaySfx(SoundEffect.World_Block_Bump, 0.7f);
                SmashVfx.Burst(pos, 6, Color.white, color, 1, 3, 0.05f, 0.1f, 0.15f, 0.3f, drag: 0.3f);
                Popup("AMORTI", above, color, 4.5f);
                return;
            }

            PlaySfx(RallySounds[Mathf.Clamp(e.Rally - 1, 0, RallySounds.Length - 1)]);
            SmashVfx.Ring(pos, color, 0.2f, 1.2f + power * 2f, 0.18f);
            SmashVfx.Burst(pos, 8 + Mathf.RoundToInt(power * 16), Color.white, color, 3, 8 + power * 8, 0.06f, 0.14f, 0.12f, 0.3f, stretched: true, drag: 0.2f);
            CameraAnimator.TriggerScreenshake(0.04f + power * 0.12f);

            switch (e.Kind) {
            case 1:
                Popup("SMASH !", above, color, 5.5f);
                SmashVfx.Glow(pos, color, 0.3f, 2f, 0.15f);
                break;
            case 3:
                PlaySfx(SoundEffect.World_Starcoin_Collect, 0.8f);
                Popup("PARFAIT !", above, Color.white, 6f);
                SmashVfx.Ring(pos, Color.white, 0.3f, 2.6f, 0.25f);
                GameVisualFx.Pulse(0.35f);
                break;
            case 4:
                PlaySfx(SoundEffect.Player_Sound_PowerupCollect);
                Popup("SUPER !", above, new Color(1f, 0.85f, 0.25f), 7f);
                SmashVfx.Glow(pos, new Color(1f, 0.85f, 0.4f), 0.5f, 3.5f, 0.35f);
                SmashVfx.Ring(pos, new Color(1f, 0.85f, 0.25f), 0.3f, 3.5f, 0.4f);
                SmashVfx.Burst(pos, 20, Color.white, new Color(1f, 0.85f, 0.25f), 4, 12, 0.08f, 0.18f, 0.2f, 0.45f, stretched: true, drag: 0.15f, stars: true);
                CameraAnimator.TriggerScreenshake(0.3f);
                GameVisualFx.Pulse(0.7f);
                break;
            default:
                if (power > 0.5f) {
                    SmashVfx.Glow(pos, color, 0.3f, 2f, 0.15f);
                }
                break;
            }
            // Speed of the ball
            Popup(Mathf.RoundToInt(speed).ToString(), pos + new Vector3(0, e.Kind == 0 ? 0.6f : 0.15f, 0), Color.white, 3.5f + power * 2f);
        }

        /// <summary>A short text in the world that rises and fades (game font, no bold: the pixel font fills up).</summary>
        private static TMP_FontAsset GetPopupFont() {
            if (!popupFont) {
                foreach (TMP_Text existing in FindObjectsByType<TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                    if (existing && existing.font && existing.font.HasCharacters("SMAHPRFITUOKX.!0123456789")) {
                        popupFont = existing.font;
                        break;
                    }
                }
            }
            return popupFont;
        }

        private void Popup(string message, Vector3 position, Color color, float size) {
            GetPopupFont();
            GameObject go = new("Popup");
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(position.x, position.y, -2f);
            TextMeshPro text = go.AddComponent<TextMeshPro>();
            if (popupFont) {
                text.font = popupFont;
                text.fontSharedMaterial = popupFont.material;
            }
            text.text = message;
            text.fontSize = size;
            text.fontStyle = FontStyles.Normal;
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.color = color;
            text.sortingOrder = 63;
            popups.Add((text, Time.unscaledTime, go.transform.position, color));
        }

        private void UpdatePopups() {
            for (int i = popups.Count - 1; i >= 0; i--) {
                var (text, start, from, color) = popups[i];
                float t = (Time.unscaledTime - start) / 0.9f;
                if (!text || t >= 1) {
                    if (text) {
                        Destroy(text.gameObject);
                    }
                    popups.RemoveAt(i);
                    continue;
                }
                float pop = Mathf.Clamp01(t / 0.12f);
                text.transform.position = from + new Vector3(0, t * 0.6f, 0);
                text.transform.localScale = Vector3.one * Mathf.Lerp(1.5f, 1f, pop);
                text.color = new Color(color.r, color.g, color.b, Mathf.Clamp01((1 - t) / 0.3f));
            }
        }

        /// <summary>Through the stage sound source (game volume settings), or a local one if there is none.</summary>
        private void PlaySfx(SoundEffect sound, float volume = 1f) {
            if (!stageSfx) {
                var stageSounds = FindFirstObjectByType<StageSoundManager>();
                stageSfx = stageSounds ? stageSounds.GetComponent<AudioSource>() : null;
            }
            AudioSource source = stageSfx;
            if (!source) {
                if (!fallbackSfx) {
                    fallbackSfx = gameObject.AddComponent<AudioSource>();
                    fallbackSfx.playOnAwake = false;
                }
                source = fallbackSfx;
            }
            source.PlayOneShot(sound, volume: volume);
        }

        // ---- Texture ----

        /// <summary>One round dot followed by a gap (tiled along the aim line).</summary>
        private static Texture2D GetDotTexture() {
            if (dotTexture) {
                return dotTexture;
            }
            const int height = 16, width = 32;
            dotTexture = new Texture2D(width, height, TextureFormat.RGBA32, false) {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                name = "BaseballAimDots",
            };
            Color32[] pixels = new Color32[width * height];
            float half = (height - 1) * 0.5f;
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    float dx = (x - half) / half, dy = (y - half) / half;
                    float alpha = Mathf.Clamp01((1f - Mathf.Sqrt(dx * dx + dy * dy)) * 4f);
                    pixels[y * width + x] = new Color(1, 1, 1, alpha);
                }
            }
            dotTexture.SetPixels32(pixels);
            dotTexture.Apply(false, true);
            return dotTexture;
        }

        /// <summary>A baseball: white with soft shading and two red stitched seams.</summary>
        private static Texture2D GetBallTexture() {
            if (ballTexture) {
                return ballTexture;
            }
            const int size = 64;
            ballTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "Baseball",
            };
            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    float dx = (x - half) / half, dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r > 1) {
                        pixels[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    // Shading: lit from the top left, dark outline
                    float light = Mathf.Clamp01(1.05f - 0.35f * Mathf.Clamp01((dx - dy) * 0.5f + 0.3f) - Mathf.Pow(r, 6) * 0.35f);
                    Color c = new Color(0.98f, 0.97f, 0.93f) * light;
                    if (r > 0.9f) {
                        c = Color.Lerp(c, new Color(0.35f, 0.33f, 0.3f), (r - 0.9f) / 0.1f);
                    }
                    // Seams: two arcs bulging toward the middle, drawn as little stitches
                    foreach (float side in new[] { -1f, 1f }) {
                        float cx = side * 1.35f;
                        float dist = Mathf.Sqrt((dx - cx) * (dx - cx) + dy * dy);
                        if (Mathf.Abs(dist - 0.95f) < 0.07f && r < 0.86f) {
                            float angle = Mathf.Atan2(dy, dx - cx);
                            if (Mathf.Sin(angle * 28) > -0.2f) {
                                c = new Color(0.85f, 0.12f, 0.12f);
                            }
                        }
                    }
                    float alpha = Mathf.Clamp01((1 - r) * half * 0.5f); // smooth edge
                    pixels[y * size + x] = new Color(c.r, c.g, c.b, alpha);
                }
            }
            ballTexture.SetPixels32(pixels);
            ballTexture.Apply(false, true);
            return ballTexture;
        }
    }
}
