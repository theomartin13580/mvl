using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// More custom powerups (big Mario + an ability, lost when taking damage, all can be fused / upgraded):
    ///  - POW (button): every opponent standing on the ground nearby is knocked back and drops a star. Single use
    ///    (upgraded: twice);
    ///  - Red Shell (button): kicks a red shell that chases the nearest opponent for a few seconds;
    ///  - Cape (button + jump held): glide while holding jump, one upward boost per jump with the button;
    ///  - Warp (button): swap places with a random opponent (long cooldown);
    ///  - Pipe (button): first press places a pipe, the next one brings you back to it;
    ///  - Ice Shield (button): frozen and invulnerable for a short time;
    ///  - Gold Coin (passive): running makes coins;
    ///  - Sticky Bomb (button): throws a Bob-omb that sticks to the first opponent it touches and explodes after 3 s
    ///    (they can pass it to another player by touching them); a miss explodes normally. Single use (upgraded: twice);
    ///  - Piranha (button): plants a piranha plant that bites the other players for a few seconds;
    ///  - Cloud (button, in the air): stand on a cloud for a moment, 3 times per jump;
    ///  - Fire Snake (passive): running leaves a trail of fireballs.
    /// With two powers that use the button, one press triggers both (PowerupFusion.ButtonPressed).
    /// Settings are on the SpecialPowerupAsset of each item.
    /// </summary>
    public static unsafe class MorePowerups {

        public static bool Handles(PowerupState state) {
            return state is PowerupState.PowPower or PowerupState.RedShellPower or PowerupState.CapePower
                or PowerupState.WarpPower or PowerupState.PipePower or PowerupState.IceShieldPower
                or PowerupState.GoldCoinPower or PowerupState.StickyBombPower or PowerupState.PiranhaPower
                or PowerupState.CloudPower or PowerupState.FireSnakePower;
        }

        //---Per player, per frame (before the powers)
        public static void UpdateTimers(Frame f, EntityRef entity, MarioPlayer* mario) {
            QuantumUtils.Decrement(ref mario->ItemCooldownFrames);

            if (mario->IceShieldFrames > 0) {
                if (!mario->HasPowerup(PowerupState.IceShieldPower) || mario->IsDead) {
                    mario->IceShieldFrames = 0;
                } else {
                    QuantumUtils.Decrement(ref mario->IceShieldFrames);
                    if (f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics)) {
                        physics->Velocity.X = 0;
                        if (physics->Velocity.Y > 0) {
                            physics->Velocity.Y = 0;
                        }
                    }
                }
            }

            if (!mario->HasPowerup(PowerupState.PipePower)) {
                mario->PipePlaced = false;
            }
            if (!mario->HasPowerup(PowerupState.CloudPower) || mario->IsDead) {
                mario->CloudFrames = 0;
            }

            UpdateStickyBomb(f, entity, mario);
        }

        //---Per player, per power
        public static void UpdatePower(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PowerupState state) {
            if (!mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning) {
                return;
            }
            Input input = *f.GetPlayerInput(mario->PlayerRef);
            bool pressed = PowerupFusion.IsButtonPower(state) && PowerupFusion.ButtonPressed(mario, state, input);
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);

            switch (state) {
            case PowerupState.PowPower:
                if (pressed && CanUse(f, entity, mario)) {
                    UsePow(f, asset, entity, mario);
                }
                break;
            case PowerupState.RedShellPower:
                if (pressed && CanUse(f, entity, mario)) {
                    ThrowRedShell(f, asset, entity, mario);
                }
                break;
            case PowerupState.CapePower:
                UpdateCape(f, asset, entity, mario, physics, input, pressed);
                break;
            case PowerupState.WarpPower:
                if (pressed && CanUse(f, entity, mario)) {
                    Warp(f, asset, entity, mario);
                }
                break;
            case PowerupState.PipePower:
                if (pressed && CanUse(f, entity, mario)) {
                    UsePipe(f, asset, entity, mario);
                }
                break;
            case PowerupState.IceShieldPower:
                if (pressed && mario->IceShieldFrames == 0 && CanUse(f, entity, mario)) {
                    bool upgraded = mario->IsUpgraded(state);
                    mario->IceShieldFrames = Frames(f, asset.IceShieldSeconds * (upgraded ? FP._1_50 : FP._1));
                    mario->ItemCooldownFrames = (ushort) Math.Max(mario->IceShieldFrames, Frames(f, asset.IceShieldCooldownSeconds * (upgraded ? FP._0_75 : FP._1)));
                    mario->IsGroundpounding = false;
                    mario->IsPropellerFlying = false;
                    f.Events.MorePowerupUsed(entity, state, Position(f, entity));
                }
                break;
            case PowerupState.GoldCoinPower:
                UpdateGoldCoin(f, asset, entity, mario, physics);
                break;
            case PowerupState.PiranhaPower:
                if (pressed && CanUse(f, entity, mario)) {
                    PlantPiranha(f, asset, entity, mario, physics);
                }
                break;
            case PowerupState.CloudPower:
                UpdateCloud(f, asset, entity, mario, physics, input, pressed);
                break;
            case PowerupState.StickyBombPower:
                if (pressed && CanUse(f, entity, mario)) {
                    ThrowStickyBomb(f, asset, entity, mario);
                }
                break;
            case PowerupState.FireSnakePower:
                UpdateFireSnake(f, asset, entity, mario, physics);
                break;
            }
        }

        private static bool CanUse(Frame f, EntityRef entity, MarioPlayer* mario) {
            return mario->ItemCooldownFrames == 0
                && !mario->IsInKnockback
                && mario->MegaMushroomStartFrames == 0
                && mario->IceShieldFrames == 0
                && !f.Exists(mario->CurrentPipe)
                && !f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f);
        }

        private static ushort Frames(Frame f, FP seconds) {
            return (ushort) FPMath.Clamp(FPMath.RoundToInt(seconds * f.UpdateRate), 1, ushort.MaxValue);
        }

        private static FPVector2 Position(Frame f, EntityRef entity) {
            return f.Unsafe.GetPointer<Transform2D>(entity)->Position;
        }

        private static bool IsTarget(Frame f, EntityRef self, MarioPlayer* selfMario, EntityRef otherEntity, MarioPlayer* other, out bool dropStars) {
            dropStars = true;
            if (otherEntity == self || other->IsDead || other->IsRespawning || f.Exists(other->CurrentPipe) || ExtraPowerups.IsGhost(other)) {
                return false;
            }
            return other->CheckTeamAttack(f, self, out dropStars);
        }

        //---POW
        private static void UsePow(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            FPVector2 center = Position(f, entity);
            FP range = PowerupFusion.UpgradeFactor(mario, PowerupState.PowPower, FP._1_25);
            if (mario->CurrentPowerupState == PowerupState.MegaMushroom) {
                range *= 2;
            }
            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (!IsTarget(f, entity, mario, otherEntity, other, out bool dropStars)
                    || !f.Unsafe.TryGetPointer(otherEntity, out PhysicsObject* otherPhysics) || !otherPhysics->IsTouchingGround) {
                    continue;
                }
                QuantumUtils.UnwrapWorldLocations(stage, center, Position(f, otherEntity), out FPVector2 ours, out FPVector2 theirs);
                if (FPMath.Abs(theirs.X - ours.X) > asset.PowRangeX * range || FPMath.Abs(theirs.Y - ours.Y) > asset.PowRangeY * range) {
                    continue;
                }
                other->DoKnockback(f, otherEntity, theirs.X < ours.X, dropStars ? 1 : 0, KnockbackStrength.Groundpound, entity);
                otherPhysics->Velocity.Y = asset.PowLaunchSpeed;
            }
            mario->ItemCooldownFrames = 30;
            f.Events.MorePowerupUsed(entity, PowerupState.PowPower, center);
            PowerupFusion.UseUpOneCharge(f, entity, mario, PowerupState.PowPower);
        }

        //---Red shell
        private static void ThrowRedShell(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            if (!asset.ProjectilePrototype.IsValid || f.Exists(mario->HeldEntity) || mario->IsGroundpounding) {
                return;
            }
            int max = asset.MaxActiveProjectiles * (mario->IsUpgraded(PowerupState.RedShellPower) ? 2 : 1);
            int active = 0;
            foreach ((var koopaEntity, var koopa) in f.Unsafe.GetComponentBlockIterator<Koopa>()) {
                if (koopa->HomingFrames > 0 && f.Unsafe.TryGetPointer(koopaEntity, out Holdable* h) && h->PreviousHolder == entity) {
                    active++;
                }
            }
            if (active >= max) {
                return;
            }

            EntityRef shellEntity = f.Create(asset.ProjectilePrototype);
            if (!f.Unsafe.TryGetPointer(shellEntity, out Koopa* shell)
                || !f.Unsafe.TryGetPointer(shellEntity, out Enemy* enemy)
                || !f.Unsafe.TryGetPointer(shellEntity, out Holdable* holdable)
                || !f.Unsafe.TryGetPointer(shellEntity, out PhysicsObject* shellPhysics)) {
                f.Destroy(shellEntity);
                return;
            }
            FPVector2 spawnPos = Position(f, entity) + new FPVector2(mario->FacingRight ? FP._0_50 : -FP._0_50, FP._0_10);
            enemy->Spawnpoint = spawnPos;
            enemy->Respawn(f, shellEntity);
            enemy->Spawnpoint = FPVector2.Zero;
            enemy->DisableRespawning = true;
            enemy->IgnoreOffscreen = true;
            enemy->FacingRight = mario->FacingRight;

            shell->EnterShell(f, shellEntity, entity, false, false);
            shell->Kick(f, shellEntity, entity, FP._1);
            shell->HomingTarget = FindNearestOpponent(f, entity, mario, spawnPos);
            shell->HomingFrames = Frames(f, asset.RedShellSeconds);
            holdable->PreviousHolder = entity;
            holdable->IgnoreOwnerFrames = 255;
            shellPhysics->Velocity = new FPVector2(shell->CurrentSpeed * (mario->FacingRight ? 1 : -1), 0);

            mario->ItemCooldownFrames = asset.UseCooldownFrames;
            f.Events.MarioPlayerThrewObject(entity, shellEntity);
            f.Events.MorePowerupUsed(entity, PowerupState.RedShellPower, spawnPos);
        }

        private static EntityRef FindNearestOpponent(Frame f, EntityRef entity, MarioPlayer* mario, FPVector2 from) {
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            EntityRef best = EntityRef.None;
            FP bestDistance = FP.UseableMax;
            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (!IsTarget(f, entity, mario, otherEntity, other, out _)) {
                    continue;
                }
                QuantumUtils.UnwrapWorldLocations(stage, from, Position(f, otherEntity), out FPVector2 a, out FPVector2 b);
                FP distance = (a - b).SqrMagnitude;
                if (distance < bestDistance) {
                    bestDistance = distance;
                    best = otherEntity;
                }
            }
            return best;
        }

        //---Cape
        private static void UpdateCape(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics, in Input input, bool pressed) {
            if (physics->IsTouchingGround || mario->IsWallsliding || physics->IsUnderwater) {
                mario->UsedCapeBoost = false;
                return;
            }
            if (mario->IsInKnockback || mario->IsGroundpounding || mario->IsPropellerFlying || f.Exists(mario->CurrentPipe)
                || mario->CurrentPowerupState == PowerupState.MegaMushroom) {
                return;
            }
            bool upgraded = mario->IsUpgraded(PowerupState.CapePower);
            if (pressed && !mario->UsedCapeBoost) {
                // Cape spin: one boost up per jump
                mario->UsedCapeBoost = true;
                physics->Velocity.Y = asset.CapeBoostSpeed * (upgraded ? FP._1_25 : FP._1);
                f.Events.MorePowerupUsed(entity, PowerupState.CapePower, Position(f, entity));
            } else if (input.Jump.IsDown && physics->Velocity.Y < -asset.CapeGlideFallSpeed) {
                // Glide
                physics->Velocity.Y = -asset.CapeGlideFallSpeed * (upgraded ? FP._0_50 : FP._1);
                FP maxSpeed = asset.CapeGlideSpeed * (upgraded ? FP._1_25 : FP._1);
                if (FPMath.Abs(physics->Velocity.X) < maxSpeed && (input.Left.IsDown || input.Right.IsDown)) {
                    physics->Velocity.X += (input.Right.IsDown ? 1 : -1) * 6 * f.DeltaTime;
                }
            }
        }

        //---Warp
        private static void Warp(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            if (f.Exists(mario->HeldEntity)) {
                return;
            }
            Span<EntityRef> candidates = stackalloc EntityRef[16];
            int count = 0;
            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (count < candidates.Length && IsTarget(f, entity, mario, otherEntity, other, out _) && !f.Exists(other->HeldEntity)) {
                    candidates[count++] = otherEntity;
                }
            }
            if (count == 0) {
                return;
            }
            EntityRef target = candidates[f.RNG->Next(0, count)];
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            var ourTransform = f.Unsafe.GetPointer<Transform2D>(entity);
            var theirTransform = f.Unsafe.GetPointer<Transform2D>(target);
            FPVector2 ours = ourTransform->Position, theirs = theirTransform->Position;

            f.Events.MorePowerupUsed(entity, PowerupState.WarpPower, ours);
            ourTransform->Teleport(f, theirs);
            theirTransform->Teleport(f, ours);
            f.Unsafe.GetPointer<CameraController>(entity)->Recenter(stage, theirs);
            f.Unsafe.GetPointer<CameraController>(target)->Recenter(stage, ours);
            var ourPhysics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            var theirPhysics = f.Unsafe.GetPointer<PhysicsObject>(target);
            (ourPhysics->Velocity, theirPhysics->Velocity) = (theirPhysics->Velocity, ourPhysics->Velocity);
            f.Events.MorePowerupUsed(entity, PowerupState.WarpPower, theirs);

            bool upgraded = mario->IsUpgraded(PowerupState.WarpPower);
            mario->ItemCooldownFrames = Frames(f, upgraded ? asset.WarpCooldownSeconds / 2 : asset.WarpCooldownSeconds);
        }

        //---Pipe
        private static void UsePipe(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            var transform = f.Unsafe.GetPointer<Transform2D>(entity);
            if (!mario->PipePlaced) {
                mario->PipePlaced = true;
                mario->PipePosition = transform->Position;
                mario->ItemCooldownFrames = 30;
                f.Events.MorePowerupUsed(entity, PowerupState.PipePower, transform->Position);
                return;
            }
            if (f.Exists(mario->HeldEntity)) {
                return;
            }
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            f.Events.MorePowerupUsed(entity, PowerupState.PipePower, transform->Position);
            transform->Teleport(f, mario->PipePosition);
            f.Unsafe.GetPointer<CameraController>(entity)->Recenter(stage, mario->PipePosition);
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            physics->Velocity = FPVector2.Zero;
            mario->IsGroundpounding = false;
            f.Events.MorePowerupUsed(entity, PowerupState.PipePower, mario->PipePosition);
            // "Upgrade powerups": the pipe stays, you can come back again
            mario->PipePlaced = mario->IsUpgraded(PowerupState.PipePower);
            mario->ItemCooldownFrames = Frames(f, asset.PipeCooldownSeconds);
        }

        //---Gold coin
        private static void UpdateGoldCoin(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics) {
            if (!physics->IsTouchingGround || FPMath.Abs(physics->Velocity.X) < asset.GoldCoinMinSpeed || f.Exists(mario->CurrentPipe)) {
                return;
            }
            int every = mario->IsUpgraded(PowerupState.GoldCoinPower) ? asset.GoldCoinFramesUpgraded : asset.GoldCoinFrames;
            if (++mario->GoldCoinFrames < every) {
                return;
            }
            mario->GoldCoinFrames = 0;
            FPVector2 pos = Position(f, entity) + FPVector2.Up;
            f.Signals.OnMarioPlayerCollectedCoin(entity, EntityRef.None, pos, true, false);
        }

        //---Sticky bomb
        // The powerup button throws a lit Bob-omb (like the Bob-omb powerup). If it touches an opponent, it sticks
        // to them and explodes after StickyBombSeconds (they can pass it on by touching another player).
        // If it misses, it explodes like a normal Bob-omb. Single use (upgraded: twice).
        // Thrown sticky bombs are marked with Enemy.IgnorePlayerWhenRespawning, which is otherwise unused by
        // thrown bombs (they never respawn), to avoid adding a new field to the simulation.

        private static bool IsThrownStickyBomb(Frame f, EntityRef entity, Enemy* enemy) {
            return enemy->IgnorePlayerWhenRespawning && BombSmashSystem.IsThrownBomb(f, entity, enemy);
        }

        private static void ThrowStickyBomb(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            // Uses the Bob-omb powerup's bomb if the Sticky Bomb item has no projectile of its own.
            AssetRef<EntityPrototype> prototype = asset.ProjectilePrototype;
            if (!prototype.IsValid && QuantumUtils.FindPowerupAsset(f, PowerupState.BobombPower) is SpecialPowerupAsset bobombAsset) {
                prototype = bobombAsset.ProjectilePrototype;
            }
            if (!prototype.IsValid) {
                return;
            }

            // One sticky bomb in flight at a time (twice as many when upgraded).
            int max = Math.Max(1, asset.MaxActiveProjectiles) * (mario->IsUpgraded(PowerupState.StickyBombPower) ? 2 : 1);
            int inFlight = 0;
            foreach ((var bombEntity, _) in f.Unsafe.GetComponentBlockIterator<Bobomb>()) {
                if (f.Unsafe.TryGetPointer(bombEntity, out Enemy* bombEnemy) && bombEnemy->IsAlive && IsThrownStickyBomb(f, bombEntity, bombEnemy)
                    && f.Unsafe.TryGetPointer(bombEntity, out Holdable* bombHoldable) && bombHoldable->PreviousHolder == entity) {
                    inFlight++;
                }
            }
            if (inFlight >= max) {
                return;
            }

            bool thrown = BombSmashSystem.TryThrowBomb(f, new BombSmashSystem.BombThrowSettings {
                Prototype = prototype,
                CooldownFrames = (byte) Math.Clamp((int) asset.UseCooldownFrames, 0, byte.MaxValue),
                MaxBombs = int.MaxValue, // limited above (sticky bombs only)
                SpeedX = asset.ThrowSpeedX,
                SpeedY = asset.ThrowSpeedY,
                UseCustomCooldown = true,
            }, entity, mario, out EntityRef bomb);
            if (!thrown || !f.Unsafe.TryGetPointer(bomb, out Enemy* enemy)) {
                return;
            }

            enemy->IgnorePlayerWhenRespawning = true; // marks it as a sticky bomb
            PowerupFusion.UseUpOneCharge(f, entity, mario, PowerupState.StickyBombPower);
        }

        /// <summary>
        /// Every frame: thrown sticky bombs that touch an opponent stick to them.
        /// </summary>
        public static void UpdateThrownStickyBombs(Frame f) {
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            var asset = QuantumUtils.FindPowerupAsset(f, PowerupState.StickyBombPower) as SpecialPowerupAsset;
            ushort stickFrames = Frames(f, asset != null ? asset.StickyBombSeconds : 3);

            Span<EntityRef> stuck = stackalloc EntityRef[16];
            int stuckCount = 0;

            foreach ((var bombEntity, _) in f.Unsafe.GetComponentBlockIterator<Bobomb>()) {
                if (stuckCount >= stuck.Length
                    || !f.Unsafe.TryGetPointer(bombEntity, out Enemy* enemy)
                    || !enemy->IsAlive
                    || !IsThrownStickyBomb(f, bombEntity, enemy)
                    || !f.Unsafe.TryGetPointer(bombEntity, out Holdable* holdable)
                    || f.Exists(holdable->Holder)) {
                    continue;
                }

                EntityRef owner = holdable->PreviousHolder;
                bool ownerExists = f.Unsafe.TryGetPointer(owner, out MarioPlayer* ownerMario);
                var bombTransform = f.Unsafe.GetPointer<Transform2D>(bombEntity);
                var bombCollider = f.Unsafe.GetPointer<PhysicsCollider2D>(bombEntity);
                FPVector2 bombCenter = bombTransform->Position + bombCollider->Shape.Centroid;

                foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                    if (otherEntity == owner || other->StickyBombFrames > 0) {
                        continue;
                    }
                    if (ownerExists) {
                        if (!IsTarget(f, owner, ownerMario, otherEntity, other, out _)) {
                            continue;
                        }
                    } else if (other->IsDead || other->IsRespawning || f.Exists(other->CurrentPipe) || ExtraPowerups.IsGhost(other)) {
                        continue;
                    }

                    var otherCollider = f.Unsafe.GetPointer<PhysicsCollider2D>(otherEntity);
                    FPVector2 otherCenter = Position(f, otherEntity) + otherCollider->Shape.Centroid;
                    QuantumUtils.UnwrapWorldLocations(stage, bombCenter, otherCenter, out FPVector2 a, out FPVector2 b);
                    FP reachX = bombCollider->Shape.Box.Extents.X + otherCollider->Shape.Box.Extents.X;
                    FP reachY = bombCollider->Shape.Box.Extents.Y + otherCollider->Shape.Box.Extents.Y;
                    if (FPMath.Abs(a.X - b.X) > reachX || FPMath.Abs(a.Y - b.Y) > reachY) {
                        continue;
                    }

                    // Stick it on this player.
                    other->StickyBombFrames = stickFrames;
                    other->StickyBombOwner = ownerExists ? owner : EntityRef.None;
                    f.Events.MorePowerupUsed(otherEntity, PowerupState.StickyBombPower, b);
                    stuck[stuckCount++] = bombEntity;
                    break;
                }
            }

            for (int i = 0; i < stuckCount; i++) {
                f.Destroy(stuck[i]);
            }
        }

        private static void UpdateStickyBomb(Frame f, EntityRef entity, MarioPlayer* mario) {
            if (mario->StickyBombFrames == 0) {
                return;
            }
            if (mario->IsDead || mario->IsRespawning) {
                mario->StickyBombFrames = 0;
                mario->StickyBombOwner = EntityRef.None;
                return;
            }

            // Pass it on by touching another player (not back to the one who gave it)
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            FPVector2 ours = Position(f, entity);
            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (otherEntity == entity || otherEntity == mario->StickyBombOwner || other->StickyBombFrames > 0
                    || other->IsDead || other->IsRespawning || ExtraPowerups.IsGhost(other) || f.Exists(other->CurrentPipe)) {
                    continue;
                }
                QuantumUtils.UnwrapWorldLocations(stage, ours, Position(f, otherEntity), out FPVector2 a, out FPVector2 b);
                if (FPMath.Abs(a.X - b.X) < FP._0_50 + FP._0_10 && FPMath.Abs(a.Y - b.Y) < FP._0_75) {
                    other->StickyBombFrames = (ushort) Math.Max((int) mario->StickyBombFrames, 45);
                    other->StickyBombOwner = entity;
                    mario->StickyBombFrames = 0;
                    mario->StickyBombOwner = EntityRef.None;
                    f.Events.MorePowerupUsed(otherEntity, PowerupState.StickyBombPower, b);
                    return;
                }
            }

            if (!QuantumUtils.Decrement(ref mario->StickyBombFrames)) {
                return;
            }
            // Boom
            EntityRef owner = f.Exists(mario->StickyBombOwner) ? mario->StickyBombOwner : EntityRef.None;
            mario->StickyBombOwner = EntityRef.None;
            f.Events.MorePowerupUsed(entity, PowerupState.BobombPower, ours);
            if (mario->IceShieldFrames > 0) {
                return;
            }
            bool fromRight = f.RNG->Next(0, 2) == 0;
            mario->Powerdown(f, entity, false, owner);
            if (!mario->IsDead) {
                mario->DoKnockback(f, entity, fromRight, 1, KnockbackStrength.Groundpound, owner, bypassDamageInvincibility: true);
            }
        }

        //---Piranha plant
        private static void PlantPiranha(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics) {
            if (!asset.ProjectilePrototype.IsValid || !physics->IsTouchingGround || physics->IsUnderwater) {
                return;
            }
            int max = asset.MaxActiveProjectiles * (mario->IsUpgraded(PowerupState.PiranhaPower) ? 2 : 1);
            int active = 0;
            foreach ((var plantEntity2, var plant) in f.Unsafe.GetComponentBlockIterator<PiranhaPlant>()) {
                if (plant->Owner == entity && f.Unsafe.TryGetPointer(plantEntity2, out Enemy* plantEnemy) && plantEnemy->IsAlive) {
                    active++;
                }
            }
            if (active >= max) {
                return;
            }

            EntityRef plantEntity = f.Create(asset.ProjectilePrototype);
            if (!f.Unsafe.TryGetPointer(plantEntity, out PiranhaPlant* newPlant)
                || !f.Unsafe.TryGetPointer(plantEntity, out Enemy* enemy)) {
                f.Destroy(plantEntity);
                return;
            }
            // In front of the player, rising out of the ground
            FPVector2 pos = Position(f, entity) + new FPVector2(mario->FacingRight ? FP._0_75 : -FP._0_75, 0);
            enemy->Spawnpoint = pos;
            enemy->Respawn(f, plantEntity);
            enemy->DisableRespawning = true;
            enemy->IgnoreOffscreen = true;
            enemy->FacingRight = mario->FacingRight;
            newPlant->Respawn(f, plantEntity);
            newPlant->Owner = entity;
            newPlant->LifetimeFrames = Frames(f, asset.PiranhaSeconds * (mario->IsUpgraded(PowerupState.PiranhaPower) ? FP._1_50 + FP._0_25 : FP._1));
            newPlant->ChompFrames = 90;
            newPlant->WaitingFrames = 0;

            mario->ItemCooldownFrames = Frames(f, asset.PiranhaCooldownSeconds);
            f.Events.MorePowerupUsed(entity, PowerupState.PiranhaPower, pos);
        }

        /// <summary>
        /// Called by PiranhaPlantSystem for planted ones. Returns false if the plant should not run its normal update.
        /// </summary>
        public static bool UpdatePlantedPiranha(Frame f, EntityRef entity, PiranhaPlant* plant, Enemy* enemy) {
            if (!enemy->IsAlive) {
                return false;
            }
            if (QuantumUtils.Decrement(ref plant->LifetimeFrames)) {
                plant->Kill(f, entity, EntityRef.None, EnemyKillReason.Special);
                return false;
            }
            // Always biting
            plant->WaitingFrames = 0;
            if (plant->ChompFrames < 10) {
                plant->ChompFrames = 10;
            }
            return true;
        }

        //---Cloud
        private static void UpdateCloud(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics, in Input input, bool pressed) {
            if (physics->IsTouchingGround || physics->IsUnderwater || mario->IsWallsliding) {
                mario->CloudJumpsUsed = 0;
                mario->CloudFrames = 0;
                return;
            }
            if (mario->CloudFrames > 0) {
                if (mario->IsInKnockback || mario->IsGroundpounding || f.Exists(mario->CurrentPipe)) {
                    mario->CloudFrames = 0;
                    return;
                }
                mario->CloudFrames--;
                if (input.Jump.WasPressed) {
                    // Jump off the cloud
                    mario->CloudFrames = 0;
                    physics->Velocity.Y = asset.CloudJumpSpeed;
                } else if (physics->Velocity.Y < 0) {
                    physics->Velocity.Y = 0;
                }
                return;
            }
            int max = mario->IsUpgraded(PowerupState.CloudPower) ? asset.CloudUsesUpgraded : asset.CloudUses;
            if (pressed && mario->CloudJumpsUsed < max && !mario->IsInKnockback && !mario->IsGroundpounding
                && mario->CurrentPowerupState != PowerupState.MegaMushroom) {
                mario->CloudJumpsUsed++;
                mario->CloudFrames = (byte) Math.Min(255, (int) Frames(f, asset.CloudSeconds));
                mario->IsPropellerFlying = false;
                if (physics->Velocity.Y < 0) {
                    physics->Velocity.Y = 0;
                }
                f.Events.MorePowerupUsed(entity, PowerupState.CloudPower, Position(f, entity));
            }
        }

        //---Fire snake
        private static void UpdateFireSnake(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics) {
            if (!physics->IsTouchingGround || FPMath.Abs(physics->Velocity.X) < asset.FireSnakeMinSpeed || f.Exists(mario->CurrentPipe)
                || physics->IsUnderwater) {
                mario->FireTrailFrames = 0;
                return;
            }
            if (mario->FireTrailFrames > 0) {
                mario->FireTrailFrames--;
                return;
            }
            var physicsInfo = f.FindAsset(mario->PhysicsAsset);
            if (mario->CurrentProjectiles >= physicsInfo.MaxProjecitles * (mario->IsUpgraded(PowerupState.FireSnakePower) ? 2 : 1)) {
                return;
            }
            mario->FireTrailFrames = mario->IsUpgraded(PowerupState.FireSnakePower) ? asset.FireSnakeFramesUpgraded : asset.FireSnakeFrames;

            bool movingRight = physics->Velocity.X > 0;
            FPVector2 spawnPos = Position(f, entity) + new FPVector2(movingRight ? -FP._0_25 : FP._0_25, FP._0_10);
            EntityRef fireball = f.Create(f.SimulationConfig.FireballPrototype);
            if (!f.Unsafe.TryGetPointer(fireball, out Projectile* projectile)) {
                f.Destroy(fireball);
                return;
            }
            // Thrown backwards: a trail behind the player
            projectile->Initialize(f, fireball, entity, spawnPos, !movingRight);
            mario->CurrentProjectiles++;
        }

        //---Global (homing red shells)
        public static void UpdateRedShells(Frame f) {
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            Span<EntityRef> toDestroy = stackalloc EntityRef[16];
            int destroyCount = 0;

            foreach ((var entity, var koopa) in f.Unsafe.GetComponentBlockIterator<Koopa>()) {
                if (koopa->HomingFrames == 0 || !f.Unsafe.TryGetPointer(entity, out Enemy* enemy)) {
                    continue;
                }
                if (!enemy->IsAlive) {
                    // Broken: removed after its death animation
                    koopa->HomingTarget = EntityRef.None;
                    if (QuantumUtils.Decrement(ref koopa->HomingFrames) && destroyCount < toDestroy.Length) {
                        toDestroy[destroyCount++] = entity;
                    } else if (koopa->HomingFrames > 90) {
                        koopa->HomingFrames = 90;
                    }
                    continue;
                }
                var holdable = f.Unsafe.GetPointer<Holdable>(entity);
                if (f.Exists(holdable->Holder) || !koopa->IsKicked) {
                    // Picked up or stopped: normal shell from now on
                    koopa->HomingFrames = 0;
                    koopa->HomingTarget = EntityRef.None;
                    continue;
                }
                holdable->IgnoreOwnerFrames = 255; // never hits its owner

                if (QuantumUtils.Decrement(ref koopa->HomingFrames)) {
                    koopa->Kill(f, entity, EntityRef.None, EnemyKillReason.Special);
                    koopa->HomingFrames = 90;
                    continue;
                }

                // Target gone (dead, respawning, ghost, in a pipe...): chase the nearest other opponent instead.
                bool targetValid = f.Unsafe.TryGetPointer(koopa->HomingTarget, out MarioPlayer* currentTarget)
                    && !currentTarget->IsDead && !currentTarget->IsRespawning && !ExtraPowerups.IsGhost(currentTarget)
                    && !f.Exists(currentTarget->CurrentPipe);
                if (!targetValid && f.Unsafe.TryGetPointer(holdable->PreviousHolder, out MarioPlayer* owner)) {
                    koopa->HomingTarget = FindNearestOpponent(f, holdable->PreviousHolder, owner, f.Unsafe.GetPointer<Transform2D>(entity)->Position);
                }

                if (f.Unsafe.TryGetPointer(koopa->HomingTarget, out MarioPlayer* target) && !target->IsDead
                    && f.Unsafe.TryGetPointer(koopa->HomingTarget, out Transform2D* targetTransform)) {
                    QuantumUtils.UnwrapWorldLocations(stage, f.Unsafe.GetPointer<Transform2D>(entity)->Position, targetTransform->Position,
                        out FPVector2 ours, out FPVector2 theirs);
                    FP dx = theirs.X - ours.X;
                    if (FPMath.Abs(dx) > FP._0_50 && (dx > 0) != enemy->FacingRight) {
                        enemy->ChangeFacingRight(f, entity, dx > 0);
                    }
                    // Hop up to follow a target above
                    var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
                    if (theirs.Y - ours.Y > FP._1_50 && physics->IsTouchingGround && FPMath.Abs(dx) < 4) {
                        physics->Velocity.Y = 7;
                    }
                }
            }

            for (int i = 0; i < destroyCount; i++) {
                f.Destroy(toDestroy[i]);
            }
        }

        /// <summary>
        /// Removes planted piranha plants once their death animation is over.
        /// </summary>
        public static void CleanupPiranhas(Frame f) {
            Span<EntityRef> toDestroy = stackalloc EntityRef[16];
            int destroyCount = 0;
            foreach ((var entity, var plant) in f.Unsafe.GetComponentBlockIterator<PiranhaPlant>()) {
                if (plant->Owner == EntityRef.None || !f.Unsafe.TryGetPointer(entity, out Enemy* enemy) || enemy->IsAlive) {
                    continue;
                }
                // LifetimeFrames is reused as the death animation timer
                if (plant->LifetimeFrames == 0 || plant->LifetimeFrames > 60) {
                    plant->LifetimeFrames = 60;
                }
                if (QuantumUtils.Decrement(ref plant->LifetimeFrames) && destroyCount < toDestroy.Length) {
                    toDestroy[destroyCount++] = entity;
                }
            }
            for (int i = 0; i < destroyCount; i++) {
                f.Destroy(toDestroy[i]);
            }
        }
    }
}
