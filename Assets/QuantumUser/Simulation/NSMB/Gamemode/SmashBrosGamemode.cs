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
            foreach ((_, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                ResetPlayer(mario);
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
        public void ResetPlayer(MarioPlayer* mario) {
            mario->SmashDamage = 0;
            mario->UsedAirJump = false;
            mario->ShieldHealth = ShieldMaxHealth;
            mario->ShieldBreakFrames = 0;
            mario->IsShielding = false;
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
        public void AddDamage(Frame f, MarioPlayer* mario, FP percent) {
            if (percent <= 0 || mario->IsDead || mario->IsShielding) {
                return;
            }
            mario->SmashDamage = FPMath.Min(mario->SmashDamage + percent * GetDamageMultiplier(f), MaxDamagePercent);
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
            smash.AddDamage(f, defenderMario, groundpound ? smash.GroundpoundStompDamagePercent : smash.StompDamagePercent);
            if (f.Unsafe.TryGetPointer(defender, out PhysicsObject* physics)) {
                FP multiplier = 1 + defenderMario->SmashDamage / 100 * smash.StompKnockbackGrowth;
                physics->Velocity *= multiplier;
            }
        }
    }
}
