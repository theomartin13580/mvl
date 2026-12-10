using NSMB.Cameras;
using Quantum;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Look of the "more powerups" (see the simulation's MorePowerups). Uses the game's own art when it can
    /// (sprites of the stage prefabs, loaded from Resources), generated 3D shapes otherwise:
    ///  - Cape: a red / yellow cape hanging from the shoulders, flapping with speed, spread out when gliding (3D);
    ///  - Sticky Bomb: the stages' Bob-omb stuck on the head, flashing red faster and faster before it explodes;
    ///  - Cloud: the Sky stages' cloud platform under the feet;
    ///  - Ice Shield: the Ice Flower's frozen cube around the player;
    ///  - Pipe: a short green pipe where it was placed (visible to everyone);
    ///  - Piranha / Red shell / Warp...: sounds.
    /// One per player, created by PlayerNametag.
    /// </summary>
    public unsafe class MorePowerupsEffect : MonoBehaviour {

        private static Material litMaterial, transparentMaterial;
        private static Mesh capeMesh;

        private QuantumGame game;
        private EntityRef entity;
        private MarioPlayerAnimator parent;
        private MaterialPropertyBlock block;

        private Transform cape, bomb, bombSpark, cloud, ice, pipe;
        // Smash Bros shield bubble
        private Transform smashShield;
        private MeshRenderer smashShieldRenderer;
        // Smash Bros: launch trail, last position (to cut the trail on teleports)
        private ParticleSystem smashSmoke;
        private Vector3 lastTrailPos;
        private float lastGhostTime;
        // Sprite versions, using the game's own art (null if the art couldn't be loaded: 3D fallback shapes are used)
        private SpriteRenderer bombSprite, cloudSprite, iceSprite, pipeSprite;

        // Game prefabs (in a Resources folder) whose sprite + material are reused for the effects.
        private const string CloudArt = "EntityPrototypes/World/CloudPlatform";
        private const string IceArt = "EntityPrototypes/IceBlock";
        private const string PipeArt = "EntityPrototypes/World/BreakablePipe";
        private const string BombArt = "EntityPrototypes/Enemy/Bobomb";
        private Transform armL, armR, head, legL, legR;
        private GameObject cachedModel;
        private float capeFlap, capeOpen;

        public static MorePowerupsEffect Create(QuantumGame game, EntityRef entity, MarioPlayerAnimator parent) {
            GameObject root = new("MorePowerupsEffect");
            MorePowerupsEffect effect = root.AddComponent<MorePowerupsEffect>();
            effect.game = game;
            effect.entity = entity;
            effect.parent = parent;
            effect.block = new MaterialPropertyBlock();
            effect.Build();
            SmashAnnouncer.Ensure(game);
            QuantumEvent.Subscribe<EventMorePowerupUsed>(effect, effect.OnMorePowerupUsed);
            QuantumEvent.Subscribe<EventSmashHit>(effect, effect.OnSmashHit, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashKO>(effect, effect.OnSmashKO, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashRecoveryJump>(effect, effect.OnSmashRecoveryJump, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashLedgeGrab>(effect, effect.OnSmashLedgeGrab, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashDodge>(effect, effect.OnSmashDodge, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashParry>(effect, effect.OnSmashParry, NSMB.Utilities.QuantumViewUtils.FilterOutReplayFastForward);
            return effect;
        }

        private void Build() {
            // Cape
            cape = NewMesh("Cape", GetCapeMesh(), GetLit(), new Color(0.9f, 0.1f, 0.1f));

            // Smash Bros shield: a see-through bubble around the player
            smashShield = Primitive("SmashShield", PrimitiveType.Sphere, GetTransparent(), new Color(0.35f, 0.6f, 1f, 0.4f));
            smashShieldRenderer = smashShield.GetComponent<MeshRenderer>();
            SetActive(smashShield, false);
            smashSmoke = CreateSmoke();

            // Game-art versions (same look as the cloud platforms, ice blocks, pipes and Bob-ombs of the stages)
            cloudSprite = SpriteFrom("Cloud", CloudArt, new Vector2(2, 1));
            iceSprite = SpriteFrom("IceShield", IceArt, new Vector2(1, 1));
            pipeSprite = SpriteFrom("PipeMarker", PipeArt, new Vector2(2, 2));
            bombSprite = SpriteFrom("StickyBomb", BombArt, null);
            if (cloudSprite && iceSprite && pipeSprite && bombSprite) {
                cloud = cloudSprite.transform;
                ice = iceSprite.transform;
                pipe = pipeSprite.transform;
                bomb = bombSprite.transform;
                SetActive(cape, false);
                SetActive(bomb, false);
                SetActive(cloud, false);
                SetActive(ice, false);
                SetActive(pipe, false);
                return;
            }
            // Fallback: generated 3D shapes
            foreach (SpriteRenderer sr in new[] { cloudSprite, iceSprite, pipeSprite, bombSprite }) {
                if (sr) {
                    Destroy(sr.gameObject);
                }
            }
            cloudSprite = iceSprite = pipeSprite = bombSprite = null;

            // Sticky bomb: black ball, little fuse, spark
            bomb = Primitive("StickyBomb", PrimitiveType.Sphere, GetLit(), new Color(0.12f, 0.12f, 0.15f));
            Transform fuse = Primitive("Fuse", PrimitiveType.Cylinder, GetLit(), new Color(0.85f, 0.75f, 0.55f));
            fuse.SetParent(bomb, false);
            fuse.localPosition = new Vector3(0, 0.55f, 0);
            fuse.localScale = new Vector3(0.18f, 0.15f, 0.18f);
            Transform key = Primitive("Key", PrimitiveType.Cube, GetLit(), new Color(1f, 0.8f, 0.2f));
            key.SetParent(bomb, false);
            key.localPosition = new Vector3(0, 0, 0.55f);
            key.localScale = new Vector3(0.45f, 0.12f, 0.12f);
            bombSpark = Primitive("Spark", PrimitiveType.Sphere, GetTransparent(), new Color(1f, 0.85f, 0.2f, 0.9f));
            bombSpark.SetParent(bomb, false);
            bombSpark.localPosition = new Vector3(0, 0.72f, 0);
            bombSpark.localScale = Vector3.one * 0.25f;
            // Cloud: a few white puffs
            cloud = new GameObject("Cloud").transform;
            cloud.SetParent(transform, false);
            Vector3[] puffs = { new(0, 0, 0), new(-0.35f, -0.03f, 0.05f), new(0.35f, -0.03f, 0.05f), new(-0.15f, 0.12f, -0.05f), new(0.18f, 0.1f, -0.05f) };
            float[] sizes = { 0.5f, 0.38f, 0.38f, 0.34f, 0.32f };
            for (int i = 0; i < puffs.Length; i++) {
                Transform puff = Primitive("Puff", PrimitiveType.Sphere, GetLit(), new Color(1f, 1f, 1f));
                puff.SetParent(cloud, false);
                puff.localPosition = puffs[i];
                puff.localScale = new Vector3(sizes[i], sizes[i] * 0.7f, sizes[i]);
            }
            // Ice block
            ice = Primitive("IceShield", PrimitiveType.Cube, GetTransparent(), new Color(0.55f, 0.9f, 1f, 0.45f));
            // Pipe: body + rim
            pipe = new GameObject("PipeMarker").transform;
            pipe.SetParent(transform, false);
            Transform body = Primitive("Body", PrimitiveType.Cylinder, GetLit(), new Color(0.2f, 0.75f, 0.2f));
            body.SetParent(pipe, false);
            body.localPosition = new Vector3(0, 0.3f, 0);
            body.localScale = new Vector3(0.7f, 0.3f, 0.7f);
            Transform rim = Primitive("Rim", PrimitiveType.Cylinder, GetLit(), new Color(0.3f, 0.88f, 0.3f));
            rim.SetParent(pipe, false);
            rim.localPosition = new Vector3(0, 0.68f, 0);
            rim.localScale = new Vector3(0.9f, 0.1f, 0.9f);
            Transform hole = Primitive("Hole", PrimitiveType.Cylinder, GetLit(), new Color(0.02f, 0.12f, 0.03f));
            hole.SetParent(pipe, false);
            hole.localPosition = new Vector3(0, 0.75f, 0);
            hole.localScale = new Vector3(0.65f, 0.04f, 0.65f);

            SetActive(cape, false);
            SetActive(bomb, false);
            SetActive(cloud, false);
            SetActive(ice, false);
            SetActive(pipe, false);
        }

        /// <summary>
        /// A sprite using the art (sprite, material, draw mode, sorting) of a game prefab found in Resources.
        /// </summary>
        private SpriteRenderer SpriteFrom(string name, string resourcePath, Vector2? size) {
            GameObject template = Resources.Load<GameObject>(resourcePath);
            SpriteRenderer source = template ? template.GetComponentInChildren<SpriteRenderer>(true) : null;
            if (!source || !source.sprite) {
                return null;
            }
            GameObject go = new(name);
            go.transform.SetParent(transform, false);
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = source.sprite;
            sr.sharedMaterial = source.sharedMaterial;
            sr.drawMode = source.drawMode;
            if (size.HasValue && sr.drawMode != SpriteDrawMode.Simple) {
                sr.size = size.Value;
            }
            sr.sortingLayerID = source.sortingLayerID;
            sr.sortingOrder = source.sortingOrder;
            sr.color = source.color;
            return sr;
        }

        /// <summary>
        /// Places a sprite so that the middle of its bottom edge is at 'bottomCenter', whatever its pivot.
        /// </summary>
        private static void PlaceBottomCenter(SpriteRenderer sr, Vector3 bottomCenter) {
            Bounds local = sr.localBounds;
            Vector3 offset = Vector3.Scale(new Vector3(local.center.x, local.min.y, 0), sr.transform.lossyScale);
            sr.transform.position = bottomCenter - offset;
        }

        /// <summary>
        /// Places a sprite so that its center is at 'center', whatever its pivot.
        /// </summary>
        private static void PlaceCenter(SpriteRenderer sr, Vector3 center) {
            Bounds local = sr.localBounds;
            Vector3 offset = Vector3.Scale(new Vector3(local.center.x, local.center.y, 0), sr.transform.lossyScale);
            sr.transform.position = center - offset;
        }

        private Transform Primitive(string name, PrimitiveType type, Material material, Color color) {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(transform, false);
            SetupRenderer(go.GetComponent<MeshRenderer>(), material, color);
            return go.transform;
        }

        private Transform NewMesh(string name, Mesh mesh, Material material, Color color) {
            GameObject go = new(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            SetupRenderer(go.AddComponent<MeshRenderer>(), material, color);
            return go.transform;
        }

        private void SetupRenderer(MeshRenderer r, Material material, Color color) {
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            block.Clear();
            block.SetColor("_BaseColor", color);
            block.SetColor("_Color", color);
            r.SetPropertyBlock(block);
        }

        private static void SetActive(Transform t, bool active) {
            if (t && t.gameObject.activeSelf != active) {
                t.gameObject.SetActive(active);
            }
        }

        public void LateUpdate() {
            Frame f = game?.Frames?.Predicted;
            if (!parent || f == null || !f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)) {
                Destroy(gameObject);
                return;
            }
            GameObject modelRoot = parent.ModelRoot;
            bool modelShown = modelRoot && modelRoot.activeInHierarchy && !mario->IsDead && FindBones(modelRoot);
            bool hidden = mario->BooFrames > 0 && !game.PlayerIsLocal(mario->PlayerRef);
            Vector3 playerPos = parent.transform.position;
            f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics);
            float speedX = physics != null ? physics->Velocity.X.AsFloat : 0;
            float speedY = physics != null ? physics->Velocity.Y.AsFloat : 0;

            // Cape
            bool hasCape = modelShown && !hidden && mario->HasPowerup(PowerupState.CapePower) && armL && armR;
            SetActive(cape, hasCape);
            if (hasCape) {
                Vector3 shoulders = (armL.position + armR.position) * 0.5f;
                Vector3 side = armR.position - armL.position;
                float width = Mathf.Max(0.05f, side.magnitude);
                Vector3 up = modelRoot.transform.up;
                Vector3 back = -Vector3.Cross(side.normalized, up).normalized;
                bool gliding = physics != null && !physics->IsTouchingGround && speedY < -0.5f;
                capeOpen = Mathf.MoveTowards(capeOpen, gliding ? 1 : 0, Time.deltaTime * 4f);
                capeFlap += Time.deltaTime * (6f + Mathf.Abs(speedX) * 2f);
                float lift = Mathf.Clamp01(Mathf.Abs(speedX) / 6f) * 50f + capeOpen * 25f + Mathf.Sin(capeFlap) * 6f;
                float length = width * 2.3f;
                cape.position = shoulders + back * (width * 0.25f) + up * (width * 0.1f);
                cape.rotation = Quaternion.LookRotation(back, up) * Quaternion.Euler(-lift, 0, 0);
                cape.localScale = new Vector3(width * (1.4f + capeOpen * 0.6f), length, 1f);
            }

            // Sticky bomb
            bool hasBomb = mario->StickyBombFrames > 0 && !hidden && (head || armL);
            SetActive(bomb, hasBomb);
            if (hasBomb) {
                float headSize = armL && armR ? Vector3.Distance(armL.position, armR.position) : 0.3f;
                Vector3 top = head ? head.position + modelRoot.transform.up * headSize * 0.9f : playerPos + Vector3.up;
                float seconds = mario->StickyBombFrames / 60f;
                float blink = seconds < 1 ? 16 : seconds < 2 ? 8 : 4;
                bool flash = Mathf.Sin(Time.time * blink * Mathf.PI) > 0;
                if (bombSprite) {
                    // The stage's Bob-omb, lit: flashes red faster and faster before exploding
                    bomb.rotation = Quaternion.identity;
                    bomb.localScale = Vector3.one * (flash ? 0.62f : 0.55f);
                    bombSprite.color = flash ? new Color(1f, 0.45f, 0.4f) : Color.white;
                    bombSprite.flipX = !mario->FacingRight;
                    PlaceCenter(bombSprite, new Vector3(top.x, top.y + 0.2f, playerPos.z - 0.6f));
                } else {
                    bomb.position = top;
                    bomb.rotation = Quaternion.LookRotation(Vector3.back, Vector3.up);
                    bomb.localScale = Vector3.one * headSize * 0.9f * (flash ? 1.12f : 1f);
                    bombSpark.localScale = Vector3.one * (0.2f + Random.value * 0.15f);
                }
            }

            // Cloud
            bool hasCloud = mario->CloudFrames > 0 && !hidden;
            SetActive(cloud, hasCloud);
            if (hasCloud) {
                float grow = mario->CloudFrames < 20 ? mario->CloudFrames / 20f : 1f;
                float size = (mario->CurrentPowerupState == PowerupState.MiniMushroom ? 0.5f : 1f) * grow;
                if (cloudSprite) {
                    // Same cloud as the Sky stages' cloud platforms, the player standing on top of it
                    cloud.rotation = Quaternion.identity;
                    cloud.localScale = Vector3.one * size;
                    PlaceBottomCenter(cloudSprite, new Vector3(playerPos.x, playerPos.y - 0.75f * size, playerPos.z + 0.2f));
                } else {
                    cloud.position = playerPos + new Vector3(0, -0.05f, 0.2f);
                    cloud.localScale = Vector3.one * size;
                }
            }

            // Ice shield
            bool hasIce = mario->IceShieldFrames > 0 && !hidden;
            SetActive(ice, hasIce);
            if (hasIce) {
                float height = mario->CurrentPowerupState == PowerupState.MiniMushroom ? 0.5f : mario->CurrentPowerupState == PowerupState.NoPowerup ? 0.75f : 1.25f;
                if (mario->CurrentPowerupState == PowerupState.MegaMushroom) {
                    height = 4f;
                }
                if (iceSprite) {
                    // Same frozen cube as the ice blocks of the Ice Flower
                    ice.rotation = Quaternion.identity;
                    ice.localScale = Vector3.one;
                    iceSprite.size = new Vector2(height * 0.85f, height + 0.1f);
                    PlaceBottomCenter(iceSprite, new Vector3(playerPos.x, playerPos.y - 0.05f, playerPos.z - 0.5f));
                } else {
                    ice.position = playerPos + new Vector3(0, height * 0.5f, 0);
                    ice.rotation = Quaternion.identity;
                    ice.localScale = new Vector3(height * 0.85f, height + 0.1f, 0.6f);
                }
            }

            // Smash Bros shield: shrinks and turns red as it wears down
            SmashBrosGamemode smash = null;
            bool hasShield = mario->IsShielding && !hidden && SmashBrosGamemode.TryGet(f, out smash);
            SetActive(smashShield, hasShield);
            if (hasShield) {
                float health = Mathf.Clamp01(mario->ShieldHealth.AsFloat / Mathf.Max(1f, smash.ShieldMaxHealth.AsFloat));
                float playerHeight = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape.Box.Extents.Y.AsFloat * 2;
                float size = Mathf.Max(0.6f, playerHeight * 1.4f) * Mathf.Lerp(0.55f, 1f, health);
                smashShield.position = playerPos + new Vector3(0, playerHeight * 0.5f, -0.4f);
                smashShield.rotation = Quaternion.identity;
                smashShield.localScale = new Vector3(size, size, size * 0.3f);
                Color color = Color.Lerp(new Color(1f, 0.25f, 0.2f, 0.5f), new Color(0.35f, 0.6f, 1f, 0.4f), health);
                if (mario->SmashShieldFrames <= smash.ParryShieldUpFrames) {
                    color = Color.Lerp(color, new Color(1f, 1f, 1f, 0.8f), 0.7f); // parry window: the shield flashes white
                }
                block.Clear();
                block.SetColor("_BaseColor", color);
                block.SetColor("_Color", color);
                smashShieldRenderer.SetPropertyBlock(block);
            }

            // Smash Bros air dodge / roll afterimages
            UpdateDodgeGhosts(mario, playerPos);

            // Smash Bros launch trail: the burn smoke (same as when dying in lava) behind a player flying from a hit
            if (smashSmoke) {
                bool smashMode = smash != null || SmashBrosGamemode.TryGet(f, out smash);
                float speed = physics != null ? new Vector2(speedX, speedY).magnitude : 0;
                float height = f.Unsafe.TryGetPointer(entity, out PhysicsCollider2D* bodyCollider) ? bodyCollider->Shape.Box.Extents.Y.AsFloat : 0.25f;
                Vector3 smokePos = playerPos + new Vector3(0, height, 0.1f);
                bool teleported = (smokePos - lastTrailPos).sqrMagnitude > 9f;
                smashSmoke.transform.position = smokePos;
                lastTrailPos = smokePos;
                bool emit = smashMode && !hidden && !mario->IsDead && mario->IsInKnockback && mario->SmashHitlagFrames == 0 && speed > 4f && !teleported;
                var emission = smashSmoke.emission;
                if (emission.enabled != emit) {
                    emission.enabled = emit;
                }
                if (emit) {
                    // Thicker the higher the %
                    float danger = Mathf.Clamp01(mario->SmashDamage.AsFloat / 150f);
                    emission.rateOverDistanceMultiplier = 6f + danger * 8f;
                    emission.rateOverTimeMultiplier = 20f + danger * 25f;
                    if (!smashSmoke.isPlaying) {
                        smashSmoke.Play(true);
                    }
                }
            }

            // Pipe marker
            bool hasPipe = mario->PipePlaced && mario->HasPowerup(PowerupState.PipePower);
            SetActive(pipe, hasPipe);
            if (hasPipe) {
                Vector3 pos = mario->PipePosition.ToUnityVector3();
                if (pipeSprite) {
                    // A short green pipe, like the stages' pipes, standing on the ground where it was placed
                    pipe.rotation = Quaternion.identity;
                    pipe.localScale = Vector3.one * 0.5f;
                    PlaceBottomCenter(pipeSprite, new Vector3(pos.x, pos.y, playerPos.z + 0.3f));
                } else {
                    pipe.position = new Vector3(pos.x, pos.y, playerPos.z + 0.3f);
                    pipe.localScale = Vector3.one * 0.55f;
                }
            }
        }

        private bool FindBones(GameObject modelRoot) {
            if (cachedModel && cachedModel.activeInHierarchy && armL && armL.gameObject.activeInHierarchy) {
                return true;
            }
            armL = armR = head = legL = legR = null;
            cachedModel = null;
            foreach (Transform t in modelRoot.GetComponentsInChildren<Transform>(false)) {
                switch (t.name) {
                case "arm_l1": armL = t; break;
                case "arm_r1": armR = t; break;
                case "head": head ??= t; break;
                case "leg_l1": legL = t; break;
                case "leg_r1": legR = t; break;
                }
            }
            if (armL) {
                cachedModel = armL.root.gameObject;
            }
            return armL && armR;
        }

        private void OnMorePowerupUsed(EventMorePowerupUsed e) {
            if (e.Entity != entity || !parent) {
                return;
            }
            SoundEffect sfx = e.Power switch {
                PowerupState.PowPower => SoundEffect.Powerup_MegaMushroom_Groundpound,
                PowerupState.RedShellPower => SoundEffect.Enemy_Shell_Kick,
                PowerupState.CapePower => SoundEffect.Powerup_PropellerMushroom_Start,
                PowerupState.WarpPower => SoundEffect.Player_Sound_PowerupReserveUse,
                PowerupState.PipePower => SoundEffect.World_Pipe_Use,
                PowerupState.IceShieldPower => SoundEffect.Enemy_Generic_Freeze,
                PowerupState.StickyBombPower => SoundEffect.Enemy_Generic_Stomp,
                PowerupState.BobombPower => SoundEffect.Enemy_Bobomb_Explode,
                PowerupState.PiranhaPower => SoundEffect.World_Pipe_Use,
                PowerupState.CloudPower => SoundEffect.Powerup_MiniMushroom_Jump,
                _ => SoundEffect.Player_Sound_PowerupCollect,
            };
            parent.PlaySound(sfx);
        }

        //---Smash Bros effects
        /// <summary>The burn smoke of the lava deaths (Resources/Particle/FireSmoke), reused as the launch trail.</summary>
        private ParticleSystem CreateSmoke() {
            GameObject prefab = Resources.Load<GameObject>("Particle/FireSmoke");
            if (!prefab) {
                return null;
            }
            GameObject go = Instantiate(prefab, transform);
            go.name = "SmashSmokeTrail";
            ParticleSystem ps = go.GetComponent<ParticleSystem>();
            if (!ps) {
                Destroy(go);
                return null;
            }
            foreach (ParticleSystem child in go.GetComponentsInChildren<ParticleSystem>(true)) {
                var main = child.main;
                main.simulationSpace = ParticleSystemSimulationSpace.World; // the smoke stays where it was left
            }
            var emission = ps.emission;
            emission.enabled = false;
            ps.Play(true);
            return ps;
        }

        /// <summary>
        /// Hit: glow + shockwave ring on the victim, sparks flying the way they are launched, screen shake.
        /// "Deadly" hits (strong enough to KO): bigger, orange-red, double ring, "ding" and a full-screen impact frame.
        /// </summary>
        private void OnSmashHit(EventSmashHit e) {
            if (e.Victim != entity || !parent) {
                return;
            }
            Frame f = game.Frames.Predicted;
            float strength = Mathf.Clamp01(e.Hitlag / 12f);
            Vector3 pos = parent.transform.position + new Vector3(0, 0.45f, -1.5f);

            // Launch direction (stored during the hit pause), for the sparks
            float angle = 0, spread = 360;
            if (f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario) && mario->SmashHitlagVelocity.SqrMagnitude > Photon.Deterministic.FP._0_10) {
                Vector2 v = mario->SmashHitlagVelocity.ToUnityVector2();
                angle = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
                spread = 110;
            }

            // Flaming swing crescent along the launch, and a comic impact star on the victim
            float slashSize = e.Deadly ? 3.4f : 1.6f + strength * 1.2f;
            SmashVfx.Quad("Slash", SmashVfx.GetSlashTexture(), false, pos + new Vector3(0, 0, -0.05f), angle + 180f, Color.white,
                new Vector3(slashSize * 0.7f, slashSize * 0.9f, 1), new Vector3(slashSize * 1.15f, slashSize * 1.1f, 1), e.Deadly ? 0.24f : 0.16f);
            if (e.Deadly || strength > 0.35f) {
                float starSize = e.Deadly ? 2.4f : 0.9f + strength * 0.8f;
                SmashVfx.Quad("ImpactStar", SmashVfx.GetImpactStarTexture(), false, pos + new Vector3(0, 0, -0.1f), Random.Range(0f, 360f), Color.white,
                    Vector3.one * starSize * 0.5f, Vector3.one * starSize, e.Deadly ? 0.16f : 0.11f, spin: Random.Range(-90f, 90f));
            }

            if (e.Deadly) {
                Color hot = new(1f, 0.45f, 0.1f, 1f);
                SmashVfx.Glow(pos, new Color(1f, 0.6f, 0.2f, 1f), 0.4f, 2.6f, 0.22f);
                SmashVfx.Ring(pos, hot, 0.3f, 3.2f, 0.3f);
                SmashVfx.Ring(pos, new Color(1f, 0.9f, 0.5f, 1f), 0.2f, 2f, 0.2f);
                SmashVfx.Burst(pos, 22, new Color(1f, 0.95f, 0.5f), hot, 7, 15, 0.12f, 0.22f, 0.2f, 0.4f, angle, spread, stretched: true, drag: 0.15f);
                SmashVfx.Burst(pos, 8, Color.white, new Color(1f, 0.8f, 0.4f), 2, 5, 0.25f, 0.45f, 0.25f, 0.45f);
                parent.PlaySound(SoundEffect.World_Starcoin_Collect); // "ding": this one can KO
                SmashImpactFrame.Play(new Vector3(pos.x, pos.y, 0), strength); // full-screen comic burst for a split second
                GameVisualFx.Pulse(0.6f);
            } else {
                SmashVfx.Glow(pos, new Color(1f, 1f, 0.85f, 0.9f), 0.3f, 1.2f + strength * 1.2f, 0.14f);
                SmashVfx.Ring(pos, new Color(1f, 1f, 1f, 0.9f), 0.2f, 1.3f + strength * 1.4f, 0.18f);
                SmashVfx.Burst(pos, 8 + Mathf.RoundToInt(strength * 10), Color.white, new Color(1f, 0.9f, 0.4f),
                    5, 9 + strength * 4, 0.08f, 0.15f, 0.12f, 0.28f, angle, spread, stretched: true, drag: 0.2f);
            }

            bool involvesLocal = game.PlayerIsLocal(GetPlayer(e.Victim)) || game.PlayerIsLocal(GetPlayer(e.Attacker));
            if (involvesLocal || e.Deadly) {
                CameraAnimator.TriggerScreenshake(0.06f + strength * 0.2f + (e.Deadly ? 0.12f : 0));
            }
        }

        /// <summary>
        /// KO: a pillar of light (violet / cyan, spiral rings, twinkling stars) shooting from the edge of the stage where
        /// the player left toward the stage, strong shake.
        /// </summary>
        private void OnSmashKO(EventSmashKO e) {
            if (e.Entity != entity) {
                return;
            }
            Frame f = game.Frames.Predicted;
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            float minX = stage.StageWorldMin.X.AsFloat + 0.75f, maxX = stage.StageWorldMax.X.AsFloat - 0.75f;
            float minY = Mathf.Max(stage.StageWorldMin.Y.AsFloat, stage.CameraMinPosition.Y.AsFloat) + 0.75f;
            float maxY = Mathf.Max(stage.StageWorldMax.Y.AsFloat, stage.CameraMaxPosition.Y.AsFloat) - 0.75f;
            maxX = Mathf.Max(minX, maxX);
            maxY = Mathf.Max(minY, maxY);
            Vector2 ko = e.Position.ToUnityVector2();
            Vector3 pos = new(Mathf.Clamp(ko.x, minX, maxX), Mathf.Clamp(ko.y, minY, maxY), -5f);

            // Toward the middle of the stage
            Vector3 middle = new((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, pos.z);
            Vector3 dir = middle - pos;
            dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.up;
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;

            // Pillar of light shooting from where the player left toward the stage (violet / cyan), with stars
            Color violet = new(0.78f, 0.3f, 1f, 1f);
            Color cyan = new(0.35f, 0.85f, 1f, 1f);
            SmashVfx.Pillar(pos, dir, violet, cyan, 16f);
            SmashVfx.Ring(pos, Color.Lerp(violet, Color.white, 0.4f), 0.5f, 6f, 0.4f);
            SmashVfx.Burst(pos, 30, Color.white, violet, 8, 18, 0.12f, 0.24f, 0.3f, 0.6f,
                angle, 150, stretched: true, drag: 0.12f);
            CameraAnimator.TriggerScreenshake(0.5f);
            GameVisualFx.Pulse(1f);
        }

        /// <summary>Recovery jump: a shockwave under the feet and a few sparkles.</summary>
        private void OnSmashRecoveryJump(EventSmashRecoveryJump e) {
            if (e.Entity != entity || !parent) {
                return;
            }
            parent.PlaySound(SoundEffect.Powerup_PropellerMushroom_Spin);
            Vector3 feet = parent.transform.position + new Vector3(0, 0.05f, -1.5f);
            SmashVfx.Ring(feet, new Color(0.5f, 0.9f, 1f, 1f), 0.3f, 1.8f, 0.3f, 0.35f);
            SmashVfx.Burst(feet, 12, Color.white, new Color(0.5f, 0.9f, 1f), 2, 5, 0.08f, 0.16f, 0.25f, 0.45f, -90, 150, drag: 0.2f);
        }

        /// <summary>Ledge grab: a little spark at the hands. Climbing up: a dust puff.</summary>
        private void OnSmashLedgeGrab(EventSmashLedgeGrab e) {
            if (e.Entity != entity || !parent) {
                return;
            }
            Frame f = game.Frames.Predicted;
            bool right = f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario) && mario->FacingRight;
            float height = f.Unsafe.TryGetPointer(entity, out PhysicsCollider2D* collider) ? collider->Shape.Box.Extents.Y.AsFloat * 2 : 0.5f;
            if (e.Climbed) {
                parent.PlaySound(SoundEffect.Player_Sound_Jump);
                Vector3 feet = parent.transform.position + new Vector3(0, 0.05f, -1.5f);
                SmashVfx.Burst(feet, 8, new Color(0.9f, 0.9f, 0.85f, 0.8f), new Color(0.7f, 0.7f, 0.65f, 0.6f), 0.5f, 1.8f, 0.2f, 0.35f, 0.3f, 0.5f,
                    90, 160, drag: 0.4f, additive: false);
            } else {
                parent.PlaySound(SoundEffect.Player_Sound_Crouch);
                Vector3 hands = parent.transform.position + new Vector3(right ? 0.25f : -0.25f, height, -1.5f);
                SmashVfx.Glow(hands, new Color(1f, 1f, 0.8f, 0.8f), 0.15f, 0.6f, 0.15f);
                SmashVfx.Burst(hands, 6, Color.white, new Color(1f, 0.95f, 0.6f), 1.5f, 3.5f, 0.06f, 0.12f, 0.15f, 0.3f, 90, 180, drag: 0.3f);
            }
        }

        /// <summary>Air dodge / roll: a whoosh, a puff where it started. The afterimages are drawn in LateUpdate.</summary>
        private void OnSmashDodge(EventSmashDodge e) {
            if (e.Entity != entity || !parent) {
                return;
            }
            Vector3 center = parent.transform.position + new Vector3(0, e.Roll ? 0.2f : 0.4f, -1.5f);
            float back = e.Direction > 0 ? 180 : 0;
            if (e.Roll) {
                parent.PlaySound(SoundEffect.Powerup_BlueShell_Enter);
                SmashVfx.Burst(center + new Vector3(0, -0.15f, 0), 8, new Color(0.9f, 0.9f, 0.85f, 0.8f), new Color(0.7f, 0.7f, 0.65f, 0.6f),
                    0.8f, 2.2f, 0.18f, 0.32f, 0.25f, 0.45f, back, 70, drag: 0.4f, additive: false);
            } else {
                parent.PlaySound(SoundEffect.Player_Sound_WallJump);
                SmashVfx.Ring(center, new Color(0.6f, 0.95f, 1f, 0.9f), 0.3f, 1.6f, 0.2f);
                SmashVfx.Burst(center, 12, Color.white, new Color(0.55f, 0.9f, 1f), 3, 7, 0.06f, 0.12f, 0.15f, 0.3f, back, 50, stretched: true, drag: 0.2f);
            }
            lastGhostTime = 0;
        }

        /// <summary>Parry: bright white / cyan flash, double ring, a "clang", short freeze-frame shake.</summary>
        private void OnSmashParry(EventSmashParry e) {
            if (e.Entity != entity || !parent) {
                return;
            }
            Vector3 pos = parent.transform.position + new Vector3(0, 0.45f, -1.6f);
            Color cyan = new(0.45f, 0.95f, 1f, 1f);
            parent.PlaySound(SoundEffect.Powerup_HammerSuit_Bounce);
            GameVisualFx.Pulse(0.35f);
            parent.PlaySound(SoundEffect.World_Starcoin_Collect);
            SmashVfx.Glow(pos, new Color(0.85f, 1f, 1f, 1f), 0.5f, 3f, 0.25f);
            SmashVfx.Ring(pos, cyan, 0.4f, 3.4f, 0.3f);
            SmashVfx.Ring(pos, Color.white, 0.3f, 2.2f, 0.22f);
            SmashVfx.Burst(pos, 18, Color.white, cyan, 4, 10, 0.1f, 0.2f, 0.25f, 0.5f, stars: true, drag: 0.2f);
            bool involvesLocal = game.PlayerIsLocal(GetPlayer(e.Entity)) || game.PlayerIsLocal(GetPlayer(e.Attacker));
            CameraAnimator.TriggerScreenshake(involvesLocal ? 0.2f : 0.08f);
        }

        /// <summary>While dodging: faint cyan afterimages left behind (intangible).</summary>
        private void UpdateDodgeGhosts(MarioPlayer* mario, Vector3 playerPos) {
            if (mario->SmashDodgeFrames == 0 || mario->IsDead) {
                return;
            }
            if (Time.time - lastGhostTime < 0.035f) {
                return;
            }
            lastGhostTime = Time.time;
            Vector3 center = playerPos + new Vector3(0, mario->SmashDodgeIsRoll ? 0.25f : 0.4f, -1.4f);
            SmashVfx.Glow(center, new Color(0.5f, 0.9f, 1f, 0.55f), 0.9f, 0.6f, 0.22f);
            SmashVfx.Glow(center, new Color(1f, 1f, 1f, 0.35f), 0.45f, 0.3f, 0.15f);
        }

        private PlayerRef GetPlayer(EntityRef e) {
            Frame f = game.Frames.Predicted;
            return f.Unsafe.TryGetPointer(e, out MarioPlayer* m) ? m->PlayerRef : PlayerRef.None;
        }

        //---Shared resources
        private static Material GetLit() {
            if (litMaterial) {
                return litMaterial;
            }
            Shader shader = Shader.Find("Universal Render Pipeline/Simple Lit")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Sprites/Default");
            litMaterial = new Material(shader) { name = "MorePowerupsLit" };
            return litMaterial;
        }

        private static Material GetTransparent() {
            if (transparentMaterial) {
                return transparentMaterial;
            }
            // Same shader as the BBL / bat (unlit particles), which supports transparency
            Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                ?? Shader.Find("Sprites/Default");
            transparentMaterial = new Material(shader) { name = "MorePowerupsTransparent" };
            if (transparentMaterial.HasProperty("_Surface")) {
                transparentMaterial.SetFloat("_Surface", 1);
                transparentMaterial.SetFloat("_Blend", 0);
                transparentMaterial.SetFloat("_SrcBlend", (float) UnityEngine.Rendering.BlendMode.SrcAlpha);
                transparentMaterial.SetFloat("_DstBlend", (float) UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                transparentMaterial.SetFloat("_ZWrite", 0);
                transparentMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                transparentMaterial.renderQueue = (int) UnityEngine.Rendering.RenderQueue.Transparent;
            }
            return transparentMaterial;
        }

        private static Mesh GetCapeMesh() {
            if (capeMesh) {
                return capeMesh;
            }
            // A cape hanging down from (0,0,0): width 1 at the bottom, 0.6 at the top, length 1, slightly curved,
            // two-sided (red outside, golden inside via vertex colors on the back faces).
            const int rows = 5;
            var vertices = new System.Collections.Generic.List<Vector3>();
            var colors = new System.Collections.Generic.List<Color>();
            var triangles = new System.Collections.Generic.List<int>();
            for (int side = 0; side < 2; side++) {
                int start = vertices.Count;
                for (int r = 0; r <= rows; r++) {
                    float t = r / (float) rows;
                    float halfWidth = Mathf.Lerp(0.3f, 0.5f, t);
                    float curve = Mathf.Sin(t * Mathf.PI * 0.5f) * 0.15f;
                    vertices.Add(new Vector3(-halfWidth, -t, curve + 0.05f * Mathf.Abs(Mathf.Sin(t * 6))));
                    vertices.Add(new Vector3(halfWidth, -t, curve + 0.05f * Mathf.Abs(Mathf.Sin(t * 6))));
                    float shade = side == 0 ? 0.85f + 0.15f * (1 - t) : 1f;
                    Color c = side == 0 ? new Color(shade, shade, shade) : new Color(1f, 4.5f, 1.2f) * 0.25f;
                    colors.Add(c); colors.Add(c);
                }
                for (int r = 0; r < rows; r++) {
                    int a = start + r * 2;
                    if (side == 0) {
                        triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                    } else {
                        triangles.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
                    }
                }
            }
            capeMesh = new Mesh { name = "Cape" };
            capeMesh.SetVertices(vertices);
            capeMesh.SetColors(colors);
            capeMesh.SetTriangles(triangles, 0);
            capeMesh.RecalculateNormals();
            capeMesh.RecalculateBounds();
            return capeMesh;
        }
    }
}
