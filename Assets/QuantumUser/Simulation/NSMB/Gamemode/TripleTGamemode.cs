using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// "Triple T": every player has a baseball bat (powerup button) and there is one ball. With "LethalBall" (default):
    /// hit the ball to make it yours, it flies straight, bounces off everything and gets faster with each hit; it KOs
    /// the first opponent it touches. Without it: the bat launches players, the ball pushes them. Lives and win
    /// conditions behave like Knockout.
    /// </summary>
    public unsafe class TripleTGamemode : KnockoutGamemode {

        // Swing timing (frames, 60 per second)
        public byte SwingDurationFrames = 16;
        public byte HitStartFrame = 3;   // the bat starts hitting on this frame of the swing...
        public byte HitEndFrame = 10;    // ...and stops after this one
        public byte SwingCooldownFrames = 20; // after the swing ends
        public byte SwingBufferFrames = 8;    // swing pressed up to this early (cooldown, swing in progress): starts as soon as possible
        public byte BallHitCooldownFrames = 4; // cooldown after a swing that hit the ball (quick returns)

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

        [UnityEngine.Header("Lethal ball (Triple T only, not Smash Bros): one hit from the ball = KO")]
        public bool LethalBall = true;          // the batted ball flies straight, bounces off everything, kills opponents
        public FP LethalBaseSpeed = 8;          // first hit
        public FP LethalSpeedMultiplier = FP._1 + FP._0_05; // each hit: speed x this...
        public FP LethalSpeedBonus = FP._1;     // ...+ this
        public FP LethalMaxSpeed = 30;
        public FP LethalSlowdownDelay = 2;      // seconds after a hit without anyone touching the ball...
        public FP LethalSlowdownPerSecond = FP._0_25; // ...then it loses this part of its extra speed (above the base speed) per second
        public FP LethalHitstopBase = 2;        // freeze (frames) of the batter and the ball on a hit...
        public FP LethalHitstopPerSpeed = FP._0_33; // ...+ this per unit of speed
        public byte LethalKillHitstop = 24;     // freeze of the victim before the KO (+ half the speed)
        public FP LethalSmashBonus = FP._1 + FP._0_10;   // aerial down hit (spike): extra speed
        public FP LethalPerfectBonus = FP._1 + FP._0_20; // perfect counter (hit an incoming ball right at the start of the swing)
        public FP LethalSuperBonus = FP._1_50;  // super hit (special meter full)
        public byte LethalSpecialHits = 4;      // hits to fill the special meter
        public bool LethalHoming = true;        // a batted ball homes in on the nearest opponent of the batter...
        public FP LethalHomingStrength = 5;     // ...turning this fast (higher = tighter curve)

        [UnityEngine.Header("Lethal ball, \"Ball hit\" room rule = Launch / Launch + %: launched instead of KO, lose a life out of the blast zones")]
        public FP LethalLaunchMin = FP._0_75;   // launch (x HitSpeedX / Y) at the base speed...
        public FP LethalLaunchMax = 2;          // ...and at max speed
        public byte LethalLaunchHitstop = 6;    // freeze of the victim before the launch (+ a quarter of the speed)
        public FP LethalDamagePercent = 8;      // Launch + %: % added by the ball (+ the same again at max speed)...
        public FP LethalKnockbackBase = FP._0_50; // ...launch x (base + % / 100 x growth)
        public FP LethalKnockbackGrowth = FP._0_75;
        public FP LethalMaxDamagePercent = 999;
        public FP LethalBlastZoneSide = 8;      // distance past the stage edges = out
        public FP LethalBlastZoneTop = 9;
        public FP LethalBlastZoneBottom = 5;

        [UnityEngine.Header("Double jump (like Smash Bros), refreshed on the ground and on walls")]
        public bool AirJump = true;
        public FP AirJumpVelocityMultiplier = FP._1 + FP._0_25;

        /// <summary>Lethal ball rules active (Triple T, not Smash Bros which shares this gamemode code).</summary>
        public bool IsLethal => LethalBall && Baseball && this is not SmashBrosGamemode;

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
