using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// Boo, Magnet, Bounce and Spiny powerups (big Mario + an ability, lost when taking damage).
    ///  - Boo (powerup button): invisible and intangible for the other players for a few seconds;
    ///  - Magnet (passive): pulls loose coins and stars, collects nearby coins;
    ///  - Bounce (passive): higher jumps; landing while holding jump (or from a ground pound) bounces you up
    ///    (see MarioPlayerSystem.HandleJumping);
    ///  - Spiny (passive): players who stomp you get hurt instead (see MarioPlayerSystem.MarioMarioStomp).
    /// Settings are on the SpecialPowerupAsset of each item.
    /// </summary>
    public static unsafe class ExtraPowerups {

        //---Boo
        public static bool IsGhost(MarioPlayer* mario) => mario->BooFrames > 0;

        public static void TryActivateBoo(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            if (!mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning || mario->BooCooldownFrames > 0) {
                return;
            }
            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed) {
                return;
            }
            if (f.Exists(mario->CurrentPipe) || f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {
                return;
            }
            // "Upgrade powerups": longer ghost, shorter cooldown
            bool upgraded = mario->IsUpgraded(PowerupState.BooPower);
            FP duration = asset.BooDurationSeconds * (upgraded ? FP._1_75 : FP._1);
            FP cooldown = asset.BooCooldownSeconds * (upgraded ? FP._0_75 : FP._1);
            mario->BooFrames = (ushort) FPMath.Clamp(FPMath.RoundToInt(duration * f.UpdateRate), 1, ushort.MaxValue);
            mario->BooCooldownFrames = (ushort) FPMath.Clamp(FPMath.RoundToInt(cooldown * f.UpdateRate), mario->BooFrames, ushort.MaxValue);
        }

        //---Magnet
        public static void UpdateMagnet(Frame f, SpecialPowerupAsset asset, EntityRef entity, MarioPlayer* mario) {
            if (mario->IsDead || mario->IsRespawning || f.Exists(mario->CurrentPipe)) {
                return;
            }
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            var marioTransform = f.Unsafe.GetPointer<Transform2D>(entity);
            FPVector2 marioCenter = marioTransform->Position + f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape.Centroid;

            // "Upgrade powerups": bigger magnet
            FP radius = PowerupFusion.UpgradeFactor(mario, PowerupState.MagnetPower, FP._1_50 + FP._0_10);

            // Coins
            FP coinRadiusSq = asset.MagnetCoinRadius * asset.MagnetCoinRadius * radius * radius;
            FP collectRadiusSq = asset.MagnetCollectRadius * asset.MagnetCollectRadius * radius * radius;
            foreach ((var coinEntity, var coin) in f.Unsafe.GetComponentBlockIterator<Coin>()) {
                if (coin->IsCollected || coin->IsCurrentlyDotted || coin->UncollectableFrames > 0 || f.DestroyPending(coinEntity)
                    || !f.Unsafe.TryGetPointer(coinEntity, out Transform2D* coinTransform)) {
                    continue;
                }
                QuantumUtils.UnwrapWorldLocations(stage, marioCenter, coinTransform->Position, out FPVector2 from, out FPVector2 to);
                FPVector2 diff = from - to;
                FP distanceSq = diff.SqrMagnitude;
                if (distanceSq > coinRadiusSq) {
                    continue;
                }
                if (distanceSq <= collectRadiusSq) {
                    CoinSystem.TryCollectCoin(f, coinEntity, entity);
                } else if (!coin->CoinType.HasFlag(CoinType.BakedInStage) && f.Unsafe.TryGetPointer(coinEntity, out PhysicsObject* coinPhysics)) {
                    coinPhysics->Velocity = diff.Normalized * asset.MagnetPullSpeed;
                }
            }

            // Big stars: pulled towards the player (collected by touching them, as usual)
            FP starRadiusSq = asset.MagnetStarRadius * asset.MagnetStarRadius * radius * radius;
            foreach ((var starEntity, var star) in f.Unsafe.GetComponentBlockIterator<BigStar>()) {
                if (star->UncollectableFrames > 0 || f.DestroyPending(starEntity)
                    || !f.Unsafe.TryGetPointer(starEntity, out Transform2D* starTransform)) {
                    continue;
                }
                QuantumUtils.UnwrapWorldLocations(stage, marioCenter, starTransform->Position, out FPVector2 from, out FPVector2 to);
                FPVector2 diff = from - to;
                FP distanceSq = diff.SqrMagnitude;
                if (distanceSq > starRadiusSq || distanceSq < FP._0_01) {
                    continue;
                }
                FP step = FPMath.Min(asset.MagnetPullSpeed * f.DeltaTime, FPMath.Sqrt(distanceSq));
                starTransform->Position += diff.Normalized * step;
            }
        }

        //---Spiny
        /// <summary>
        /// Called when 'attacker' stomps 'defender'. Returns true if the stomp was handled (attacker hurt by the spikes).
        /// </summary>
        public static bool TrySpinyStomp(Frame f, EntityRef attacker, MarioPlayer* attackerMario, EntityRef defender, MarioPlayer* defenderMario,
            bool dropStars, FPVector2 avgPosition) {

            if (!dropStars || !defenderMario->HasPowerup(PowerupState.SpinyPower) || defenderMario->IsDead
                || attackerMario->IsStarmanOrMega || attackerMario->IsDead) {
                return false;
            }
            var asset = QuantumUtils.FindPowerupAsset(f, PowerupState.SpinyPower) as SpecialPowerupAsset;

            attackerMario->IsGroundpounding = false;
            attackerMario->IsDrilling = false;
            attackerMario->DoEntityBounce = false;
            if (f.Unsafe.TryGetPointer(attacker, out PhysicsObject* attackerPhysics)) {
                attackerPhysics->Velocity.Y = asset != null ? asset.SpinyBounceSpeed : 6;
            }
            attackerMario->Powerdown(f, attacker, false, defender);
            if (defenderMario->IsUpgraded(PowerupState.SpinyPower) && !attackerMario->IsDead) {
                // "Upgrade powerups": sharper spines, the stomper is also knocked back and drops a star / coins
                bool fromRight = f.Unsafe.GetPointer<Transform2D>(attacker)->Position.X > f.Unsafe.GetPointer<Transform2D>(defender)->Position.X;
                attackerMario->DoKnockback(f, attacker, fromRight, 1, KnockbackStrength.Normal, defender, bypassDamageInvincibility: true);
            }
            f.Events.PlayKnockbackEffect(attacker, defender, KnockbackStrength.Normal, avgPosition, true);
            return true;
        }
    }
}
