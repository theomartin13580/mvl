using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// Triple T rules (only enabled while the TripleTGamemode is active):
    /// - Powerup button = swing the baseball bat;
    /// - players in front of the bat during the swing are launched (strength = room rule "Bat strength");
    /// - enemies and ice blocks in front of the bat are knocked away (like in a Bob-omb explosion);
    /// - nobody takes damage otherwise.
    /// The bat logic itself (UpdateBat) is also used by the "Bat" powerup, see SpecialPowerupSystem.
    /// </summary>
    public unsafe class TripleTSystem : SystemMainThread, ISignalOnMarioPlayerTakeDamage {

        public struct BatSettings {
            public byte SwingDurationFrames, HitStartFrame, HitEndFrame, SwingCooldownFrames;
            public FP HitRange, HitHeight;
            public FP LaunchSpeedX, LaunchSpeedY; // 0 = the normal knockback speed only
            public int StarsToDrop;               // stars / coins dropped by the player that gets hit
            public bool IgnoreInvincibility;      // Triple T: hit even during invincibility frames / starman
            public bool IgnoreKnockbackImmunity;  // a player already flying from a hit can be hit again right away
            public bool UseTeamAttackRule;        // true = follow the room's "Team attack" rule, false = never hit teammates
            public SmashBrosGamemode Smash;       // Smash Bros: hits add % and launch further with more % (null otherwise)
        }

        public override bool StartEnabled => false;

        public override void Update(Frame f) {
            if (f.Global->GameState != GameState.Playing
                || !f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset)
                || asset is not TripleTGamemode gamemode) {
                return;
            }

            FP multiplier = (FP) f.Global->Rules.BatKnockbackPercent / 100;
            BatSettings settings = new() {
                SwingDurationFrames = gamemode.SwingDurationFrames,
                HitStartFrame = gamemode.HitStartFrame,
                HitEndFrame = gamemode.HitEndFrame,
                SwingCooldownFrames = gamemode.SwingCooldownFrames,
                HitRange = gamemode.HitRange,
                HitHeight = gamemode.HitHeight,
                LaunchSpeedX = gamemode.HitSpeedX * multiplier,
                LaunchSpeedY = gamemode.HitSpeedY * multiplier,
                StarsToDrop = 0,
                IgnoreInvincibility = true,
                IgnoreKnockbackImmunity = true,
                UseTeamAttackRule = false,
            };

            SmashBrosGamemode smash = gamemode as SmashBrosGamemode;
            if (smash != null) {
                // Smash Bros: respawn / getup invincibility is respected, but combos in the air are allowed.
                settings.IgnoreInvincibility = false;
                settings.Smash = smash;
            }

            if (smash != null) {
                UpdateSkyItems(f, smash);
            }

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                bool canSwing = true;
                if (smash != null) {
                    UpdateSmash(f, smash, entity, mario);
                    // No swing while shielding or stunned by a broken shield
                    canSwing = !mario->IsShielding && mario->ShieldBreakFrames == 0;
                }
                UpdateBat(f, settings, entity, mario, canSwing);
            }
        }

        /// <summary>
        /// Smash Bros: an item falls from the sky every "Items" room setting seconds (+ up to 50% random).
        /// </summary>
        private static void UpdateSkyItems(Frame f, SmashBrosGamemode smash) {
            FP intervalSeconds = smash.GetSkyItemInterval(f);
            if (intervalSeconds <= 0 || smash.SkyItems == null || smash.SkyItems.Length == 0) {
                return;
            }
            if (--f.Global->SmashItemTimer > 0) {
                return;
            }
            int interval = FPMath.RoundToInt(intervalSeconds * f.UpdateRate);
            f.Global->SmashItemTimer = interval + f.RNG->Next(0, interval / 2 + 1);

            int itemsOnStage = 0;
            foreach ((var countedItem, _) in f.Unsafe.GetComponentBlockIterator<CoinItem>()) {
                itemsOnStage++;
            }
            if (itemsOnStage >= smash.MaxSkyItems) {
                return;
            }

            var itemRef = smash.SkyItems[f.RNG->Next(0, smash.SkyItems.Length)];
            if (!f.TryFindAsset(itemRef, out CoinItemAsset item) || !item.Prefab.IsValid) {
                return;
            }

            // Somewhere above the stage, falling into view, over solid ground (not over lava, poison or the void)
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            if (!TryFindSkyItemSpot(f, stage, out FPVector2 spot)) {
                f.Global->SmashItemTimer = f.UpdateRate; // no safe spot right now: try again in a second
                return;
            }

            EntityRef itemEntity = f.Create(item.Prefab);
            if (f.Unsafe.TryGetPointer(itemEntity, out Transform2D* itemTransform)) {
                itemTransform->Position = spot;
            }
            if (f.Unsafe.TryGetPointer(itemEntity, out CoinItem* coinItem)) {
                coinItem->Initialize(f, itemEntity, 1, PowerupSpawnReason.Other);
            }
        }

        /// <summary>
        /// A random spot above the stage with solid ground below it and no lava / poison between the item and the
        /// ground. Tries a few random positions; false if none is safe.
        /// </summary>
        public static bool TryFindSkyItemSpot(Frame f, VersusStageData stage, out FPVector2 spot) {
            FP minX = stage.StageWorldMin.X + 1, maxX = stage.StageWorldMax.X - 1;
            FP y = FPMath.Max(stage.StageWorldMax.Y, stage.CameraMaxPosition.Y) + 1;
            FP fallDistance = y - stage.StageWorldMin.Y + 1;

            for (int attempt = 0; attempt < 10; attempt++) {
                FP x = maxX > minX ? f.RNG->Next(minX, maxX) : (minX + maxX) / 2;
                spot = new FPVector2(x, y);

                // Solid ground somewhere below?
                if (!PhysicsObjectSystem.Raycast(f, stage, spot, FPVector2.Down, fallDistance, out PhysicsContact ground)) {
                    continue; // nothing below: it would fall off the stage
                }
                FP groundY = ground.Position.Y;

                // Lava or poison between the item and the ground?
                bool dangerous = false;
                foreach ((var liquidEntity, var liquid) in f.Unsafe.GetComponentBlockIterator<Liquid>()) {
                    if (liquid->LiquidType == LiquidType.Water
                        || !f.Unsafe.TryGetPointer(liquidEntity, out Transform2D* liquidTransform)) {
                        continue;
                    }
                    // Liquid area: centered on its position, bottom at its position (WidthTiles x HeightTiles)...
                    FP halfWidth = liquid->WidthTiles * FP._0_25;
                    FP bottom = liquidTransform->Position.Y;
                    FP top = liquid->GetSurfaceHeight(liquidTransform) + FP._0_10;
                    FP centerX = liquidTransform->Position.X;
                    // ...or its physics box, if it has one (whichever is bigger)
                    if (f.Unsafe.TryGetPointer(liquidEntity, out PhysicsCollider2D* liquidCollider) && liquidCollider->Shape.Box.Extents.X > 0) {
                        FPVector2 center = liquidTransform->Position + liquidCollider->Shape.Centroid;
                        FPVector2 extents = liquidCollider->Shape.Box.Extents;
                        if (FPMath.Abs(x - center.X) <= extents.X + FP._0_50
                            && center.Y + extents.Y >= groundY - FP._0_50 && center.Y - extents.Y <= y) {
                            dangerous = true;
                            break;
                        }
                    }
                    if (FPMath.Abs(x - centerX) <= halfWidth + FP._0_50 && top >= groundY - FP._0_50 && bottom <= y) {
                        dangerous = true;
                        break;
                    }
                }
                if (!dangerous) {
                    return true;
                }
            }

            spot = default;
            return false;
        }

        /// <summary>
        /// Smash Bros, per player and per frame: % reset, blast zones, short hitstun, double jump.
        /// </summary>
        private static void UpdateSmash(Frame f, SmashBrosGamemode smash, EntityRef entity, MarioPlayer* mario) {
            if (mario->IsDead || mario->IsRespawning) {
                // New life: back to 0%, full shield
                smash.ResetPlayer(mario);
                return;
            }

            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            var transform = f.Unsafe.GetPointer<Transform2D>(entity);
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            FPVector2 pos = transform->Position;

            // Blast zones: launched (or fell) too far = lose a life
            bool outSide = !stage.IsWrappingLevel
                && (pos.X < stage.StageWorldMin.X - smash.BlastZoneSide || pos.X > stage.StageWorldMax.X + smash.BlastZoneSide);
            bool outTop = !stage.IsVerticalWrappingLevel && pos.Y > stage.StageWorldMax.Y + smash.BlastZoneTop;
            bool outBottom = !stage.IsVerticalWrappingLevel && pos.Y < stage.StageWorldMin.Y - smash.BlastZoneBottom;
            if (outSide || outTop || outBottom) {
                f.Events.MorePowerupUsed(entity, PowerupState.BobombPower, pos); // KO "boom"
                mario->Death(f, entity, false, true, entity);
                return;
            }

            // Short hitstun: after it, a launched player can act again, in the air (to recover) or on the ground
            // (no slow "get up" and no long invincibility like in the normal game, so combos are possible).
            if (mario->IsInKnockback && !physics->IsUnderwater) {
                int hitstun = smash.HitstunBaseFrames + FPMath.RoundToInt(mario->SmashDamage * smash.HitstunFramesPer100Percent / 100);
                if (mario->KnockbackGetupFrames > 0 || f.Number - mario->KnockbackTick >= System.Math.Min(hitstun, smash.MaxHitstunFrames)) {
                    mario->ResetKnockback(f, entity);
                    mario->DamageInvincibilityFrames = 0;
                }
            }

            // Shield (crouch on the ground)
            if (mario->ShieldBreakFrames > 0) {
                // Broken shield: stunned (inputs are ignored, see MarioPlayerSystem)
                mario->IsShielding = false;
                if (physics->IsTouchingGround) {
                    physics->Velocity.X = 0;
                }
                if (--mario->ShieldBreakFrames == 0) {
                    mario->ShieldHealth = FPMath.Min(smash.ShieldHealthAfterBreak, smash.ShieldMaxHealth);
                }
            } else {
                mario->IsShielding = smash.IsShieldEnabled(f) && mario->IsCrouching && physics->IsTouchingGround && !physics->IsUnderwater
                    && !mario->IsInKnockback && !f.Exists(mario->HeldEntity) && mario->ShieldHealth > 0
                    && mario->CurrentPowerupState != PowerupState.MegaMushroom;
                if (mario->IsShielding) {
                    mario->ShieldHealth -= smash.ShieldDrainPerSecond * f.DeltaTime;
                    if (mario->ShieldHealth <= 0) {
                        smash.BreakShield(f, entity, mario);
                    }
                } else {
                    mario->ShieldHealth = FPMath.Min(mario->ShieldHealth + smash.ShieldRegenPerSecond * f.DeltaTime, smash.ShieldMaxHealth);
                }
            }

            // Double jump
            if (physics->IsTouchingGround || mario->IsWallsliding || physics->IsUnderwater) {
                mario->UsedAirJump = false;
            } else if (smash.IsDoubleJumpEnabled(f) && !mario->UsedAirJump && mario->PlayerRef.IsValid && mario->ShieldBreakFrames == 0) {
                Input input = *f.GetPlayerInput(mario->PlayerRef);
                // The normal jump code (MarioPlayerSystem, earlier this frame) leaves JumpBufferFrames > 0 when the
                // press couldn't make a normal jump (in the air, no coyote time).
                if (input.Jump.WasPressed && mario->JumpBufferFrames > 0
                    && !mario->IsInKnockback && !mario->IsGroundpounding && !mario->IsDrilling && !mario->IsPropellerFlying
                    && mario->WalljumpFrames == 0 && !f.Exists(mario->CurrentPipe) && !f.Exists(mario->HeldEntity)
                    && mario->MegaMushroomStartFrames == 0 && !f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {

                    var physicsInfo = f.FindAsset(mario->PhysicsAsset);
                    physics->Velocity.Y = physicsInfo.JumpVelocity * smash.DoubleJumpVelocityMultiplier;
                    mario->UsedAirJump = true;
                    mario->JumpBufferFrames = 0;
                    mario->JumpState = JumpState.DoubleJump;
                    mario->IsSpinnerFlying = false;
                    f.Events.MarioPlayerJumped(entity, mario->CurrentPowerupState, JumpState.DoubleJump, false, false);
                }
            }
        }

        /// <summary>
        /// Handles one player's bat for this frame: starts a swing on the powerup button, hits players during the swing.
        /// </summary>
        public static void UpdateBat(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, bool canStartSwing) {
            if (!f.Unsafe.TryGetPointer(entity, out BatSwinger* bat)) {
                if (!mario->PlayerRef.IsValid || !canStartSwing) {
                    return;
                }
                f.Add<BatSwinger>(entity);
                bat = f.Unsafe.GetPointer<BatSwinger>(entity);
            }

            if (bat->CooldownFrames > 0) {
                bat->CooldownFrames--;
            }

            if (bat->SwingFrames > 0) {
                UpdateSwing(f, settings, entity, mario, bat);
            } else if (canStartSwing) {
                TryStartSwing(f, settings, entity, mario, bat);
            } else if (bat->Charging) {
                // Started shielding / got stunned while charging: the charge is lost
                bat->Charging = false;
                bat->ChargeFrames = 0;
            }
        }

        private static bool CanAct(Frame f, EntityRef entity, MarioPlayer* mario) {
            return !mario->IsDead
                && !mario->IsRespawning
                && !mario->IsInKnockback
                && !f.Exists(mario->CurrentPipe)
                && mario->MegaMushroomStartFrames == 0
                && !f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f);
        }

        private static void TryStartSwing(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, BatSwinger* bat) {
            if (!mario->PlayerRef.IsValid) {
                return;
            }
            Input input = *f.GetPlayerInput(mario->PlayerRef);

            // Smash Bros charged swing: the press starts charging, the release (or a full charge) swings.
            if (bat->Charging) {
                if (!CanAct(f, entity, mario)) {
                    bat->Charging = false;
                    bat->ChargeFrames = 0;
                    return;
                }
                SmashBrosGamemode smash = settings.Smash;
                bool held = input.PowerupAction.IsDown || input.FireballPowerupAction.IsDown;
                if (held && smash != null && bat->ChargeFrames < smash.MaxChargeFrames) {
                    bat->ChargeFrames++;
                    return;
                }
                FP power = FP._1;
                if (smash != null && bat->ChargeFrames >= smash.MinChargeFrames && smash.MaxChargeFrames > smash.MinChargeFrames) {
                    FP charge = (FP) (bat->ChargeFrames - smash.MinChargeFrames) / (smash.MaxChargeFrames - smash.MinChargeFrames);
                    power = 1 + FPMath.Clamp01(charge) * (smash.MaxChargePower - 1);
                }
                bat->Charging = false;
                bat->ChargeFrames = 0;
                StartSwing(f, settings, entity, mario, bat, power);
                return;
            }

            if (bat->CooldownFrames > 0 || !CanAct(f, entity, mario)) {
                return;
            }
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return;
            }

            if (settings.Smash != null && settings.Smash.IsChargedSwingEnabled(f)) {
                bat->Charging = true;
                bat->ChargeFrames = 0;
                return;
            }
            StartSwing(f, settings, entity, mario, bat, FP._1);
        }

        private static void StartSwing(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, BatSwinger* bat, FP power) {
            bat->SwingFrames = 1;
            bat->SwingDuration = settings.SwingDurationFrames;
            bat->HitCount = 0;
            bat->SwingPower = power;
            f.Events.BatSwung(entity, mario->FacingRight, settings.SwingDurationFrames);
        }

        private static void UpdateSwing(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, BatSwinger* bat) {
            if (!CanAct(f, entity, mario)) {
                // Interrupted (hit, died...)
                bat->SwingFrames = 0;
                bat->CooldownFrames = settings.SwingCooldownFrames;
                return;
            }

            if (bat->SwingFrames >= settings.HitStartFrame && bat->SwingFrames <= settings.HitEndFrame) {
                DoHits(f, settings, entity, mario, bat);
            }

            if (++bat->SwingFrames > settings.SwingDurationFrames) {
                bat->SwingFrames = 0;
                bat->CooldownFrames = settings.SwingCooldownFrames;
            }
        }

        private static void DoHits(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, BatSwinger* bat) {
            var transform = f.Unsafe.GetPointer<Transform2D>(entity);
            var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;
            int direction = mario->FacingRight ? 1 : -1;
            bool teams = f.Global->Rules.TeamsEnabled;
            byte? team = mario->GetTeam(f);

            // Hit box: just in front of the player
            FP halfRange = settings.HitRange / 2;
            FP halfHeight = FPMath.Max(settings.HitHeight / 2, shape.Box.Extents.Y);
            FPVector2 boxCenter = transform->Position + shape.Centroid + new FPVector2((shape.Box.Extents.X + halfRange) * direction, 0);

            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (otherEntity == entity
                    || other->IsDead
                    || other->IsRespawning
                    || AlreadyHit(bat, otherEntity)) {
                    continue;
                }

                int starsToDrop = settings.StarsToDrop;
                if (settings.UseTeamAttackRule) {
                    if (!other->CheckTeamAttack(f, entity, out bool dropStars)) {
                        continue;
                    }
                    if (!dropStars) {
                        starsToDrop = 0;
                    }
                } else if (teams && team.HasValue && other->GetTeam(f) == team) {
                    continue;
                }

                var otherTransform = f.Unsafe.GetPointer<Transform2D>(otherEntity);
                var otherShape = f.Unsafe.GetPointer<PhysicsCollider2D>(otherEntity)->Shape;
                QuantumUtils.UnwrapWorldLocations(f, boxCenter, otherTransform->Position + otherShape.Centroid, out FPVector2 box, out FPVector2 target);

                FPVector2 diff = target - box;
                if (FPMath.Abs(diff.X) > halfRange + otherShape.Box.Extents.X
                    || FPMath.Abs(diff.Y) > halfHeight + otherShape.Box.Extents.Y) {
                    continue;
                }

                if (bat->HitCount < bat->Hits.Length) {
                    bat->Hits[bat->HitCount++] = otherEntity;
                }

                // Charged swing (Smash Bros): x1 to x1.8
                FP power = bat->SwingPower > 0 ? bat->SwingPower : FP._1;
                bool fromRight = direction < 0;

                // Smash Bros shield: the hit is blocked, the shield wears down (and may break)
                if (settings.Smash != null && other->IsShielding) {
                    other->ShieldHealth -= settings.Smash.BatDamagePercent * power * settings.Smash.ShieldHitDamageMultiplier;
                    if (other->ShieldHealth <= 0) {
                        settings.Smash.BreakShield(f, otherEntity, other);
                    } else {
                        f.Unsafe.GetPointer<PhysicsObject>(otherEntity)->Velocity.X = settings.Smash.ShieldPushback * direction;
                        f.Events.PlayBumpSound(otherEntity);
                    }
                    continue;
                }

                // Hit! Launched away from the batter, like a Bob-omb blast.
                if (other->DoKnockback(f, otherEntity, fromRight, starsToDrop, KnockbackStrength.Groundpound, entity,
                        bypassDamageInvincibility: settings.IgnoreInvincibility, ignoreInvincibleStates: settings.IgnoreInvincibility,
                        ignoreKnockbackImmunity: settings.IgnoreKnockbackImmunity)) {

                    // Smash Bros: the hit adds %, and the launch grows with the victim's %.
                    FP launch = FP._1;
                    if (settings.Smash != null) {
                        settings.Smash.AddDamage(f, other, settings.Smash.BatDamagePercent * power);
                        launch = settings.Smash.LaunchMultiplier(other->SmashDamage, settings.Smash.KnockbackGrowth) * power;
                    }

                    if (settings.LaunchSpeedX != 0 || settings.LaunchSpeedY != 0) {
                        f.Unsafe.GetPointer<PhysicsObject>(otherEntity)->Velocity = new FPVector2(
                            settings.LaunchSpeedX * direction * launch,
                            settings.LaunchSpeedY * launch);
                    }
                    f.Events.PlayKnockbackEffect(otherEntity, entity, KnockbackStrength.Groundpound, target, true);
                }
            }

            DoEnemyHits(f, entity, bat, boxCenter, halfRange, halfHeight);
        }

        /// <summary>
        /// Enemies (Goombas, Koopas, Bob-ombs, Boos, Bullet Bills...) and ice blocks in front of the bat are knocked away,
        /// exactly like when they are caught in a Bob-omb explosion (each enemy system handles OnBobombExplodeEntity).
        /// </summary>
        private static void DoEnemyHits(Frame f, EntityRef entity, BatSwinger* bat, FPVector2 boxCenter, FP halfRange, FP halfHeight) {
            var filter = f.Filter<Transform2D, PhysicsCollider2D>();
            while (filter.NextUnsafe(out EntityRef target, out Transform2D* targetTransform, out PhysicsCollider2D* targetCollider)) {
                if (target == entity || f.Has<MarioPlayer>(target) || AlreadyHit(bat, target)) {
                    continue;
                }

                if (f.Unsafe.TryGetPointer(target, out Enemy* enemy)) {
                    if (!enemy->IsActive || enemy->IsDead) {
                        continue;
                    }
                } else if (!f.Has<IceBlock>(target)) {
                    continue;
                }

                // Don't destroy your own Bullet Bills
                if (f.Unsafe.TryGetPointer(target, out BulletBill* bill) && bill->Owner == entity) {
                    continue;
                }

                Shape2D targetShape = targetCollider->Shape;
                QuantumUtils.UnwrapWorldLocations(f, boxCenter, targetTransform->Position + targetShape.Centroid, out FPVector2 box, out FPVector2 targetPos);
                FPVector2 diff = targetPos - box;
                if (FPMath.Abs(diff.X) > halfRange + targetShape.Box.Extents.X
                    || FPMath.Abs(diff.Y) > halfHeight + targetShape.Box.Extents.Y) {
                    continue;
                }

                if (bat->HitCount < bat->Hits.Length) {
                    bat->Hits[bat->HitCount++] = target;
                }
                if (f.Unsafe.TryGetPointer(target, out PiranhaPlant* piranhaPlant)) {
                    // Piranha Plants don't react to Bob-omb explosions: kill them directly.
                    piranhaPlant->Kill(f, target, entity, EnemyKillReason.Special);
                } else {
                    f.Signals.OnBobombExplodeEntity(entity, target);
                }
            }
        }

        private static bool AlreadyHit(BatSwinger* bat, EntityRef entity) {
            for (int i = 0; i < bat->HitCount && i < bat->Hits.Length; i++) {
                if (bat->Hits[i] == entity) {
                    return true;
                }
            }
            return false;
        }

        public void OnMarioPlayerTakeDamage(Frame f, EntityRef entity, ref QBoolean keepDamage) {
            // Nobody takes damage in Triple T: you only lose a life by falling.
            keepDamage = false;
            // Smash Bros: other attacks (enemies, explosions...) add % instead
            if (SmashBrosGamemode.TryGet(f, out SmashBrosGamemode smash) && f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)
                && mario->DamageInvincibilityFrames == 0) {
                if (mario->IsShielding) {
                    // Blocked by the shield
                    mario->ShieldHealth -= smash.OtherDamagePercent * smash.ShieldHitDamageMultiplier;
                    if (mario->ShieldHealth <= 0) {
                        smash.BreakShield(f, entity, mario);
                    }
                } else {
                    smash.AddDamage(f, mario, smash.OtherDamagePercent);
                }
                mario->DamageInvincibilityFrames = 30; // avoid adding % every frame while touching an enemy
            }
        }
    }
}
