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

        [UnityEngine.Header("Baseball: a ball to hit back and forth with the bat (ping-pong)")]
        public bool Baseball = true;
        public FP BallRespawnSeconds = 3;       // after the ball was lost (out of the stage)
        public FP BallRadius = FP._0_25;
        public FP BallGravity = 12;             // neutral ball only
        public FP BallBounce = FP._0_75;        // neutral ball: speed kept when bouncing on the ground
        public FP BallBaseSpeed = 7;            // first hit
        public FP BallSpeedPerHit = FP._1_50;   // each hit back makes it faster...
        public FP BallMaxSpeed = 20;            // ...up to this
        public FP BallLiveSeconds = 4;          // a batted ball that hit nobody becomes neutral again
        public FP BallLaunchMin = FP._0_75;     // launch of the player it hits, at the base speed...
        public FP BallLaunchMax = FP._1_50 + FP._0_25; // ...and at max speed (x bat launch speed)
        public FP BallSmashDamagePercent = 10;  // Smash Bros: % added by the ball (+ the same again at max speed)

        public static bool IsActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is TripleTGamemode;
        }

        public override void EnableGamemode(Frame f) {
            base.EnableGamemode(f);
            f.SystemEnable<TripleTSystem>();
            f.Global->TripleTBallTimer = 60; // first ball one second after the start
        }

        public override void DisableGamemode(Frame f) {
            base.DisableGamemode(f);
            f.SystemDisable<TripleTSystem>();
            // No ball left behind
            // (one at a time: never destroy while iterating)
            for (int i = 0; i < 16; i++) {
                EntityRef ball = EntityRef.None;
                foreach ((var entity, _) in f.Unsafe.GetComponentBlockIterator<TripleTBall>()) {
                    ball = entity;
                    break;
                }
                if (!f.Exists(ball)) {
                    break;
                }
                f.Destroy(ball);
            }
        }
    }
}
