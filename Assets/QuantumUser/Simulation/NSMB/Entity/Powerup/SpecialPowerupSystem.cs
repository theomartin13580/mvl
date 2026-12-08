using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// Abilities of the custom powerups (Bob-omb, Bat, Bullet Bill, Boo, Magnet), used with the powerup button.
    /// Bounce and Spiny are passive (see MarioPlayerSystem: HandleJumping / MarioMarioStomp).
    /// Always enabled. Also cleans up exploded Bob-ombs thrown by players (Bomb Smash or Bob-omb powerup).
    /// </summary>
    public unsafe class SpecialPowerupSystem : SystemMainThread {

        public override void Update(Frame f) {
            BombSmashSystem.CleanupExplodedBombs(f);

            if (f.Global->GameState != GameState.Playing) {
                return;
            }

            // In Triple T, TripleTSystem already handles every player's bat.
            bool tripleT = TripleTGamemode.IsActive(f);

            // Red shells chasing players, planted piranha plants
            MorePowerups.UpdateRedShells(f);
            MorePowerups.CleanupPiranhas(f);
            // Thrown sticky bombs sticking to the opponents they touch
            MorePowerups.UpdateThrownStickyBombs(f);

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                // "Fuse powerups" rule: keep the main / fused states consistent.
                PowerupFusion.Normalize(f, mario);

                if (!tripleT && f.Unsafe.TryGetPointer(entity, out BatSwinger* bat) && bat->SwingFrames > 0 && !mario->HasPowerup(PowerupState.BatPower)) {
                    // Lost the bat in the middle of a swing: just stop the swing.
                    bat->SwingFrames = 0;
                }

                // Boo powerup timers (the ghost ends early if the power is lost)
                QuantumUtils.Decrement(ref mario->BooCooldownFrames);
                if (mario->BooFrames > 0) {
                    if (!mario->HasPowerup(PowerupState.BooPower) || mario->IsDead) {
                        mario->BooFrames = 0;
                    } else {
                        QuantumUtils.Decrement(ref mario->BooFrames);
                    }
                }

                MorePowerups.UpdateTimers(f, entity, mario);
                QuantumUtils.Decrement(ref mario->CustomThrowCooldownFrames);

                // Main state, then the fused ability (both can be custom powers, e.g. Bob-omb + Bat).
                // One button press triggers both powers: the fused one checks the cooldowns as they were before
                // the main one fired this frame, then the longest of the two cooldowns is kept.
                ushort itemCooldownBefore = mario->ItemCooldownFrames;
                byte throwCooldownBefore = mario->CustomThrowCooldownFrames;
                UpdateSpecialPower(f, entity, mario, mario->CurrentPowerupState, tripleT);
                PowerupState fused = PowerupFusion.ActiveFused(mario);
                if (fused != mario->CurrentPowerupState) {
                    ushort itemCooldownMain = mario->ItemCooldownFrames;
                    byte throwCooldownMain = mario->CustomThrowCooldownFrames;
                    mario->ItemCooldownFrames = itemCooldownBefore;
                    mario->CustomThrowCooldownFrames = throwCooldownBefore;

                    UpdateSpecialPower(f, entity, mario, fused, tripleT);

                    mario->ItemCooldownFrames = Math.Max(mario->ItemCooldownFrames, itemCooldownMain);
                    mario->CustomThrowCooldownFrames = Math.Max(mario->CustomThrowCooldownFrames, throwCooldownMain);
                }
            }
        }

        private static void UpdateSpecialPower(Frame f, EntityRef entity, MarioPlayer* mario, PowerupState state, bool tripleT) {
            {
                bool more = MorePowerups.Handles(state);
                if (!more && state != PowerupState.BobombPower && state != PowerupState.BatPower && state != PowerupState.BulletBillPower
                    && state != PowerupState.BooPower && state != PowerupState.MagnetPower) {
                    return;
                }
                if (QuantumUtils.FindPowerupAsset(f, state) is not SpecialPowerupAsset asset) {
                    return;
                }
                if (more) {
                    MorePowerups.UpdatePower(f, asset, entity, mario, state);
                    return;
                }
                // With two powers on the button, one press triggers both (PowerupFusion.ButtonPressed)
                bool pressed = mario->PlayerRef.IsValid && PowerupFusion.ButtonPressed(mario, state, *f.GetPlayerInput(mario->PlayerRef));

                switch (state) {
                case PowerupState.BobombPower:
                    if (!pressed) {
                        break;
                    }
                    BombSmashSystem.TryThrowBomb(f, new BombSmashSystem.BombThrowSettings {
                        Prototype = asset.ProjectilePrototype,
                        CooldownFrames = asset.UseCooldownFrames,
                        MaxBombs = asset.MaxActiveProjectiles * (mario->IsUpgraded(PowerupState.BobombPower) ? 2 : 1), // "Upgrade powerups"
                        SpeedX = asset.ThrowSpeedX,
                        SpeedY = asset.ThrowSpeedY,
                        UseCustomCooldown = true,
                    }, entity, mario);
                    break;

                case PowerupState.BatPower:
                    if (!tripleT) {
                        // "Upgrade powerups": bigger bat, stronger hits
                        FP batRange = PowerupFusion.UpgradeFactor(mario, PowerupState.BatPower, FP._1_50);
                        FP batLaunch = PowerupFusion.UpgradeFactor(mario, PowerupState.BatPower, FP._1_33);
                        if (mario->CurrentPowerupState == PowerupState.MegaMushroom) {
                            // Mega + Bat: a giant swing
                            batRange *= 3;
                            batLaunch *= FP._1_50;
                        }
                        TripleTSystem.UpdateBat(f, new TripleTSystem.BatSettings {
                            SwingDurationFrames = asset.SwingDurationFrames,
                            HitStartFrame = asset.HitStartFrame,
                            HitEndFrame = asset.HitEndFrame,
                            SwingCooldownFrames = asset.SwingCooldownFrames,
                            HitRange = asset.HitRange * batRange,
                            HitHeight = asset.HitHeight * batRange,
                            LaunchSpeedX = asset.BatLaunchSpeedX * batLaunch,
                            LaunchSpeedY = asset.BatLaunchSpeedY * batLaunch,
                            StarsToDrop = asset.BatStarsToDrop,
                            IgnoreInvincibility = false,
                            UseTeamAttackRule = true,
                        }, entity, mario, pressed);
                    }
                    break;

                case PowerupState.BulletBillPower:
                    if (!pressed) {
                        break;
                    }
                    TryFireBulletBill(f, asset, entity, mario);
                    break;

                case PowerupState.BooPower:
                    if (!pressed) {
                        break;
                    }
                    ExtraPowerups.TryActivateBoo(f, asset, entity, mario);
                    break;

                case PowerupState.MagnetPower:
                    ExtraPowerups.UpdateMagnet(f, asset, entity, mario);
                    break;
                }
            }
        }

        private static void TryFireBulletBill(Frame f, SpecialPowerupAsset asset, EntityRef marioEntity, MarioPlayer* mario) {
            if (!mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning || !asset.ProjectilePrototype.IsValid) {
                return;
            }

            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return;
            }

            if (mario->CustomThrowCooldownFrames > 0
                || mario->IsInKnockback
                || mario->IsGroundpounding
                || mario->MegaMushroomStartFrames > 0
                || f.Exists(mario->CurrentPipe)
                || f.Exists(mario->HeldEntity)
                || f.Unsafe.GetPointer<Freezable>(marioEntity)->IsFrozen(f)) {
                return;
            }

            // Limit the number of Bullet Bills per player
            int active = 0;
            foreach ((_, var bill) in f.Unsafe.GetComponentBlockIterator<BulletBill>()) {
                if (bill->Owner == marioEntity) {
                    active++;
                }
            }
            if (active >= asset.MaxActiveProjectiles * (mario->IsUpgraded(PowerupState.BulletBillPower) ? 2 : 1)) { // "Upgrade powerups"
                return;
            }

            EntityRef billEntity = f.Create(asset.ProjectilePrototype);
            if (!f.Unsafe.TryGetPointer(billEntity, out BulletBill* newBill)
                || !f.Unsafe.TryGetPointer(billEntity, out Transform2D* billTransform)) {
                f.Destroy(billEntity);
                return;
            }

            bool right = mario->FacingRight;
            var marioTransform = f.Unsafe.GetPointer<Transform2D>(marioEntity);
            var marioShape = f.Unsafe.GetPointer<PhysicsCollider2D>(marioEntity)->Shape;

            // The shooter is the owner: their own Bullet Bill never hurts them (see BulletBillSystem).
            newBill->Initialize(f, billEntity, marioEntity, right);
            newBill->Speed *= asset.BulletBillSpeedMultiplier;
            newBill->LifetimeFrames = (ushort) FPMath.Clamp(FPMath.RoundToInt(asset.BulletBillLifetimeSeconds * f.UpdateRate), 1, ushort.MaxValue);
            billTransform->Position = marioTransform->Position + marioShape.Centroid + new FPVector2(right ? FP._0_50 : -FP._0_50, -FP._0_10);

            mario->CustomThrowCooldownFrames = asset.UseCooldownFrames;
            f.Events.MarioPlayerThrewObject(marioEntity, billEntity);
        }
    }
}
