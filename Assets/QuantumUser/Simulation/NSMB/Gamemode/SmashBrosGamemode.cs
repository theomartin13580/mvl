using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// "Smash Bros": a Super Smash Bros. style fight, meant for the smash_bros map.
    ///  - Every player has a baseball bat (powerup button), like Triple T.
    ///  - Each hit raises the victim's damage gauge (%), shown above their head. The higher the %, the further
    ///    the hits launch them.
    ///  - You lose a life (stock) by being launched out of the blast zones: past the sides, the top or the bottom of
    ///    the map (the map should not wrap left/right).
    ///  - Hitstun is short and grows with the %: after it, the player can act in the air again.
    ///  - Double jump, refreshed on the ground, on walls and when getting hit.
    ///  - Nobody shrinks or dies from hits: stomps and other attacks only add %.
    ///  - Charged swing: hold the powerup button, release to swing (up to x1.8 damage and launch).
    ///  - Shield: crouch on the ground to block hits. It wears down while held and when hit; if it breaks,
    ///    the player is stunned for a few seconds.
    ///  - Items fall from the sky regularly (SkyItems).
    /// Lives and win conditions behave like Knockout (last player standing). The % resets on each new life.
    /// Most of the logic is in TripleTSystem (bat and %, plus UpdateSmash: blast zones, hitstun, double jump)
    /// and MarioPlayerSystem (stomps add %, no normal pit death). The % is shown above the heads by PlayerNametag.
    /// </summary>
    public unsafe class SmashBrosGamemode : TripleTGamemode {

        [UnityEngine.Header("Damage (%)")]
        public FP BatDamagePercent = 12;
        public FP StompDamagePercent = 8;
        public FP GroundpoundStompDamagePercent = 14;
        public FP OtherDamagePercent = 10; // enemies, explosions, fireballs...
        public FP MaxDamagePercent = 999;

        [UnityEngine.Header("Knockback: launch = base speed x (KnockbackBase + % / 100 x KnockbackGrowth)")]
        public FP KnockbackBase = FP._0_33;
        public FP KnockbackGrowth = FP._0_75 + FP._0_10;
        public FP StompKnockbackGrowth = FP._0_33;

        [UnityEngine.Header("Hitstun: frames during which a launched player can't act")]
        public int HitstunBaseFrames = 12;
        public int HitstunFramesPer100Percent = 24;
        public int MaxHitstunFrames = 80;

        [UnityEngine.Header("Blast zones (units beyond the map's tiles; 1 tile = 0.5)")]
        public FP BlastZoneSide = 8;
        public FP BlastZoneTop = 9;
        public FP BlastZoneBottom = 5;

        [UnityEngine.Header("Double jump")]
        public bool DoubleJump = true;
        public FP DoubleJumpVelocityMultiplier = FP._1 + FP._0_25;

        [UnityEngine.Header("Movement")]
        public FP MoveSpeedMultiplier = FP._1 + FP._0_10; // max speed and acceleration (1.1 = +10%)

        [UnityEngine.Header("Charged swing: hold the powerup button, release to swing")]
        public bool ChargedSwing = true;
        public byte MinChargeFrames = 10;   // shorter = normal swing
        public byte MaxChargeFrames = 60;   // full charge (released automatically)
        public FP MaxChargePower = FP._1_50 + FP._0_25 + FP._0_05; // damage / launch at full charge (x1.8)

        [UnityEngine.Header("Shield: crouch on the ground")]
        public bool Shield = true;
        public FP ShieldMaxHealth = 100;
        public FP ShieldDrainPerSecond = 14;    // while held
        public FP ShieldRegenPerSecond = 10;    // while not held
        public FP ShieldHitDamageMultiplier = FP._1_50; // shield lost per % the hit would have dealt
        public FP ShieldPushback = 3;           // horizontal push when a hit is blocked
        public FP ShieldBreakSeconds = 3;       // stunned after the shield breaks
        public FP ShieldHealthAfterBreak = 30;

        [UnityEngine.Header("Hit pause: frames = HitlagBaseFrames + launch x HitlagFramesPerLaunch")]
        public int HitlagBaseFrames = 2;
        public FP HitlagFramesPerLaunch = 4;
        public int MaxHitlagFrames = 12;
        public FP DeadlyLaunch = FP._1 + FP._0_25; // launch at which the hit "dings" (strong enough to KO)

        [UnityEngine.Header("Recovery jump: 3rd jump after the double jump, once per air time")]
        public bool RecoveryJump = true;
        public FP RecoveryJumpVelocityMultiplier = FP._1 + FP._0_05; // a bit lower than the double jump (x1.25)
        public FP RecoveryJumpSpeedX = 2;       // pushed this way toward the held direction

        [UnityEngine.Header("Ledge grab: falling next to the edge of a block grabs it")]
        public bool LedgeGrab = true;
        public int MaxLedgeHangFrames = 150;    // let go after this
        public int LedgeRegrabCooldownFrames = 30;
        public FP LedgeReach = FP._0_50;         // how far (units) the hands reach to grab a ledge
        public FP LedgeJumpVelocityMultiplier = FP._1 + FP._0_10;

        [UnityEngine.Header("Respawn protection: nothing can hit you (ends early when you attack)")]
        public int RespawnProtectionFrames = 120;

        [UnityEngine.Header("Air dodge: double tap left / right in the air (once per air time), intangible")]
        public bool AirDodge = true;
        public byte AirDodgeFrames = 16;
        public FP AirDodgeSpeed = 8;
        public byte DoubleTapFrames = 12;       // max time between the two taps

        [UnityEngine.Header("Roll: shield + left / right, intangible")]
        public bool Roll = true;
        public byte RollFrames = 20;
        public FP RollSpeed = 6;
        public byte DodgeCooldownFrames = 20;   // after a dodge or a roll

        [UnityEngine.Header("Parry: hit just after raising or lowering the shield = no damage, the attacker is stunned")]
        public bool Parry = true;
        public byte ParryShieldUpFrames = 5;    // first frames of the shield
        public byte ParryReleaseFrames = 6;     // frames after lowering it
        public byte ParryStunFrames = 40;       // the attacker is frozen this long
        public byte ParryInvincibleFrames = 20;

        [UnityEngine.Header("KO credit / time mode (lives off: most KOs when the timer ends)")]
        public FP KOCreditSeconds = 8;          // a fall this long after a hit counts as a KO for the hitter
        public FP SuddenDeathPercent = 300;     // tie when the timer ends: everyone at this %, next KO decides

        [UnityEngine.Header("Items falling from the sky")]
        public FP SkyItemIntervalSeconds = 12;  // unused: the "Items" room setting (GameRules.SmashItemSeconds) is used instead
        public int MaxSkyItems = 2;             // items on the stage at the same time
        public AssetRef<CoinItemAsset>[] SkyItems;

        public static bool IsSmashActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is SmashBrosGamemode;
        }

        public static bool TryGet(Frame f, out SmashBrosGamemode smash) {
            if (f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is SmashBrosGamemode s) {
                smash = s;
                return true;
            }
            smash = null;
            return false;
        }

        public override void EnableGamemode(Frame f) {
            base.EnableGamemode(f);
            f.Global->SmashSuddenDeath = false;
            foreach ((_, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                ResetPlayer(f, mario);
                mario->SmashKOs = 0;
                mario->SmashFalls = 0;
                mario->SmashDamageDealt = 0;
                mario->SmashBestHit = 0;
                mario->SmashLastHitBy = EntityRef.None;
            }
            f.Global->SmashItemTimer = FPMath.RoundToInt(GetSkyItemInterval(f) * f.UpdateRate);
        }

        /// <summary>Movement speed multiplier in Smash Bros (1 in the other gamemodes).</summary>
        public static FP GetSpeedMultiplier(Frame f) {
            return TryGet(f, out SmashBrosGamemode smash) && smash.MoveSpeedMultiplier > 0 ? smash.MoveSpeedMultiplier : FP._1;
        }

        // ---- Room settings (lobby "rules" menu, see GameRules / CommandChangeRules) ----

        /// <summary>Multiplier of the % dealt by every hit ("Damage" rule, 100% = normal).</summary>
        public static FP GetDamageMultiplier(Frame f) {
            int percent = f.Global->Rules.SmashDamagePercent;
            return percent > 0 ? (FP) percent / 100 : FP._1;
        }

        /// <summary>Seconds between two items falling from the sky ("Items" rule). 0 = no items.</summary>
        public FP GetSkyItemInterval(Frame f) {
            return FPMath.Max(0, f.Global->Rules.SmashItemSeconds);
        }

        public bool IsDoubleJumpEnabled(Frame f) => DoubleJump && f.Global->Rules.SmashDoubleJump != 0;
        public bool IsShieldEnabled(Frame f) => Shield && f.Global->Rules.SmashShield != 0;
        public bool IsChargedSwingEnabled(Frame f) => ChargedSwing && f.Global->Rules.SmashChargedSwing != 0;

        /// <summary>
        /// New life: 0%, air jump and full shield.
        /// </summary>
        public void ResetPlayer(Frame f, MarioPlayer* mario) {
            mario->SmashDamage = f.Global->SmashSuddenDeath ? FPMath.Min(SuddenDeathPercent, MaxDamagePercent) : 0;
            mario->UsedAirJump = false;
            mario->ShieldHealth = ShieldMaxHealth;
            mario->ShieldBreakFrames = 0;
            mario->IsShielding = false;
            mario->UsedRecoveryJump = false;
            mario->SmashHitlagFrames = 0;
            mario->SmashLedgeSide = 0;
            mario->SmashLedgeFrames = 0;
            mario->SmashLedgeCooldown = 0;
            mario->SmashDodgeFrames = 0;
            mario->SmashDodgeCooldown = 0;
            mario->UsedAirDodge = false;
            mario->SmashTapFrames = 0;
            mario->SmashShieldFrames = 0;
            mario->SmashShieldReleaseFrames = 0;
        }

        // ---- Time mode (lives off), KO credit, sudden death ----

        /// <summary>Lives off: the player (or team) with the most KOs when the timer ends wins.</summary>
        public static bool IsTimeMode(Frame f) => !f.Global->Rules.IsLivesEnabled;

        /// <summary>
        /// A player was KO (blast zone, lava, poison...): KO effect, a fall for them, a KO for the last player who hit
        /// them (if it was recent and not a teammate). Called once per death.
        /// </summary>
        public void HandleKO(Frame f, EntityRef entity, MarioPlayer* mario, FPVector2 position, byte side) {
            mario->SmashWasRespawning = true; // KO handled for this death
            mario->SmashFalls++;
            if (mario->SmashLastHitBy != entity && f.Unsafe.TryGetPointer(mario->SmashLastHitBy, out MarioPlayer* killer)
                && f.Number - mario->SmashLastHitFrame <= FPMath.RoundToInt(KOCreditSeconds * f.UpdateRate)
                && !(f.Global->Rules.TeamsEnabled && killer->GetTeam(f) == mario->GetTeam(f))) {
                killer->SmashKOs++;
            }
            mario->SmashLastHitBy = EntityRef.None;
            f.Events.SmashKO(entity, position, side);
        }

        public override int GetObjectiveCount(Frame f, MarioPlayer* mario) {
            if (!IsTimeMode(f)) {
                return base.GetObjectiveCount(f, mario);
            }
            if (mario == null || mario->Disconnected) {
                return -1;
            }
            return mario->SmashKOs;
        }

        public override void CheckForGameEnd(Frame f) {
            // Deaths that can end the game before TripleTSystem sees them (lava, poison...): KO effect + credit first
            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (mario->IsDead && !mario->SmashWasRespawning) {
                    HandleKO(f, entity, mario, f.Unsafe.GetPointer<Transform2D>(entity)->Position, 4);
                }
            }

            if (!IsTimeMode(f)) {
                base.CheckForGameEnd(f);
                return;
            }

            // Only one team still connected
            System.Span<int> counts = stackalloc int[Constants.MaxPlayers];
            GetAllTeamsObjectiveCounts(f, counts);
            int aliveTeams = 0, aliveTeam = -1;
            for (int i = 0; i < counts.Length; i++) {
                if (counts[i] > -1) {
                    aliveTeams++;
                    aliveTeam = i;
                }
            }
            if (aliveTeams <= 1 && f.Global->RealPlayers > 1) {
                GameLogicSystem.EndGame(f, false, aliveTeam == -1 ? (int?) null : aliveTeam);
                return;
            }

            // Time's up (or sudden death going on): most KOs wins
            if (f.Global->SmashSuddenDeath || (f.Global->Rules.IsTimerEnabled && f.Global->Timer <= 0)) {
                int? winner = GetWinningTeam(f, out _);
                if (winner != null) {
                    GameLogicSystem.EndGame(f, false, winner.Value);
                } else if (f.Global->Rules.DrawOnTimeUp) {
                    GameLogicSystem.EndGame(f, false, null);
                } else if (!f.Global->SmashSuddenDeath) {
                    StartSuddenDeath(f);
                }
            }
        }

        /// <summary>
        /// Tie when the timer ends: everybody goes to SuddenDeathPercent, the next KO that breaks the tie wins.
        /// </summary>
        public void StartSuddenDeath(Frame f) {
            f.Global->SmashSuddenDeath = true;
            foreach ((_, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (!mario->IsDead) {
                    mario->SmashDamage = FPMath.Min(SuddenDeathPercent, MaxDamagePercent);
                }
            }
            f.Events.SmashSuddenDeath();
        }

        // ---- Parry ----

        /// <summary>
        /// Perfect shield: hit during the first frames of the shield or just after lowering it. No damage, short
        /// invincibility, and the attacker (if it's a player) is frozen for a moment. True = the hit was parried.
        /// </summary>
        public static bool TryParry(Frame f, EntityRef entity, MarioPlayer* mario, EntityRef attacker) {
            if (!TryGet(f, out SmashBrosGamemode smash) || !smash.Parry || mario->IsDead || mario->ShieldBreakFrames > 0
                || !smash.IsShieldEnabled(f)) {
                return false;
            }
            bool window = (mario->IsShielding && mario->SmashShieldFrames <= smash.ParryShieldUpFrames) || mario->SmashShieldReleaseFrames > 0;
            if (!window) {
                return false;
            }
            mario->SmashShieldReleaseFrames = 0;
            mario->SmashShieldFrames = byte.MaxValue;
            mario->SmashSpawnProtectFrames = smash.ParryInvincibleFrames;
            mario->DamageInvincibilityFrames = System.Math.Max(mario->DamageInvincibilityFrames, smash.ParryInvincibleFrames);

            if (attacker != entity && f.Unsafe.TryGetPointer(attacker, out MarioPlayer* attackerMario) && !attackerMario->IsDead) {
                // The attacker freezes in place (a hit pause without a launch) and loses their swing
                attackerMario->SmashHitlagVelocity = FPVector2.Zero;
                attackerMario->SmashHitlagFrames = smash.ParryStunFrames;
                attackerMario->SmashHitlagTotal = 0;
                if (f.Unsafe.TryGetPointer(attacker, out PhysicsObject* attackerPhysics)) {
                    attackerPhysics->Velocity = FPVector2.Zero;
                }
                if (f.Unsafe.TryGetPointer(attacker, out BatSwinger* bat)) {
                    bat->SwingFrames = 0;
                    bat->Charging = false;
                    bat->ChargeFrames = 0;
                    bat->CooldownFrames = smash.ParryStunFrames;
                }
            }
            f.Events.SmashParry(entity, attacker, f.Unsafe.GetPointer<Transform2D>(entity)->Position);
            return true;
        }

        /// <summary>
        /// Hit pause: the victim freezes in place for a few frames (more for stronger hits), then flies with the
        /// launch velocity it was just given. Also sends the SmashHit event (shake, "ding" when it can KO).
        /// </summary>
        public void StartHitlag(Frame f, EntityRef victim, MarioPlayer* mario, EntityRef attacker, FP launch) {
            if (!f.Unsafe.TryGetPointer(victim, out PhysicsObject* physics)) {
                return;
            }
            int frames = HitlagBaseFrames + FPMath.RoundToInt(launch * HitlagFramesPerLaunch);
            frames = System.Math.Clamp(frames, 0, System.Math.Min(MaxHitlagFrames, 255));
            bool deadly = launch >= DeadlyLaunch;
            mario->SmashHitlagTotal = (byte) frames;
            if (frames > 0) {
                // A new hit during a pause keeps the new launch
                mario->SmashHitlagVelocity = physics->Velocity;
                mario->SmashHitlagFrames = (byte) frames;
                physics->Velocity = FPVector2.Zero;
            }
            mario->SmashLedgeSide = 0;
            if (attacker != victim && f.Has<MarioPlayer>(attacker)) {
                // KO credit: a fall soon after this hit counts as a KO for the attacker
                mario->SmashLastHitBy = attacker;
                mario->SmashLastHitFrame = f.Number;
            }
            f.Events.SmashHit(victim, attacker, f.Unsafe.GetPointer<Transform2D>(victim)->Position, launch, (byte) frames, deadly);
        }

        /// <summary>
        /// The shield breaks: stunned for a while, popped up a little.
        /// </summary>
        public void BreakShield(Frame f, EntityRef entity, MarioPlayer* mario) {
            mario->ShieldHealth = 0;
            mario->IsShielding = false;
            mario->ShieldBreakFrames = (ushort) FPMath.Clamp(FPMath.RoundToInt(ShieldBreakSeconds * f.UpdateRate), 1, ushort.MaxValue);
            if (f.Unsafe.TryGetPointer(entity, out PhysicsObject* physics)) {
                physics->Velocity = new FPVector2(0, 5);
            }
            f.Events.MorePowerupUsed(entity, PowerupState.PowPower, f.Unsafe.GetPointer<Transform2D>(entity)->Position); // "crack" sound
        }

        /// <summary>
        /// Launch multiplier for a victim at the given %.
        /// </summary>
        public FP LaunchMultiplier(FP damagePercent, FP growth) {
            return KnockbackBase + damagePercent / 100 * growth;
        }

        /// <summary>
        /// Adds % to a player (capped).
        /// </summary>
        public void AddDamage(Frame f, MarioPlayer* mario, FP percent, EntityRef attacker = default) {
            if (percent <= 0 || mario->IsDead || mario->IsShielding || mario->SmashDodgeFrames > 0) {
                return;
            }
            FP before = mario->SmashDamage;
            mario->SmashDamage = FPMath.Min(mario->SmashDamage + percent * GetDamageMultiplier(f), MaxDamagePercent);
            if (f.Unsafe.TryGetPointer(attacker, out MarioPlayer* attackerMario) && attackerMario != mario) {
                // End-of-game stats
                FP dealt = mario->SmashDamage - before;
                attackerMario->SmashDamageDealt += dealt;
                attackerMario->SmashBestHit = FPMath.Max(attackerMario->SmashBestHit, dealt);
            }
            mario->UsedAirJump = false; // getting hit gives the air jump back (like Smash)
        }

        /// <summary>
        /// Called after a player was stomped / ground pounded by another one (MarioPlayerSystem): adds % and scales
        /// the knockback that was just applied.
        /// </summary>
        public static void OnStomped(Frame f, EntityRef defender, MarioPlayer* defenderMario) {
            if (!TryGet(f, out SmashBrosGamemode smash)) {
                return;
            }
            bool groundpound = defenderMario->CurrentKnockback == KnockbackStrength.Groundpound;
            EntityRef attacker = defenderMario->LastAttacker;
            // Teams: a teammate's stomp only pushes (no %), unless "Team attack" is Full
            bool teammate = f.Global->Rules.TeamsEnabled && f.Global->Rules.TeamAttack != TeamAttackOptions.Full
                && f.Unsafe.TryGetPointer(attacker, out MarioPlayer* attackerMario) && attackerMario->GetTeam(f) == defenderMario->GetTeam(f);
            if (!teammate) {
                smash.AddDamage(f, defenderMario, groundpound ? smash.GroundpoundStompDamagePercent : smash.StompDamagePercent, attacker);
            }
            if (f.Unsafe.TryGetPointer(defender, out PhysicsObject* physics)) {
                FP multiplier = 1 + defenderMario->SmashDamage / 100 * smash.StompKnockbackGrowth;
                physics->Velocity *= multiplier;
                // Smaller pause than the bat (stomps launch less)
                smash.StartHitlag(f, defender, defenderMario, attacker, multiplier * FP._0_50);
            }
        }
    }
}
