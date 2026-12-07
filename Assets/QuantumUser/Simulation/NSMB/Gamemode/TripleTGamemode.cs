using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// "Triple T": every player has a baseball bat (powerup button). A bat hit sends the other player
    /// flying, like a Bob-omb explosion in Bomb Smash. Nobody takes damage: the only way to lose a life
    /// is to fall off the map. Lives and win conditions behave like Knockout.
    /// </summary>
    public unsafe class TripleTGamemode : KnockoutGamemode {

        // Swing timing (frames, 60 per second)
        public byte SwingDurationFrames = 16;
        public byte HitStartFrame = 3;   // the bat starts hitting on this frame of the swing...
        public byte HitEndFrame = 10;    // ...and stops after this one
        public byte SwingCooldownFrames = 20; // after the swing ends

        // Hit area in front of the player (units; 1 tile = 0.5)
        public FP HitRange = 1;
        public FP HitHeight = FP._0_75;

        // Launch speed at 100% ("Bat strength" room rule)
        public FP HitSpeedX = 6;
        public FP HitSpeedY = 6;

        public static bool IsActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is TripleTGamemode;
        }

        public override void EnableGamemode(Frame f) {
            base.EnableGamemode(f);
            f.SystemEnable<TripleTSystem>();
        }

        public override void DisableGamemode(Frame f) {
            base.DisableGamemode(f);
            f.SystemDisable<TripleTSystem>();
        }
    }
}
