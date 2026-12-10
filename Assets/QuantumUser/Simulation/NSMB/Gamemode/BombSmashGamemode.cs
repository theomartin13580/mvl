using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// "Bomb Smash": every player can throw lit Bob-ombs with the powerup button (hold Down / crouch to drop
    /// one at your feet). Nobody takes damage: explosions only push players around and destroy breakable blocks.
    /// The only way to lose a life is to fall off the map (or into lava/poison).
    /// Lives, win conditions and "no items" behave like Knockout.
    /// </summary>
    public unsafe class BombSmashGamemode : KnockoutGamemode {

        // Filled automatically in the editor (BombSmashGamemodeSetup) with BobombEntityPrototype.
        public AssetRef<EntityPrototype> BobombPrototype;

        // Throwing
        public byte ThrowCooldownFrames = 40;
        public int MaxBombsPerPlayer = 2;
        public FP ThrowSpeedX = 5;
        public FP ThrowSpeedY = 4;
        // 0 = keep the Bob-omb's own fuse / explosion radius.
        public ushort FuseFrames = 0;
        public FP ExplosionRadius = 0;

        // Explosions push players instead of damaging them.
        public FP BlastSpeedX = 5;
        public FP BlastSpeedY = 6;

        [UnityEngine.Header("Cumulative knockback: each blast adds %, the launch grows with it (reset on each new life)")]
        public FP BlastDamagePercent = 15;
        public FP BlastKnockbackGrowth = FP._0_75;   // launch x (1 + % / 100 x growth)
        public FP MaxBlastPercent = 300;

        [UnityEngine.Header("Thrown bombs: small bounces, stop quickly, explode on a direct hit")]
        public FP BounceMinFallSpeed = 4;
        public FP BounceFactor = FP._0_25;           // speed kept after a bounce on the ground
        public FP GroundFriction = FP._0_75 + FP._0_10; // horizontal speed kept per frame on the ground (lower = stops faster)
        public FP WallBounceFactor = FP._0_25 + FP._0_10; // horizontal speed kept when bouncing off a wall
        public bool ExplodeOnPlayerContact = true;   // a flying bomb that touches an opponent explodes right away
        public FP ContactMinSpeed = 2;               // ...if it moves at least this fast (a bomb lying on the ground is a trap)

        [UnityEngine.Header("Chain reaction: a blast sets off the bombs around it")]
        public bool ChainReaction = true;
        public ushort ChainDelayFrames = 8;

        [UnityEngine.Header("Return: jump on a lit bomb to send it back")]
        public bool ReturnBombs = true;
        public FP ReturnSpeedX = 7;
        public FP ReturnSpeedY = 3;
        public ushort ReturnMinFuseFrames = 60;

        [UnityEngine.Header("Special bombs falling from the sky (single use)")]
        public FP SpecialBombIntervalSeconds = 12;   // 0 = none
        public int MaxSpecialPickups = 2;
        public FP PickupLifeSeconds = 20;
        public FP MegaRadiusMultiplier = 2;
        public FP ClusterRadiusMultiplier = FP._0_50 + FP._0_10;
        public ushort ClusterFuseFrames = 40;
        public int ClusterCount = 3;

        public enum SpecialBombType : byte { None = 0, Mega = 1, Ice = 2, Sticky = 3, Cluster = 4 }
        public const int SpecialBombTypeCount = 4;

        public static bool IsActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is BombSmashGamemode;
        }

        public static bool TryGet(Frame f, out BombSmashGamemode bombSmash) {
            bombSmash = f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) ? gamemode as BombSmashGamemode : null;
            return bombSmash != null;
        }

        public override void EnableGamemode(Frame f) {
            f.SystemEnable<BombSmashSystem>();
            f.Global->BombPickupTimer = FPMath.RoundToInt(SpecialBombIntervalSeconds * f.UpdateRate);
            foreach ((_, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                mario->SmashDamage = 0;
                mario->BombSmashSpecial = 0;
            }
            // Destroyed blocks come back every X seconds (0 = never), so the map doesn't end up empty.
            // Set in the room's rules menu (default value: DefaultRules.BlockRefreshSeconds in the asset).
            int interval = Math.Max(0, Math.Min(f.Global->Rules.BlockRefreshSeconds * f.UpdateRate, ushort.MaxValue));
            f.Global->AutomaticStageRefreshTimer = f.Global->AutomaticStageRefreshInterval = (ushort) interval;
        }

        public override void DisableGamemode(Frame f) {
            f.SystemDisable<BombSmashSystem>();
        }
    }
}
