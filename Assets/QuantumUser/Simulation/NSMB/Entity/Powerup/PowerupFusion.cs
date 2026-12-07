namespace Quantum {

    public unsafe partial struct MarioPlayer {
        /// <summary>
        /// True if the player has this power, as its main state or (with the "Fuse powerups" rule) as its fused ability.
        /// Use this instead of "CurrentPowerupState == X" for abilities (fire, ice, shell, propeller, hammer, custom ones).
        /// </summary>
        public readonly bool HasPowerup(PowerupState state) {
            return CurrentPowerupState == state
                || (state != PowerupState.NoPowerup && FusedPowerup == state
                    && (CurrentPowerupState != PowerupState.MegaMushroom || PowerupFusion.IsActiveDuringMega(state)));
        }

        /// <summary>
        /// "Upgrade powerups" rule: true if this power is owned and upgraded (4 fireballs, even smaller Mini...).
        /// </summary>
        public readonly bool IsUpgraded(PowerupState state) {
            return state != PowerupState.NoPowerup && UpgradedPowerup == state && HasPowerup(state);
        }

        /// <summary>
        /// The upgrade a hit would remove first.
        /// </summary>
        public readonly bool HasAnyUpgrade => UpgradedPowerup != PowerupState.NoPowerup
            && CurrentPowerupState != PowerupState.MegaMushroom
            && (CurrentPowerupState == UpgradedPowerup || FusedPowerup == UpgradedPowerup);
    }

    /// <summary>
    /// "Fuse powerups" room rule: a player has a size (small, mini, big) and up to two abilities at once.
    ///  - CurrentPowerupState: the normal state (decides the size, the model, the physics);
    ///  - FusedPowerup: an extra ability on top of it (e.g. Mini Mushroom + Blue Shell, Fire Flower + Bob-omb).
    /// Rules when collecting:
    ///  - ability while Mini or while having an ability: becomes the fused ability (the old fused one goes in reserve);
    ///  - Mini Mushroom while having an ability: you become mini and keep that ability (fused);
    ///  - anything else: normal game rules.
    /// Taking a hit removes one ability at a time (as Mini you still die in one hit).
    /// With the Mega Mushroom, the abilities of IsActiveDuringMega keep working (e.g. Mega + Bat).
    /// "Upgrade powerups" rule: collecting a power you already have upgrades it (see PowerupAsset.TryUpgrade).
    /// </summary>
    public static unsafe class PowerupFusion {

        public static bool IsEnabled(Frame f) => f.Global->Rules.FusePowerups;

        public static bool IsAbility(PowerupState state) {
            return state switch {
                PowerupState.FireFlower or PowerupState.IceFlower or PowerupState.PropellerMushroom
                    or PowerupState.BlueShell or PowerupState.HammerSuit
                    or PowerupState.BobombPower or PowerupState.BatPower or PowerupState.BulletBillPower
                    or PowerupState.BblPower or PowerupState.BouncePower or PowerupState.BooPower
                    or PowerupState.MagnetPower or PowerupState.SpinyPower
                    or PowerupState.PowPower or PowerupState.RedShellPower or PowerupState.CapePower or PowerupState.WarpPower
                    or PowerupState.PipePower or PowerupState.IceShieldPower or PowerupState.GoldCoinPower
                    or PowerupState.StickyBombPower or PowerupState.PiranhaPower or PowerupState.CloudPower
                    or PowerupState.FireSnakePower => true,
                _ => false,
            };
        }

        /// <summary>
        /// The fused ability, if it's currently usable (while Mega: only the abilities that work with it).
        /// </summary>
        public static PowerupState ActiveFused(MarioPlayer* mario) {
            return mario->CurrentPowerupState == PowerupState.MegaMushroom && !IsActiveDuringMega(mario->FusedPowerup)
                ? PowerupState.NoPowerup : mario->FusedPowerup;
        }

        /// <summary>
        /// Abilities that keep working while Mega (fused with the Mega Mushroom). Not the ones that change how you
        /// move (propeller, blue shell, bounce): those are paused until the Mega ends.
        /// </summary>
        public static bool IsActiveDuringMega(PowerupState state) {
            return state is PowerupState.FireFlower or PowerupState.IceFlower or PowerupState.HammerSuit
                or PowerupState.BobombPower or PowerupState.BatPower or PowerupState.BulletBillPower or PowerupState.BblPower
                or PowerupState.BooPower or PowerupState.MagnetPower or PowerupState.SpinyPower
                or PowerupState.PowPower or PowerupState.RedShellPower or PowerupState.WarpPower or PowerupState.PipePower
                or PowerupState.GoldCoinPower or PowerupState.StickyBombPower or PowerupState.PiranhaPower
                or PowerupState.FireSnakePower;
        }

        /// <summary>
        /// Abilities used with the powerup button. Passive ones (shell, BBL, bounce, magnet, spiny, gold coin,
        /// sticky bomb, fire snake) don't need it.
        /// </summary>
        public static bool IsButtonPower(PowerupState state) {
            return state is PowerupState.FireFlower or PowerupState.IceFlower or PowerupState.HammerSuit
                or PowerupState.PropellerMushroom or PowerupState.BobombPower or PowerupState.BatPower
                or PowerupState.BulletBillPower or PowerupState.BooPower or PowerupState.PowPower
                or PowerupState.RedShellPower or PowerupState.CapePower or PowerupState.WarpPower or PowerupState.PipePower
                or PowerupState.IceShieldPower or PowerupState.PiranhaPower or PowerupState.CloudPower;
        }

        /// <summary>
        /// With two powers that both use the powerup button: the button uses the main power,
        /// Up + the button uses the second (fused) one. With only one, any powerup button works.
        /// </summary>
        public static bool ButtonPressed(MarioPlayer* mario, PowerupState state, in Input input) {
            PowerupState fused = ActiveFused(mario);
            bool isFusedSlot = state == fused && state != mario->CurrentPowerupState;
            PowerupState other = isFusedSlot ? mario->CurrentPowerupState : fused;
            bool shared = other != PowerupState.NoPowerup && other != state && IsButtonPower(other);
            if (!shared) {
                return input.PowerupAction.WasPressed || input.FireballPowerupAction.WasPressed;
            }
            if (isFusedSlot) {
                return input.PowerupAction.WasPressed && input.Up.IsDown;
            }
            return (input.PowerupAction.WasPressed && !input.Up.IsDown)
                || (input.FireballPowerupAction.WasPressed && !IsProjectile(other));
        }

        /// <summary>
        /// For the vanilla abilities (fire, ice, hammer, propeller): true if this powerup button press is for the
        /// custom power in the other slot, so the vanilla ability must ignore it.
        /// </summary>
        public static bool ButtonTakenByOther(MarioPlayer* mario, PowerupState vanilla, in Input input) {
            if (vanilla == PowerupState.NoPowerup) {
                return false;
            }
            PowerupState other = vanilla == mario->CurrentPowerupState ? ActiveFused(mario) : mario->CurrentPowerupState;
            if (other == PowerupState.NoPowerup || other == vanilla || !IsButtonPower(other)
                || IsProjectile(other) || other == PowerupState.PropellerMushroom) {
                return false;
            }
            return !ButtonPressed(mario, vanilla, input);
        }

        /// <summary>
        /// Removes a single-use ability after using it (POW, sticky bomb...). An upgraded one only loses its upgrade.
        /// </summary>
        public static void UseUpOneCharge(Frame f, EntityRef entity, MarioPlayer* mario, PowerupState state) {
            if (mario->IsUpgraded(state)) {
                mario->UpgradedPowerup = PowerupState.NoPowerup;
                return;
            }
            if (mario->FusedPowerup == state) {
                mario->FusedPowerup = PowerupState.NoPowerup;
            } else if (mario->CurrentPowerupState == state) {
                mario->PreviousPowerupState = state;
                mario->CurrentPowerupState = PowerupState.Mushroom;
                mario->QueuePowerupAnim(f, entity, state, PowerupState.Mushroom, true);
            }
        }

        /// <summary>
        /// "Upgrade powerups" rule: powers that have an upgraded version (not the Blue Shell, Mushroom, Mega).
        /// </summary>
        public static bool IsUpgradable(PowerupState state) {
            return state == PowerupState.MiniMushroom || (IsAbility(state) && state != PowerupState.BlueShell);
        }

        /// <summary>
        /// 1 normally, 'upgraded' if this power is upgraded.
        /// </summary>
        public static Photon.Deterministic.FP UpgradeFactor(MarioPlayer* mario, PowerupState state, Photon.Deterministic.FP upgraded) {
            return mario->IsUpgraded(state) ? upgraded : Photon.Deterministic.FP._1;
        }

        /// <summary>
        /// Fire / Ice / Hammer ability used by the projectile button (main state first).
        /// </summary>
        public static PowerupState GetProjectileAbility(MarioPlayer* mario) {
            if (IsProjectile(mario->CurrentPowerupState)) {
                return mario->CurrentPowerupState;
            }
            PowerupState fused = ActiveFused(mario);
            return IsProjectile(fused) ? fused : PowerupState.NoPowerup;
        }

        private static bool IsProjectile(PowerupState state) {
            return state is PowerupState.FireFlower or PowerupState.IceFlower or PowerupState.HammerSuit;
        }

        /// <summary>
        /// "Stomp removes a powerup" rule: the player loses one bonus, without ever dying from it
        /// (second ability first, then ability -> big, then big -> small; small / Mini / Mega: nothing).
        /// </summary>
        public static void LoseOneBonus(Frame f, EntityRef entity, MarioPlayer* mario, EntityRef attacker) {
            if (mario->IsDead) {
                return;
            }
            PowerupState previous = mario->CurrentPowerupState;
            if (mario->HasAnyUpgrade) {
                mario->UpgradedPowerup = PowerupState.NoPowerup;
            } else if (mario->FusedPowerup != PowerupState.NoPowerup && previous != PowerupState.MegaMushroom) {
                mario->FusedPowerup = PowerupState.NoPowerup;
            } else if (IsAbility(previous)) {
                mario->CurrentPowerupState = PowerupState.Mushroom;
            } else if (previous == PowerupState.Mushroom) {
                mario->CurrentPowerupState = PowerupState.NoPowerup;
            } else {
                return;
            }

            mario->IsDrilling &= !mario->IsPropellerFlying;
            mario->IsPropellerFlying = false;
            mario->IsInShell = false;
            mario->PropellerLaunchFrames = 0;
            mario->PropellerSpinFrames = 0;
            mario->UsedPropellerThisJump = false;

            var gamemode = f.FindAsset(f.Global->Rules.Gamemode);
            int objectiveCount = gamemode.GetObjectiveCount(f, mario);
            if (mario->CurrentPowerupState != previous) {
                mario->PreviousPowerupState = previous;
                mario->QueuePowerupAnim(f, entity, previous, mario->CurrentPowerupState, true);
            }
            f.Events.MarioPlayerTookDamage(entity, objectiveCount, attacker);
        }

        /// <summary>
        /// Keeps the two states consistent, every frame (see SpecialPowerupSystem).
        /// </summary>
        public static void Normalize(Frame f, MarioPlayer* mario) {
            // Upgrade: lost with its power, or when the rule is off
            if (mario->UpgradedPowerup != PowerupState.NoPowerup
                && (!f.Global->Rules.UpgradePowerups || mario->IsDead
                    || (mario->CurrentPowerupState != mario->UpgradedPowerup && mario->FusedPowerup != mario->UpgradedPowerup))) {
                mario->UpgradedPowerup = PowerupState.NoPowerup;
            }

            if (mario->FusedPowerup == PowerupState.NoPowerup) {
                return;
            }
            if (!IsEnabled(f) || mario->IsDead || mario->CurrentPowerupState == PowerupState.NoPowerup
                || mario->CurrentPowerupState == mario->FusedPowerup) {
                // Rule off, dead, or small Mario (got hit as Mini... / respawned): the fused ability is lost.
                mario->FusedPowerup = PowerupState.NoPowerup;
            } else if (mario->CurrentPowerupState == PowerupState.Mushroom) {
                // Big Mario with a fused ability = that ability as the main state
                // (e.g. was Fire + Shell, got hit -> Mushroom + Shell -> Shell).
                mario->CurrentPowerupState = mario->FusedPowerup;
                mario->FusedPowerup = PowerupState.NoPowerup;
            }
        }
    }
}
