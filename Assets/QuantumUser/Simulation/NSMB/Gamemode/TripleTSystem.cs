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
            public bool UseTeamAttackRule;        // true = follow the room's "Team attack" rule, false = never hit teammates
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
                UseTeamAttackRule = false,
            };

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                UpdateBat(f, settings, entity, mario, true);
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
            if (bat->CooldownFrames > 0 || !mario->PlayerRef.IsValid || !CanAct(f, entity, mario)) {
                return;
            }

            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return;
            }

            bat->SwingFrames = 1;
            bat->SwingDuration = settings.SwingDurationFrames;
            bat->HitCount = 0;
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

                // Hit! Launched away from the batter, like a Bob-omb blast.
                bool fromRight = direction < 0;
                if (other->DoKnockback(f, otherEntity, fromRight, starsToDrop, KnockbackStrength.Groundpound, entity,
                        bypassDamageInvincibility: settings.IgnoreInvincibility, ignoreInvincibleStates: settings.IgnoreInvincibility)) {

                    if (settings.LaunchSpeedX != 0 || settings.LaunchSpeedY != 0) {
                        f.Unsafe.GetPointer<PhysicsObject>(otherEntity)->Velocity = new FPVector2(
                            settings.LaunchSpeedX * direction,
                            settings.LaunchSpeedY);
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
        }
    }
}
