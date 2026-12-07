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

        public static bool IsActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is BombSmashGamemode;
        }

        public override void EnableGamemode(Frame f) {
            f.SystemEnable<BombSmashSystem>();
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
