using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// Bomb Smash rules (only enabled while the BombSmashGamemode is active):
    /// - Powerup button = throw a lit Bob-omb (hold Down / crouch to drop it at your feet).
    /// - Players never take damage (every Powerdown is cancelled).
    /// - Bob-omb explosions push players away instead of hurting them.
    /// - Thrown Bob-ombs are cleaned up after exploding (they never respawn).
    /// </summary>
    public unsafe class BombSmashSystem : SystemMainThread, ISignalOnMarioPlayerTakeDamage, ISignalOnBobombExplodeEntity {

        // Frames an exploded thrown Bob-omb is kept (invisible) so the explosion effect can play.
        private const int DestroyDelayFrames = 120;

        public override bool StartEnabled => false;

        public override void Update(Frame f) {
            if (f.Global->GameState != GameState.Playing
                || !TryGetGamemode(f, out BombSmashGamemode gamemode)) {
                return;
            }

            BombThrowSettings settings = new() {
                Prototype = gamemode.BobombPrototype,
                CooldownFrames = gamemode.ThrowCooldownFrames,
                MaxBombs = gamemode.MaxBombsPerPlayer,
                SpeedX = gamemode.ThrowSpeedX,
                SpeedY = gamemode.ThrowSpeedY,
                FuseFrames = gamemode.FuseFrames,
                ExplosionRadius = gamemode.ExplosionRadius,
            };
            foreach ((var marioEntity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (mario->IsDead || mario->IsRespawning) {
                    // New life: knockback % back to 0, the special bomb is lost
                    mario->SmashDamage = 0;
                    mario->BombSmashSpecial = 0;
                    continue;
                }
                if (TryThrowBomb(f, settings, marioEntity, mario, out EntityRef bomb) && mario->BombSmashSpecial != 0) {
                    MakeSpecial(f, gamemode, bomb, (BombSmashGamemode.SpecialBombType) mario->BombSmashSpecial);
                    mario->BombSmashSpecial = 0;
                }
            }

            UpdateThrownBombs(f, gamemode);
            UpdatePickups(f, gamemode);
            // Exploded thrown bombs are cleaned up by SpecialPowerupSystem (always enabled).
        }

        //---Special bombs
        private static void MakeSpecial(Frame f, BombSmashGamemode gamemode, EntityRef bomb, BombSmashGamemode.SpecialBombType type) {
            if (!f.Unsafe.TryGetPointer(bomb, out Bobomb* bobomb) || !f.Unsafe.TryGetPointer(bomb, out Enemy* enemy)) {
                return;
            }
            f.Add(bomb, new SpecialBomb { Type = (byte) type });
            switch (type) {
            case BombSmashGamemode.SpecialBombType.Mega:
                bobomb->ExplosionRadius *= gamemode.MegaRadiusMultiplier;
                break;
            case BombSmashGamemode.SpecialBombType.Sticky:
                enemy->IgnorePlayerWhenRespawning = true; // sticky bomb (MorePowerups.UpdateThrownStickyBombs)
                break;
            }
        }

        private static BombSmashGamemode.SpecialBombType GetSpecialType(Frame f, EntityRef bomb) {
            return f.Unsafe.TryGetPointer(bomb, out SpecialBomb* special) ? (BombSmashGamemode.SpecialBombType) special->Type : BombSmashGamemode.SpecialBombType.None;
        }

        /// <summary>
        /// Thrown bombs: bounce on the ground; exploded cluster bombs split into small bombs.
        /// </summary>
        private static void UpdateThrownBombs(Frame f, BombSmashGamemode gamemode) {
            Span<EntityRef> clusters = stackalloc EntityRef[8];
            int clusterCount = 0;

            foreach ((var entity, var bobomb) in f.Unsafe.GetComponentBlockIterator<Bobomb>()) {
                if (f.Has<BombPickup>(entity)
                    || !f.Unsafe.TryGetPointer(entity, out Enemy* enemy)
                    || !IsThrownBomb(f, entity, enemy)) {
                    continue;
                }

                if (f.Unsafe.TryGetPointer(entity, out SpecialBomb* special) && !special->Exploded && enemy->IsDead && !enemy->IsActive) {
                    special->Exploded = true;
                    if ((BombSmashGamemode.SpecialBombType) special->Type == BombSmashGamemode.SpecialBombType.Cluster && clusterCount < clusters.Length) {
                        clusters[clusterCount++] = entity;
                    }
                    continue;
                }

                if (!enemy->IsAlive || bobomb->CurrentDetonationFrames == 0 || enemy->IgnorePlayerWhenRespawning
                    || !f.Unsafe.TryGetPointer(entity, out Holdable* holdable) || f.Exists(holdable->Holder)
                    || !f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics)) {
                    continue;
                }
                // Bounce (small)
                if (physics->IsTouchingGround && physics->PreviousFrameVelocity.Y < -gamemode.BounceMinFallSpeed) {
                    physics->Velocity.Y = -physics->PreviousFrameVelocity.Y * gamemode.BounceFactor;
                    physics->IsTouchingGround = false;
                } else if (physics->IsTouchingGround) {
                    // Stops quickly once on the ground (the Bob-omb's own friction lets it slide far)
                    physics->Velocity.X *= gamemode.GroundFriction;
                }
                // Walls: BobombSystem sends it back at full speed, absorb most of it
                if (physics->IsTouchingLeftWall || physics->IsTouchingRightWall) {
                    physics->Velocity.X *= gamemode.WallBounceFactor;
                }

                // Direct hit: a flying bomb explodes as soon as it touches an opponent
                if (gamemode.ExplodeOnPlayerContact && bobomb->CurrentDetonationFrames > 1
                    && physics->Velocity.SqrMagnitude >= gamemode.ContactMinSpeed * gamemode.ContactMinSpeed
                    && TouchesOpponent(f, entity, holdable->PreviousHolder)) {
                    bobomb->CurrentDetonationFrames = 1; // explodes next frame (BobombSystem)
                }
            }

            for (int i = 0; i < clusterCount; i++) {
                EntityRef entity = clusters[i];
                var bobomb = f.Unsafe.GetPointer<Bobomb>(entity);
                FPVector2 position = f.Unsafe.GetPointer<Transform2D>(entity)->Position + new FPVector2(0, FP._0_25);
                EntityRef owner = f.Unsafe.TryGetPointer(entity, out Holdable* holdable) ? holdable->PreviousHolder : EntityRef.None;
                FP radius = bobomb->ExplosionRadius * gamemode.ClusterRadiusMultiplier;
                int count = Math.Max(1, gamemode.ClusterCount);
                for (int j = 0; j < count; j++) {
                    // Spread from left to right
                    FP t = count == 1 ? 0 : (FP) j / (count - 1) * 2 - 1;
                    SpawnBomb(f, gamemode.BobombPrototype, position, new FPVector2(t * 4, 6 - FPMath.Abs(t)), owner,
                        (ushort) (gamemode.ClusterFuseFrames + j * 6), radius);
                }
            }
        }

        /// <summary>
        /// A bomb overlaps an opponent of its thrower (not the thrower, not a teammate, not someone stomping it from above:
        /// that's the "send it back" move).
        /// </summary>
        private static bool TouchesOpponent(Frame f, EntityRef bomb, EntityRef thrower) {
            var bombTransform = f.Unsafe.GetPointer<Transform2D>(bomb);
            if (!f.Unsafe.TryGetPointer(bomb, out PhysicsCollider2D* bombCollider)) {
                return false;
            }
            FPVector2 bombCenter = bombTransform->Position + bombCollider->Shape.Centroid;
            FPVector2 bombExtents = bombCollider->Shape.Box.Extents;
            bool teams = f.Global->Rules.TeamsEnabled;
            byte? throwerTeam = f.Unsafe.TryGetPointer(thrower, out MarioPlayer* throwerMario) ? throwerMario->GetTeam(f) : null;

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (entity == thrower || mario->IsDead || mario->IsRespawning || f.Exists(mario->CurrentPipe)
                    || (teams && throwerTeam.HasValue && mario->GetTeam(f) == throwerTeam)) {
                    continue;
                }
                var transform = f.Unsafe.GetPointer<Transform2D>(entity);
                var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;
                QuantumUtils.UnwrapWorldLocations(f, bombCenter, transform->Position + shape.Centroid, out FPVector2 b, out FPVector2 p);
                FPVector2 diff = p - b;
                if (FPMath.Abs(diff.X) > shape.Box.Extents.X + bombExtents.X || FPMath.Abs(diff.Y) > shape.Box.Extents.Y + bombExtents.Y) {
                    continue;
                }
                // Coming down on top of the bomb: let the stomp / send-back happen
                if (diff.Y > shape.Box.Extents.Y && f.Unsafe.GetPointer<PhysicsObject>(entity)->Velocity.Y <= 0) {
                    continue;
                }
                return true;
            }
            return false;
        }

        private static EntityRef SpawnBomb(Frame f, AssetRef<EntityPrototype> prototype, FPVector2 position, FPVector2 velocity,
            EntityRef owner, ushort fuseFrames, FP radius) {

            if (!prototype.IsValid) {
                return EntityRef.None;
            }
            EntityRef entity = f.Create(prototype);
            if (!f.Unsafe.TryGetPointer(entity, out Bobomb* bobomb)
                || !f.Unsafe.TryGetPointer(entity, out Enemy* enemy)
                || !f.Unsafe.TryGetPointer(entity, out Holdable* holdable)
                || !f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics)) {
                f.Destroy(entity);
                return EntityRef.None;
            }
            enemy->Spawnpoint = position;
            enemy->Respawn(f, entity);
            enemy->Spawnpoint = FPVector2.Zero;
            enemy->DisableRespawning = true;
            enemy->IgnoreOffscreen = true;
            enemy->FacingRight = velocity.X >= 0;
            if (radius > 0) {
                bobomb->ExplosionRadius = radius;
            }
            bobomb->CurrentDetonationFrames = (ushort) Math.Max(1, (int) fuseFrames);
            holdable->PreviousHolder = owner;
            physics->Velocity = velocity;
            if (fuseFrames > 0) {
                f.Events.BobombLit(entity, false);
            }
            return entity;
        }

        //---Pickups falling from the sky
        private static void UpdatePickups(Frame f, BombSmashGamemode gamemode) {
            // Lifetime / collected
            Span<EntityRef> toDestroy = stackalloc EntityRef[8];
            int destroyCount = 0;
            int pickups = 0;
            foreach ((var entity, var pickup) in f.Unsafe.GetComponentBlockIterator<BombPickup>()) {
                bool collected = f.Unsafe.TryGetPointer(entity, out Enemy* enemy) && !enemy->IsActive;
                if ((collected || --pickup->LifeFrames == 0) && destroyCount < toDestroy.Length) {
                    toDestroy[destroyCount++] = entity;
                } else {
                    pickups++;
                }
            }
            for (int i = 0; i < destroyCount; i++) {
                f.Destroy(toDestroy[i]);
            }

            // Spawning
            if (gamemode.SpecialBombIntervalSeconds <= 0 || --f.Global->BombPickupTimer > 0) {
                return;
            }
            int interval = Math.Max(1, FPMath.RoundToInt(gamemode.SpecialBombIntervalSeconds * f.UpdateRate));
            f.Global->BombPickupTimer = interval + f.RNG->Next(0, interval / 2 + 1);
            if (pickups >= gamemode.MaxSpecialPickups) {
                return;
            }
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            if (!TripleTSystem.TryFindSkyItemSpot(f, stage, out FPVector2 spot)) {
                f.Global->BombPickupTimer = f.UpdateRate; // no safe spot: try again in a second
                return;
            }

            EntityRef pickupEntity = SpawnBomb(f, gamemode.BobombPrototype, spot, FPVector2.Zero, EntityRef.None, 0, 0);
            if (!f.Exists(pickupEntity)) {
                return;
            }
            var bomb = f.Unsafe.GetPointer<Bobomb>(pickupEntity);
            bomb->CurrentDetonationFrames = 0; // not lit
            bomb->Speed = 0;                    // doesn't walk
            f.Add(pickupEntity, new BombPickup {
                Type = (byte) f.RNG->Next(1, BombSmashGamemode.SpecialBombTypeCount + 1),
                LifeFrames = (ushort) Math.Clamp(FPMath.RoundToInt(gamemode.PickupLifeSeconds * f.UpdateRate), 1, ushort.MaxValue),
            });
        }

        /// <summary>
        /// Called by BobombSystem when a player touches a Bob-omb: special bomb pickups give one special throw.
        /// </summary>
        public static bool TryCollectPickup(Frame f, EntityRef bombEntity, EntityRef marioEntity) {
            if (!f.Unsafe.TryGetPointer(bombEntity, out BombPickup* pickup)) {
                return false;
            }
            var enemy = f.Unsafe.GetPointer<Enemy>(bombEntity);
            var mario = f.Unsafe.GetPointer<MarioPlayer>(marioEntity);
            if (!enemy->IsActive || mario->IsDead || mario->IsRespawning) {
                return true; // already taken: no other interaction either
            }
            mario->BombSmashSpecial = pickup->Type;
            enemy->IsActive = false; // destroyed next update (UpdatePickups)
            enemy->IsDead = true;
            f.Unsafe.GetPointer<Interactable>(bombEntity)->ColliderDisabled = true;
            f.Events.BombPickupCollected(marioEntity, pickup->Type);
            return true;
        }

        /// <summary>
        /// Called by BobombSystem when a player lands on a lit bomb: it is sent back the way the player faces,
        /// and now belongs to them.
        /// </summary>
        public static bool TryReturnBomb(Frame f, EntityRef bombEntity, EntityRef marioEntity, bool fromAbove) {
            if (!fromAbove || !TryGetGamemode(f, out BombSmashGamemode gamemode) || !gamemode.ReturnBombs) {
                return false;
            }
            var mario = f.Unsafe.GetPointer<MarioPlayer>(marioEntity);
            var marioPhysics = f.Unsafe.GetPointer<PhysicsObject>(marioEntity);
            if (marioPhysics->IsTouchingGround || marioPhysics->Velocity.Y > 0
                || !f.Unsafe.TryGetPointer(bombEntity, out Bobomb* bobomb) || bobomb->CurrentDetonationFrames == 0) {
                return false;
            }

            int direction = mario->FacingRight ? 1 : -1;
            var enemy = f.Unsafe.GetPointer<Enemy>(bombEntity);
            var holdable = f.Unsafe.GetPointer<Holdable>(bombEntity);
            enemy->FacingRight = direction > 0;
            holdable->PreviousHolder = marioEntity;
            holdable->IgnoreOwnerFrames = 15;
            bobomb->CurrentDetonationFrames = (ushort) Math.Max(bobomb->CurrentDetonationFrames, gamemode.ReturnMinFuseFrames);
            f.Unsafe.GetPointer<PhysicsObject>(bombEntity)->Velocity = new FPVector2(gamemode.ReturnSpeedX * direction, gamemode.ReturnSpeedY);

            mario->DoEntityBounce = true;
            mario->IsGroundpounding = false;
            mario->IsDrilling = false;
            f.Events.PlayComboSound(bombEntity, 1);
            return true;
        }

        public struct BombThrowSettings {
            public AssetRef<EntityPrototype> Prototype;
            public byte CooldownFrames;
            public int MaxBombs;
            public FP SpeedX, SpeedY;
            public ushort FuseFrames; // 0 = the Bob-omb's own fuse
            public FP ExplosionRadius; // 0 = the Bob-omb's own radius
            // Powerups: use MarioPlayer.CustomThrowCooldownFrames instead of ProjectileDelayFrames, so a fused
            // fire flower (or other power) firing on the same button press doesn't block the throw.
            public bool UseCustomCooldown;
        }

        private static bool TryGetGamemode(Frame f, out BombSmashGamemode gamemode) {
            if (f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset) && asset is BombSmashGamemode bombSmash) {
                gamemode = bombSmash;
                return true;
            }
            gamemode = null;
            return false;
        }

        public static bool TryThrowBomb(Frame f, in BombThrowSettings gamemode, EntityRef marioEntity, MarioPlayer* mario) {
            return TryThrowBomb(f, gamemode, marioEntity, mario, out _);
        }

        public static bool TryThrowBomb(Frame f, in BombThrowSettings gamemode, EntityRef marioEntity, MarioPlayer* mario, out EntityRef thrownBomb) {
            thrownBomb = EntityRef.None;
            if (!mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning || !gamemode.Prototype.IsValid) {
                return false;
            }

            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return false;
            }

            byte cooldown = gamemode.UseCustomCooldown ? mario->CustomThrowCooldownFrames : mario->ProjectileDelayFrames;
            if (cooldown > 0
                || mario->IsInKnockback
                || mario->IsGroundpounding
                || mario->MegaMushroomStartFrames > 0
                || f.Exists(mario->CurrentPipe)
                || f.Exists(mario->HeldEntity)
                || f.Unsafe.GetPointer<Freezable>(marioEntity)->IsFrozen(f)
                || CountActiveBombs(f, marioEntity) >= gamemode.MaxBombs) {
                return false;
            }

            var marioTransform = f.Unsafe.GetPointer<Transform2D>(marioEntity);
            var marioPhysics = f.Unsafe.GetPointer<PhysicsObject>(marioEntity);
            bool drop = mario->IsCrouching || input.Down.IsDown;
            int direction = mario->FacingRight ? 1 : -1;

            EntityRef bombEntity = f.Create(gamemode.Prototype);
            if (!f.Unsafe.TryGetPointer(bombEntity, out Bobomb* bobomb)
                || !f.Unsafe.TryGetPointer(bombEntity, out Enemy* enemy)
                || !f.Unsafe.TryGetPointer(bombEntity, out Holdable* holdable)
                || !f.Unsafe.TryGetPointer(bombEntity, out PhysicsObject* bombPhysics)
                || !f.Unsafe.TryGetPointer(bombEntity, out PhysicsCollider2D* bombCollider)) {
                // Wrong prototype assigned: don't leave a broken entity behind.
                f.Destroy(bombEntity);
                return false;
            }

            FPVector2 spawnPos = marioTransform->Position;
            if (!drop) {
                FPVector2 inFront = spawnPos + new FPVector2(FP._0_25 * direction, FP._0_25);
                if (!PhysicsObjectSystem.BoxInGround(f, inFront, bombCollider->Shape, entity: bombEntity)) {
                    spawnPos = inFront;
                }
            }

            // Activate it like a respawn (unfreezes physics, enables collider, resets holdable)...
            enemy->Spawnpoint = spawnPos;
            enemy->Respawn(f, bombEntity);
            // ...then mark it as script-spawned: zero spawnpoint + no respawn = EnemySystem destroys it if it falls off.
            enemy->Spawnpoint = FPVector2.Zero;
            enemy->DisableRespawning = true;
            enemy->IgnoreOffscreen = true;
            enemy->FacingRight = mario->FacingRight;

            if (gamemode.ExplosionRadius > 0) {
                bobomb->ExplosionRadius = gamemode.ExplosionRadius;
            }
            bobomb->CurrentDetonationFrames = gamemode.FuseFrames > 0 ? gamemode.FuseFrames : bobomb->DetonationFrames;
            if (bobomb->CurrentDetonationFrames == 0) {
                bobomb->CurrentDetonationFrames = 1;
            }

            // The thrower "owns" the bomb: used for the per-player limit and kill credit.
            holdable->PreviousHolder = marioEntity;
            holdable->IgnoreOwnerFrames = 15;

            bombPhysics->Velocity = drop
                ? FPVector2.Zero
                : new FPVector2((gamemode.SpeedX + FPMath.Abs(marioPhysics->Velocity.X) / 3) * direction, gamemode.SpeedY);

            if (gamemode.UseCustomCooldown) {
                mario->CustomThrowCooldownFrames = gamemode.CooldownFrames;
            } else {
                mario->ProjectileDelayFrames = gamemode.CooldownFrames;
            }

            f.Events.BobombLit(bombEntity, false);
            f.Events.MarioPlayerThrewObject(marioEntity, bombEntity);
            thrownBomb = bombEntity;
            return true;
        }

        public static bool IsThrownBomb(Frame f, EntityRef entity, Enemy* enemy) {
            return enemy->DisableRespawning && enemy->Spawnpoint == FPVector2.Zero && !f.Has<MapEntityLink>(entity);
        }

        public static int CountActiveBombs(Frame f, EntityRef marioEntity) {
            int count = 0;
            foreach ((var entity, _) in f.Unsafe.GetComponentBlockIterator<Bobomb>()) {
                if (!f.Unsafe.TryGetPointer(entity, out Enemy* enemy)
                    || !f.Unsafe.TryGetPointer(entity, out Holdable* holdable)
                    || !IsThrownBomb(f, entity, enemy)
                    || !enemy->IsAlive) {
                    continue;
                }

                if (holdable->PreviousHolder == marioEntity || holdable->Holder == marioEntity) {
                    count++;
                }
            }
            return count;
        }

        public static void CleanupExplodedBombs(Frame f) {
            Span<EntityRef> toDestroy = stackalloc EntityRef[32];
            int destroyCount = 0;

            foreach ((var entity, _) in f.Unsafe.GetComponentBlockIterator<Bobomb>()) {
                if (!f.Unsafe.TryGetPointer(entity, out Enemy* enemy)
                    || !IsThrownBomb(f, entity, enemy)
                    || enemy->IsActive) {
                    continue;
                }

                // Exploded: Explode() set RespawnTimer, which EnemySystem doesn't tick (respawning is disabled).
                enemy->RespawnTimer--;
                if (enemy->RespawnTimer <= 420 - DestroyDelayFrames && destroyCount < toDestroy.Length) {
                    toDestroy[destroyCount++] = entity;
                }
            }

            for (int i = 0; i < destroyCount; i++) {
                f.Destroy(toDestroy[i]);
            }
        }

        public void OnMarioPlayerTakeDamage(Frame f, EntityRef entity, ref QBoolean keepDamage) {
            // Nobody takes damage in Bomb Smash: you only lose a life by falling.
            keepDamage = false;
        }

        public void OnBobombExplodeEntity(Frame f, EntityRef bobombEntity, EntityRef entity) {
            if (!TryGetGamemode(f, out BombSmashGamemode gamemode)) {
                return;
            }

            // Chain reaction: the blast sets off the bombs around it (not the pickups)
            if (f.Unsafe.TryGetPointer(entity, out Bobomb* otherBomb)) {
                if (gamemode.ChainReaction && !f.Has<BombPickup>(entity)
                    && f.Unsafe.TryGetPointer(entity, out Enemy* otherEnemy) && otherEnemy->IsAlive) {
                    ushort delay = (ushort) Math.Max(1, (int) gamemode.ChainDelayFrames);
                    if (otherBomb->CurrentDetonationFrames == 0) {
                        otherBomb->CurrentDetonationFrames = delay;
                        otherEnemy->IgnoreOffscreen = true;
                        f.Events.BobombLit(entity, false);
                    } else if (otherBomb->CurrentDetonationFrames > delay) {
                        otherBomb->CurrentDetonationFrames = delay;
                    }
                }
                return;
            }

            if (!f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)
                || mario->IsDead) {
                return;
            }
            BombSmashGamemode.SpecialBombType special = GetSpecialType(f, bobombEntity);

            // Cumulative knockback: the blast adds % (Mega: x1.5), the launch grows with it
            FP added = gamemode.BlastDamagePercent * (special == BombSmashGamemode.SpecialBombType.Mega ? FP._1_50 : FP._1);
            mario->SmashDamage = FPMath.Min(mario->SmashDamage + added, gamemode.MaxBlastPercent);
            FP launch = 1 + mario->SmashDamage / 100 * gamemode.BlastKnockbackGrowth;

            if (special == BombSmashGamemode.SpecialBombType.Ice) {
                // Ice bomb: frozen in an ice block instead of being pushed
                if (!f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {
                    IceBlockSystem.Freeze(f, entity);
                }
                return;
            }

            // "Bomb knockback" room rule, in % (0 = explosions don't push at all).
            int knockbackPercent = f.Global->Rules.BombKnockbackPercent;
            if (knockbackPercent <= 0) {
                return;
            }
            FP knockbackMultiplier = (FP) knockbackPercent / 100;

            var bombTransform = f.Unsafe.GetPointer<Transform2D>(bobombEntity);
            var marioTransform = f.Unsafe.GetPointer<Transform2D>(entity);
            QuantumUtils.UnwrapWorldLocations(f, bombTransform->Position, marioTransform->Position, out FPVector2 bombPos, out FPVector2 marioPos);
            bool fromRight = bombPos.X > marioPos.X;

            // Credit the thrower (if any) as the attacker.
            EntityRef attacker = bobombEntity;
            if (f.Unsafe.TryGetPointer(bobombEntity, out Holdable* holdable) && f.Exists(holdable->PreviousHolder)) {
                attacker = holdable->PreviousHolder;
            }

            if (mario->DoKnockback(f, entity, fromRight, 0, KnockbackStrength.Groundpound, attacker, bypassDamageInvincibility: true)) {
                var physicsObject = f.Unsafe.GetPointer<PhysicsObject>(entity);
                physicsObject->Velocity = new FPVector2(
                    gamemode.BlastSpeedX * knockbackMultiplier * launch * (fromRight ? -1 : 1),
                    gamemode.BlastSpeedY * knockbackMultiplier * launch);
            }
        }
    }
}
