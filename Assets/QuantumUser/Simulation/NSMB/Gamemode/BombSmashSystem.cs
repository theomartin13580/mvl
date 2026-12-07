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
                TryThrowBomb(f, settings, marioEntity, mario);
            }
            // Exploded thrown bombs are cleaned up by SpecialPowerupSystem (always enabled).
        }

        public struct BombThrowSettings {
            public AssetRef<EntityPrototype> Prototype;
            public byte CooldownFrames;
            public int MaxBombs;
            public FP SpeedX, SpeedY;
            public ushort FuseFrames; // 0 = the Bob-omb's own fuse
            public FP ExplosionRadius; // 0 = the Bob-omb's own radius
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
            if (!mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning || !gamemode.Prototype.IsValid) {
                return false;
            }

            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return false;
            }

            if (mario->ProjectileDelayFrames > 0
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

            mario->ProjectileDelayFrames = gamemode.CooldownFrames;

            f.Events.BobombLit(bombEntity, false);
            f.Events.MarioPlayerThrewObject(marioEntity, bombEntity);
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
            if (!f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)
                || mario->IsDead
                || !TryGetGamemode(f, out BombSmashGamemode gamemode)) {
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
                    gamemode.BlastSpeedX * knockbackMultiplier * (fromRight ? -1 : 1),
                    gamemode.BlastSpeedY * knockbackMultiplier);
            }
        }
    }
}
