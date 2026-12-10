using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// Triple T rules (only enabled while the TripleTGamemode is active):
    /// - Powerup button = swing the baseball bat;
    /// - lethal ball (Triple T, default): one ball, the bat hits only the ball, the ball flies straight, speeds up with
    ///   every hit and KOs the first opponent it touches (see LethalBatHit, UpdateLethalPlayer);
    /// - otherwise: players in front of the bat during the swing are launched (strength = room rule "Bat strength");
    /// - enemies and ice blocks in front of the bat are knocked away (like in a Bob-omb explosion);
    /// - nobody takes damage otherwise.
    /// The bat logic itself (UpdateBat) is also used by the "Bat" powerup, see SpecialPowerupSystem.
    /// </summary>
    public unsafe class TripleTSystem : SystemMainThread, ISignalOnMarioPlayerTakeDamage {

        public struct BatSettings {
            public byte SwingDurationFrames, HitStartFrame, HitEndFrame, SwingCooldownFrames;
            public byte SwingBufferFrames;        // 0 = no input buffer
            public byte BallHitCooldownFrames;    // cooldown after a swing that hit a ball (0 = the normal cooldown)
            public FP HitRange, HitHeight;
            public FP LaunchSpeedX, LaunchSpeedY; // 0 = the normal knockback speed only
            public int StarsToDrop;               // stars / coins dropped by the player that gets hit
            public bool IgnoreInvincibility;      // Triple T: hit even during invincibility frames / starman
            public bool IgnoreKnockbackImmunity;  // a player already flying from a hit can be hit again right away
            public bool UseTeamAttackRule;        // true = follow the room's "Team attack" rule, false = never hit teammates
            public SmashBrosGamemode Smash;       // Smash Bros: hits add % and launch further with more % (null otherwise)
            public bool NoPlayerHits;             // Triple T lethal ball: the bat only hits the ball (and enemies)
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
                SwingBufferFrames = gamemode.SwingBufferFrames,
                BallHitCooldownFrames = gamemode.BallHitCooldownFrames,
                HitRange = gamemode.HitRange,
                HitHeight = gamemode.HitHeight,
                LaunchSpeedX = gamemode.HitSpeedX * multiplier,
                LaunchSpeedY = gamemode.HitSpeedY * multiplier,
                StarsToDrop = 0,
                IgnoreInvincibility = true,
                IgnoreKnockbackImmunity = true,
                UseTeamAttackRule = false,
            };

            SmashBrosGamemode smash = gamemode as SmashBrosGamemode;
            if (smash != null) {
                // Smash Bros: respawn / getup invincibility is respected, but combos in the air are allowed.
                settings.IgnoreInvincibility = false;
                settings.Smash = smash;
                // Teams: follow the room's "Team attack" rule (None = no hits, KnockbackOnly = push without %, Full)
                settings.UseTeamAttackRule = true;
            }

            if (smash != null) {
                UpdateSkyItems(f, smash);
            }

            // Lethal ball (Triple T): the bat doesn't touch players, only the ball does
            bool lethal = gamemode.IsLethal;
            settings.NoPlayerHits = lethal;

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (lethal && UpdateLethalPlayer(f, gamemode, entity, mario)) {
                    continue; // frozen (hit pause) or about to be KO: no action, the swing is paused too
                }
                if (smash == null && gamemode.AirJump) {
                    UpdateAirJump(f, gamemode, entity, mario);
                }
                bool canSwing = true;
                if (smash != null) {
                    UpdateSmash(f, smash, entity, mario);
                    // No swing while shielding or stunned by a broken shield
                    canSwing = !mario->IsShielding && mario->ShieldBreakFrames == 0 && mario->SmashLedgeSide == 0
                        && mario->SmashHitlagFrames == 0 && mario->SmashDodgeFrames == 0;
                }
                UpdateBat(f, settings, entity, mario, canSwing);
            }

            if (gamemode.Baseball) {
                UpdateBaseballs(f, gamemode, settings);
            }
        }

        // ---------------- Baseball (ping-pong with the bat) ----------------

        /// <summary>
        /// One ball on the stage: spawns above the stage, falls and bounces while neutral. When batted it flies
        /// straight, bouncing off walls, faster with each hit back, and launches the first opponent it touches.
        /// </summary>
        private static void UpdateBaseballs(Frame f, TripleTGamemode gamemode, in BatSettings settings) {
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);

            int balls = 0;
            EntityRef lost = EntityRef.None;
            foreach ((var ballEntity, var ball) in f.Unsafe.GetComponentBlockIterator<TripleTBall>()) {
                balls++;
                if (ball->HitstopFrames > 0) {
                    ball->HitstopFrames--; // hit pause: frozen in the air, touches nobody
                    continue;
                }
                if (!MoveBall(f, gamemode, stage, ballEntity, ball)) {
                    lost = ballEntity; // destroyed after the loop
                    continue;
                }
                BallPlayerContacts(f, gamemode, settings, ballEntity, ball);
            }
            if (f.Exists(lost)) {
                // Lost (out of the stage or stuck in a wall): a new one comes later
                f.Destroy(lost);
                f.Global->TripleTBallTimer = FPMath.RoundToInt(gamemode.BallRespawnSeconds * f.UpdateRate);
                balls--;
            }

            if (balls == 0 && --f.Global->TripleTBallTimer <= 0) {
                if (TryFindSkyItemSpot(f, stage, out FPVector2 spot)) {
                    EntityRef newBall = f.Create();
                    f.Add(newBall, Transform2D.Create(spot));
                    f.Add(newBall, new TripleTBall());
                } else {
                    f.Global->TripleTBallTimer = f.UpdateRate; // no safe spot: try again in a second
                }
            }
        }

        /// <summary>Moves a ball one frame (X then Y, bouncing on tiles). False = the ball is lost.</summary>
        private static bool MoveBall(Frame f, TripleTGamemode gamemode, VersusStageData stage, EntityRef entity, TripleTBall* ball) {
            var transform = f.Unsafe.GetPointer<Transform2D>(entity);
            FP radius = gamemode.BallRadius;
            bool live = f.Exists(ball->Owner) && !ball->Bunted; // a bunted ball falls like a neutral one

            if (live) {
                // Lethal ball: flies until it hits someone, never slows down
                if (ball->LiveFrames < ushort.MaxValue) {
                    ball->LiveFrames++;
                }
                if (gamemode.IsLethal && gamemode.LethalHoming) {
                    HomeIn(f, gamemode, entity, ball);
                }
                if (gamemode.IsLethal && ball->LiveFrames > FPMath.RoundToInt(gamemode.LethalSlowdownDelay * f.UpdateRate)
                    && ball->Speed > gamemode.LethalBaseSpeed) {
                    // Nobody touched it for a while: it slowly loses its extra speed, so a rally never becomes unplayable
                    FP extra = (ball->Speed - gamemode.LethalBaseSpeed) * (1 - FPMath.Clamp01(gamemode.LethalSlowdownPerSecond * f.DeltaTime));
                    FP newSpeed = gamemode.LethalBaseSpeed + extra;
                    FP current = ball->Velocity.Magnitude;
                    if (current > FP._0_10) {
                        ball->Velocity = ball->Velocity / current * newSpeed;
                    }
                    ball->Speed = newSpeed;
                }
                if (!gamemode.IsLethal && ball->LiveFrames > FPMath.RoundToInt(gamemode.BallLiveSeconds * f.UpdateRate)) {
                    // Nobody hit: back to a harmless falling ball
                    ball->Owner = EntityRef.None;
                    ball->Rally = 0;
                    ball->Velocity *= FP._0_50;
                    live = false;
                }
            } else {
                ball->Velocity.Y = FPMath.Max(ball->Velocity.Y - gamemode.BallGravity * f.DeltaTime, -10);
            }

            // Inside a wall / the ground for a while (slope, corner, fast ball): pushed back out above, never deleted
            Shape2D shape = Shape2D.CreateBox(new FPVector2(radius / 2, radius / 2));
            if (PhysicsObjectSystem.BoxInGround(f, transform->Position, shape, false, stage, entity)) {
                if (++ball->StuckFrames > 10) {
                    if (!Unstick(f, stage, entity, transform, shape)) {
                        if (++ball->StuckFrames > 120) {
                            return false; // really buried: lost, a new one comes later
                        }
                        return true;
                    }
                    ball->StuckFrames = 0;
                    ball->Velocity = new FPVector2(ball->Velocity.X * FP._0_50, FPMath.Max(ball->Velocity.Y, 2));
                }
            } else {
                ball->StuckFrames = 0;
            }

            FPVector2 pos = transform->Position;
            bool bounced = false;
            FP impact = 0;

            // Horizontal
            if (ball->Velocity.X != 0) {
                int dir = ball->Velocity.X > 0 ? 1 : -1;
                FP move = FPMath.Abs(ball->Velocity.X) * f.DeltaTime;
                if (PhysicsObjectSystem.Raycast(f, stage, pos, new FPVector2(dir, 0), move + radius, out PhysicsContact wall)) {
                    impact = FPMath.Max(impact, FPMath.Abs(ball->Velocity.X));
                    pos.X = wall.Position.X - dir * radius;
                    ball->Velocity.X = -ball->Velocity.X * (live ? 1 : gamemode.BallBounce);
                    bounced = true;
                } else {
                    pos.X += ball->Velocity.X * f.DeltaTime;
                }
            }

            // Vertical
            if (ball->Velocity.Y != 0) {
                int dir = ball->Velocity.Y > 0 ? 1 : -1;
                FP move = FPMath.Abs(ball->Velocity.Y) * f.DeltaTime;
                if (PhysicsObjectSystem.Raycast(f, stage, pos, new FPVector2(0, dir), move + radius, out PhysicsContact floor)) {
                    impact = FPMath.Max(impact, FPMath.Abs(ball->Velocity.Y));
                    pos.Y = floor.Position.Y - dir * radius;
                    if (live) {
                        ball->Velocity.Y = -ball->Velocity.Y;
                    } else {
                        ball->Velocity.Y = -ball->Velocity.Y * gamemode.BallBounce;
                        if (dir < 0 && ball->Velocity.Y < FP._1_50) {
                            ball->Velocity.Y = 0; // resting on the ground
                            ball->Velocity.X *= FP._1 - FP._0_05;
                        }
                    }
                    bounced = true;
                } else {
                    pos.Y += ball->Velocity.Y * f.DeltaTime;
                }
            }

            if (bounced && impact > 2) {
                f.Events.TripleTBallBounced(entity, pos);
            }

            // Edges of the stage: the ball bounces off them instead of being lost
            if (stage.IsWrappingLevel) {
                pos = QuantumUtils.WrapWorld(stage, pos, out _);
            } else {
                FP minX = stage.StageWorldMin.X + radius, maxX = stage.StageWorldMax.X - radius;
                if (pos.X < minX) {
                    pos.X = minX;
                    ball->Velocity.X = FPMath.Abs(ball->Velocity.X);
                } else if (pos.X > maxX) {
                    pos.X = maxX;
                    ball->Velocity.X = -FPMath.Abs(ball->Velocity.X);
                }
            }
            FP top = FPMath.Max(stage.StageWorldMax.Y, stage.CameraMaxPosition.Y) + 2;
            if (pos.Y > top) {
                pos.Y = top;
                ball->Velocity.Y = -FPMath.Abs(ball->Velocity.Y);
            }
            FP bottom = stage.StageWorldMin.Y;
            if (pos.Y < bottom) {
                if (!live) {
                    return false; // a neutral ball falling into a pit is lost (a new one comes later)
                }
                pos.Y = bottom + radius;
                ball->Velocity.Y = FPMath.Abs(ball->Velocity.Y);
            }

            transform->Position = pos;
            return true;
        }

        /// <summary>Moves a ball stuck in the ground to the nearest free spot above it (up to 4 tiles). False = none.</summary>
        private static bool Unstick(Frame f, VersusStageData stage, EntityRef entity, Transform2D* transform, Shape2D shape) {
            for (int i = 1; i <= 16; i++) {
                FPVector2 candidate = transform->Position + new FPVector2(0, FP._0_25 * i);
                if (!PhysicsObjectSystem.BoxInGround(f, candidate, shape, false, stage, entity)) {
                    transform->Position = candidate;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A live ball launches the first opponent it touches (away from where it came from), then bounces off them
        /// and becomes neutral. A neutral ball is just pushed by players walking into it.
        /// </summary>
        private static void BallPlayerContacts(Frame f, TripleTGamemode gamemode, in BatSettings settings, EntityRef ballEntity, TripleTBall* ball) {
            FPVector2 ballPos = f.Unsafe.GetPointer<Transform2D>(ballEntity)->Position;
            FP radius = gamemode.BallRadius;
            bool live = f.Unsafe.TryGetPointer(ball->Owner, out MarioPlayer* owner) && !ball->Bunted;
            bool teams = f.Global->Rules.TeamsEnabled;
            bool lethal = gamemode.IsLethal;

            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (mario->IsDead || mario->IsRespawning || f.Exists(mario->CurrentPipe)) {
                    continue;
                }
                var transform = f.Unsafe.GetPointer<Transform2D>(entity);
                var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;
                QuantumUtils.UnwrapWorldLocations(f, ballPos, transform->Position + shape.Centroid, out FPVector2 b, out FPVector2 p);
                FPVector2 diff = p - b;
                if (FPMath.Abs(diff.X) > shape.Box.Extents.X + radius || FPMath.Abs(diff.Y) > shape.Box.Extents.Y + radius) {
                    continue;
                }
                var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);

                if (!live) {
                    // Neutral: a little kick when walking / running into it
                    if (FPMath.Abs(physics->Velocity.X) > FP._0_50) {
                        ball->Velocity = new FPVector2(physics->Velocity.X * FP._1_25, FPMath.Max(ball->Velocity.Y, 3));
                    }
                    continue;
                }
                if (entity == ball->Owner || (teams && mario->GetTeam(f) == owner->GetTeam(f))) {
                    continue;
                }

                if (lethal) {
                    // One hit = KO: the victim freezes (longer the faster the ball was), then dies
                    if (!f.Unsafe.TryGetPointer(entity, out BatSwinger* victim)) {
                        f.Add<BatSwinger>(entity);
                        victim = f.Unsafe.GetPointer<BatSwinger>(entity);
                    }
                    if (victim->DeathFrames > 0 || victim->HitstopFrames > 0 || mario->DamageInvincibilityFrames > 0 || mario->IsStarmanInvincible) {
                        continue; // already KO / already hit / just respawned: the ball goes through
                    }
                    int hitMode = f.Global->Rules.TripleTHitMode;
                    int freeze;
                    if (hitMode == 0) {
                        // K.O.
                        freeze = System.Math.Clamp(gamemode.LethalKillHitstop + FPMath.RoundToInt(ball->Speed / 2), 1, 255);
                        victim->DeathFrames = (byte) freeze;
                        victim->HitstopFrames = 0;
                    } else {
                        // Launch: stronger the faster the ball was (and, with %, the more damage the victim has)
                        FP speedT = gamemode.LethalMaxSpeed > 0 ? FPMath.Clamp01(ball->Speed / gamemode.LethalMaxSpeed) : 0;
                        FP power = gamemode.LethalLaunchMin + (gamemode.LethalLaunchMax - gamemode.LethalLaunchMin) * speedT;
                        if (hitMode == 2) {
                            mario->SmashDamage = FPMath.Min(mario->SmashDamage + gamemode.LethalDamagePercent * (1 + speedT), gamemode.LethalMaxDamagePercent);
                            power *= gamemode.LethalKnockbackBase + mario->SmashDamage / 100 * gamemode.LethalKnockbackGrowth;
                        }
                        // Away from the ball, always a bit upward
                        int side = ball->Velocity.X != 0 ? (ball->Velocity.X > 0 ? 1 : -1) : (diff.X < 0 ? -1 : 1);
                        victim->LaunchVelocity = new FPVector2(settings.LaunchSpeedX * side * power, settings.LaunchSpeedY * power);
                        freeze = System.Math.Clamp(gamemode.LethalLaunchHitstop + FPMath.RoundToInt(ball->Speed / 4), 1, 255);
                        victim->HitstopFrames = (byte) freeze;
                        mario->UsedAirJump = false; // getting hit gives the air jump back (like Smash)
                    }
                    victim->DeathAttacker = ball->Owner;
                    victim->SwingFrames = 0;
                    victim->Charging = false;
                    physics->Velocity = FPVector2.Zero;
                    ball->HitstopFrames = (byte) freeze;
                    f.Events.TripleTBallHitPlayer(ballEntity, entity, ballPos, ball->Rally, hitMode == 0, ball->Speed);

                    // Then the ball pops up, harmless, back to the base speed
                    int away = ball->Velocity.X != 0 ? (ball->Velocity.X > 0 ? -1 : 1) : (diff.X < 0 ? 1 : -1);
                    ball->Velocity = new FPVector2(away * 2, 6);
                    ball->Owner = EntityRef.None;
                    ball->Bunted = false;
                    ball->Target = EntityRef.None;
                    ball->Rally = 0;
                    ball->Speed = 0;
                    return;
                }

                // Smash Bros shield: the ball bounces off
                if (settings.Smash != null && mario->IsShielding) {
                    ball->Velocity = new FPVector2(-ball->Velocity.X, FPMath.Abs(ball->Velocity.Y) + 2) * FP._0_50;
                    ball->Owner = EntityRef.None;
                    ball->Rally = 0;
                    f.Events.PlayBumpSound(entity);
                    return;
                }

                bool fromRight = ball->Velocity.X != 0 ? ball->Velocity.X < 0 : diff.X < 0;
                if (!mario->DoKnockback(f, entity, fromRight, 0, KnockbackStrength.Groundpound, ball->Owner,
                        bypassDamageInvincibility: settings.IgnoreInvincibility, ignoreInvincibleStates: settings.IgnoreInvincibility,
                        ignoreKnockbackImmunity: true)) {
                    continue; // protected (respawn, dodge, parry...): the ball goes through
                }

                // Launch: stronger the faster the ball was going
                FP range = gamemode.BallMaxSpeed - gamemode.BallBaseSpeed;
                FP t = range > 0 ? FPMath.Clamp01((ball->Speed - gamemode.BallBaseSpeed) / range) : 0;
                FP launch = gamemode.BallLaunchMin + (gamemode.BallLaunchMax - gamemode.BallLaunchMin) * t;
                if (settings.Smash != null) {
                    settings.Smash.AddDamage(f, mario, gamemode.BallSmashDamagePercent * (1 + t), ball->Owner);
                    launch *= settings.Smash.LaunchMultiplier(mario->SmashDamage, settings.Smash.KnockbackGrowth);
                }
                int direction = fromRight ? -1 : 1;
                if (settings.LaunchSpeedX != 0 || settings.LaunchSpeedY != 0) {
                    physics->Velocity = new FPVector2(settings.LaunchSpeedX * direction * launch, settings.LaunchSpeedY * launch);
                }
                if (settings.Smash != null) {
                    settings.Smash.StartHitlag(f, entity, mario, ball->Owner, launch);
                }
                f.Events.TripleTBallHitPlayer(ballEntity, entity, ballPos, ball->Rally, false, ball->Speed);

                // The ball bounces off the player, harmless again
                ball->Velocity = new FPVector2(-direction * 2, 4);
                ball->Owner = EntityRef.None;
                ball->Rally = 0;
                ball->Speed = 0;
                return;
            }
        }

        /// <summary>
        /// The bat hits the ball: it flies the way the batter faces (up / down held = aimed up / down), faster than
        /// the last hit.
        /// </summary>
        private static void DoBallHits(Frame f, EntityRef entity, MarioPlayer* mario, BatSwinger* bat, FPVector2 boxCenter, FP halfRange, FP halfHeight) {
            TripleTGamemode gamemode = null;
            foreach ((var ballEntity, var ball) in f.Unsafe.GetComponentBlockIterator<TripleTBall>()) {
                if (AlreadyHit(bat, ballEntity)) {
                    continue;
                }
                if (gamemode == null && (!f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset) || (gamemode = asset as TripleTGamemode) == null)) {
                    return;
                }
                FPVector2 ballPos = f.Unsafe.GetPointer<Transform2D>(ballEntity)->Position;
                QuantumUtils.UnwrapWorldLocations(f, boxCenter, ballPos, out FPVector2 box, out FPVector2 target);
                FPVector2 diff = target - box;
                // A bit generous (easier to hit back), and more so the faster the ball: it can be hit up to
                // 3 frames of travel before it reaches the bat, so fast balls don't slip past the swing.
                FP reach = gamemode.BallRadius + FP._0_25 + ball->Speed * f.DeltaTime * 3;
                if (FPMath.Abs(diff.X) > halfRange + reach || FPMath.Abs(diff.Y) > halfHeight + reach) {
                    continue;
                }
                if (bat->HitCount < bat->Hits.Length) {
                    bat->Hits[bat->HitCount++] = ballEntity;
                }

                if (gamemode.IsLethal) {
                    LethalBatHit(f, gamemode, entity, mario, bat, ballEntity, ball, ballPos);
                    continue;
                }

                bool rally = f.Exists(ball->Owner) && ball->Speed > 0;
                ball->Speed = rally ? FPMath.Min(ball->Speed + gamemode.BallSpeedPerHit, gamemode.BallMaxSpeed) : gamemode.BallBaseSpeed;
                ball->Rally = (byte) System.Math.Min(ball->Rally + 1, 255);
                ball->Owner = entity;
                ball->LiveFrames = 0;

                // Aim: slightly up by default, up / down when held
                Input input = mario->PlayerRef.IsValid ? *f.GetPlayerInput(mario->PlayerRef) : default;
                FPVector2 aim = input.Up.IsDown ? new FPVector2(1, 1) : input.Down.IsDown ? new FPVector2(1, -FP._0_75) : new FPVector2(1, FP._0_20);
                aim = aim.Normalized;
                ball->Velocity = new FPVector2(aim.X * (mario->FacingRight ? 1 : -1), aim.Y) * ball->Speed;
                f.Events.TripleTBallBatted(ballEntity, entity, ballPos, ball->Rally, 0, ball->Speed);
            }
        }

        /// <summary>
        /// Lethal ball: the bat hits the ball. Kind of hit from the input:
        /// - straight ahead (nothing held), up (up held);
        /// - smash: down held in the air = spiked down, extra speed;
        /// - bunt: down held on the ground = soft pop up, harmless, the speed is kept for the next hit;
        /// - perfect counter: an opponent's ball hit right at the start of the swing = extra speed;
        /// - super hit: when the special meter is full (one point per hit) = big speed boost and a long freeze.
        /// The batter and the ball freeze for a moment (longer the faster the ball), then it flies straight.
        /// </summary>
        private static void LethalBatHit(Frame f, TripleTGamemode gamemode, EntityRef entity, MarioPlayer* mario, BatSwinger* bat,
            EntityRef ballEntity, TripleTBall* ball, FPVector2 ballPos) {

            Input input = mario->PlayerRef.IsValid ? *f.GetPlayerInput(mario->PlayerRef) : default;
            int facing = mario->FacingRight ? 1 : -1;
            FP previous = ball->Speed;
            byte kind;

            if (input.Down.IsDown && f.Unsafe.GetPointer<PhysicsObject>(entity)->IsTouchingGround) {
                // Bunt
                ball->Bunted = true;
                ball->Owner = entity;
                ball->Target = EntityRef.None;
                ball->Velocity = new FPVector2(facing * FP._1_50, 7);
                ball->HitstopFrames = 3;
                bat->HitstopFrames = 3;
                f.Events.TripleTBallBatted(ballEntity, entity, ballPos, ball->Rally, 2, previous);
                return;
            }

            bool incoming = f.Exists(ball->Owner) && ball->Owner != entity && !ball->Bunted;
            FP speed = previous > 0
                ? previous * gamemode.LethalSpeedMultiplier + gamemode.LethalSpeedBonus
                : gamemode.LethalBaseSpeed;
            FP cap = gamemode.LethalMaxSpeed;
            FPVector2 aim;
            if (input.Down.IsDown) {
                kind = 1; // smash (in the air)
                aim = new FPVector2(1, -1);
                speed *= gamemode.LethalSmashBonus;
            } else if (input.Up.IsDown) {
                kind = 0;
                aim = new FPVector2(1, 1);
            } else {
                kind = 0;
                aim = new FPVector2(1, 0);
            }
            if (incoming && bat->SwingFrames <= gamemode.HitStartFrame + 1) {
                kind = 3; // perfect counter
                speed *= gamemode.LethalPerfectBonus;
            }
            bool super = bat->Special >= gamemode.LethalSpecialHits;
            if (super) {
                kind = 4;
                speed *= gamemode.LethalSuperBonus;
                cap *= gamemode.LethalSuperBonus;
                bat->Special = 0;
            } else {
                bat->Special++;
            }
            speed = FPMath.Min(speed, cap);

            ball->Speed = speed;
            ball->Owner = entity;
            ball->Bunted = false;
            ball->Rally = (byte) System.Math.Min(ball->Rally + 1, 255);
            ball->LiveFrames = 0;
            aim = aim.Normalized;
            ball->Velocity = new FPVector2(aim.X * facing, aim.Y) * speed;
            ball->Target = gamemode.LethalHoming ? FindTarget(f, entity, ballPos) : EntityRef.None;

            // Hit pause: longer the faster the ball goes (time to see it coming)
            int freeze = FPMath.RoundToInt(gamemode.LethalHitstopBase + speed * gamemode.LethalHitstopPerSpeed);
            if (super) {
                freeze *= 2;
            }
            freeze = System.Math.Clamp(freeze, 2, 60);
            ball->HitstopFrames = (byte) freeze;
            bat->HitstopFrames = (byte) freeze;
            f.Events.TripleTBallBatted(ballEntity, entity, ballPos, ball->Rally, kind, speed);
        }

        /// <summary>Lethal ball: the nearest opponent of the batter that can be hit (alive, not a teammate).</summary>
        private static EntityRef FindTarget(Frame f, EntityRef batter, FPVector2 from) {
            bool teams = f.Global->Rules.TeamsEnabled;
            byte? team = f.Unsafe.TryGetPointer(batter, out MarioPlayer* batterMario) ? batterMario->GetTeam(f) : null;
            EntityRef best = EntityRef.None;
            FP bestDistance = FP.UseableMax;
            foreach ((var entity, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (entity == batter || mario->IsDead || mario->IsRespawning || (teams && team.HasValue && mario->GetTeam(f) == team)) {
                    continue;
                }
                if (f.Unsafe.TryGetPointer(entity, out BatSwinger* bat) && bat->DeathFrames > 0) {
                    continue; // already KO
                }
                QuantumUtils.UnwrapWorldLocations(f, from, f.Unsafe.GetPointer<Transform2D>(entity)->Position, out FPVector2 a, out FPVector2 b);
                FP distance = (b - a).SqrMagnitude;
                if (distance < bestDistance) {
                    bestDistance = distance;
                    best = entity;
                }
            }
            return best;
        }

        /// <summary>
        /// Lethal ball: turns toward its target (the middle of their body) at the same speed, so the targeted player must
        /// hit it back. A target that died / left gets replaced by the nearest other opponent.
        /// </summary>
        private static void HomeIn(Frame f, TripleTGamemode gamemode, EntityRef ballEntity, TripleTBall* ball) {
            FPVector2 ballPos = f.Unsafe.GetPointer<Transform2D>(ballEntity)->Position;
            if (!f.Unsafe.TryGetPointer(ball->Target, out MarioPlayer* target) || target->IsDead || target->IsRespawning) {
                ball->Target = FindTarget(f, ball->Owner, ballPos);
                if (!f.Unsafe.TryGetPointer(ball->Target, out target)) {
                    return; // nobody left: flies straight
                }
            }
            var targetTransform = f.Unsafe.GetPointer<Transform2D>(ball->Target);
            var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(ball->Target)->Shape;
            QuantumUtils.UnwrapWorldLocations(f, ballPos, targetTransform->Position + shape.Centroid, out FPVector2 a, out FPVector2 b);
            FPVector2 toTarget = b - a;
            FP speed = ball->Velocity.Magnitude;
            if (toTarget.SqrMagnitude < FP._0_01 || speed < FP._0_10) {
                return;
            }
            FPVector2 current = ball->Velocity / speed;
            FPVector2 wanted = toTarget.Normalized;
            FPVector2 turned = current + (wanted - current) * FPMath.Clamp01(gamemode.LethalHomingStrength * f.DeltaTime);
            if (turned.SqrMagnitude < FP._0_01) {
                turned = wanted; // exactly opposite: just face it
            }
            ball->Velocity = turned.Normalized * speed;
        }

        /// <summary>
        /// Triple T double jump (like Smash Bros): one extra jump in the air, refreshed on the ground, on walls and in water.
        /// </summary>
        private static void UpdateAirJump(Frame f, TripleTGamemode gamemode, EntityRef entity, MarioPlayer* mario) {
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            if (physics->IsTouchingGround || mario->IsWallsliding || physics->IsUnderwater) {
                mario->UsedAirJump = false;
                return;
            }
            if (mario->UsedAirJump || !mario->PlayerRef.IsValid || mario->IsDead || mario->IsRespawning) {
                return;
            }
            Input input = *f.GetPlayerInput(mario->PlayerRef);
            // The normal jump code (MarioPlayerSystem, earlier this frame) leaves JumpBufferFrames > 0 when the press
            // couldn't make a normal jump (in the air, no coyote time).
            if (!input.Jump.WasPressed || mario->JumpBufferFrames == 0
                || mario->IsInKnockback || mario->IsGroundpounding || mario->IsDrilling || mario->IsPropellerFlying
                || mario->WalljumpFrames > 0 || f.Exists(mario->CurrentPipe) || f.Exists(mario->HeldEntity)
                || mario->MegaMushroomStartFrames > 0 || f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {
                return;
            }
            var physicsInfo = f.FindAsset(mario->PhysicsAsset);
            mario->JumpBufferFrames = 0;
            mario->IsSpinnerFlying = false;
            physics->Velocity.Y = physicsInfo.JumpVelocity * gamemode.AirJumpVelocityMultiplier;
            mario->UsedAirJump = true;
            mario->JumpState = JumpState.DoubleJump;
            f.Events.MarioPlayerJumped(entity, mario->CurrentPowerupState, JumpState.DoubleJump, false, false);
        }

        /// <summary>
        /// Lethal ball: hit pause, pending KO / launch of a player, blast zones ("Ball hit" rule = Launch / Launch + %).
        /// True = frozen this frame (no movement, no swing).
        /// </summary>
        private static bool UpdateLethalPlayer(Frame f, TripleTGamemode gamemode, EntityRef entity, MarioPlayer* mario) {
            f.Unsafe.TryGetPointer(entity, out BatSwinger* bat);
            if (mario->IsDead || mario->IsRespawning) {
                if (bat != null) {
                    bat->DeathFrames = 0;
                    bat->HitstopFrames = 0;
                    bat->LaunchVelocity = FPVector2.Zero;
                }
                mario->SmashDamage = 0; // new life: back to 0%
                return false;
            }

            // Launch modes: launched (or fell) too far = lose a life
            if (f.Global->Rules.TripleTHitMode != 0) {
                var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
                FPVector2 pos = f.Unsafe.GetPointer<Transform2D>(entity)->Position;
                if ((!stage.IsWrappingLevel && (pos.X < stage.StageWorldMin.X - gamemode.LethalBlastZoneSide || pos.X > stage.StageWorldMax.X + gamemode.LethalBlastZoneSide))
                    || (!stage.IsVerticalWrappingLevel && (pos.Y > stage.StageWorldMax.Y + gamemode.LethalBlastZoneTop || pos.Y < stage.StageWorldMin.Y - gamemode.LethalBlastZoneBottom))) {
                    f.Events.MorePowerupUsed(entity, PowerupState.BobombPower, pos); // KO "boom"
                    mario->Death(f, entity, false, true, bat != null && f.Exists(bat->DeathAttacker) ? bat->DeathAttacker : entity);
                    return true;
                }
            }

            if (bat == null) {
                return false;
            }
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            if (bat->DeathFrames > 0) {
                physics->Velocity = FPVector2.Zero;
                if (--bat->DeathFrames == 0) {
                    mario->Death(f, entity, false, true, bat->DeathAttacker);
                }
                return true;
            }
            if (bat->HitstopFrames > 0) {
                physics->Velocity = FPVector2.Zero;
                if (--bat->HitstopFrames == 0 && bat->LaunchVelocity != FPVector2.Zero) {
                    // End of the hit pause of a player hit by the ball: launched
                    FPVector2 launch = bat->LaunchVelocity;
                    bat->LaunchVelocity = FPVector2.Zero;
                    mario->DoKnockback(f, entity, launch.X < 0, 0, KnockbackStrength.Groundpound, bat->DeathAttacker,
                        bypassDamageInvincibility: true, ignoreInvincibleStates: true, ignoreKnockbackImmunity: true);
                    physics->Velocity = launch;
                    return false;
                }
                return true;
            }
            return false;
        }

        /// <summary>
        /// Smash Bros: an item falls from the sky every "Items" room setting seconds (+ up to 50% random).
        /// </summary>
        private static void UpdateSkyItems(Frame f, SmashBrosGamemode smash) {
            FP intervalSeconds = smash.GetSkyItemInterval(f);
            if (intervalSeconds <= 0 || smash.SkyItems == null || smash.SkyItems.Length == 0) {
                return;
            }
            if (--f.Global->SmashItemTimer > 0) {
                return;
            }
            int interval = FPMath.RoundToInt(intervalSeconds * f.UpdateRate);
            f.Global->SmashItemTimer = interval + f.RNG->Next(0, interval / 2 + 1);

            int itemsOnStage = 0;
            foreach ((var countedItem, _) in f.Unsafe.GetComponentBlockIterator<CoinItem>()) {
                itemsOnStage++;
            }
            if (itemsOnStage >= smash.MaxSkyItems) {
                return;
            }

            var itemRef = smash.SkyItems[f.RNG->Next(0, smash.SkyItems.Length)];
            if (!f.TryFindAsset(itemRef, out CoinItemAsset item) || !item.Prefab.IsValid) {
                return;
            }

            // Somewhere above the stage, falling into view, over solid ground (not over lava, poison or the void)
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            if (!TryFindSkyItemSpot(f, stage, out FPVector2 spot)) {
                f.Global->SmashItemTimer = f.UpdateRate; // no safe spot right now: try again in a second
                return;
            }

            EntityRef itemEntity = f.Create(item.Prefab);
            if (f.Unsafe.TryGetPointer(itemEntity, out Transform2D* itemTransform)) {
                itemTransform->Position = spot;
            }
            if (f.Unsafe.TryGetPointer(itemEntity, out CoinItem* coinItem)) {
                coinItem->Initialize(f, itemEntity, 1, PowerupSpawnReason.Other);
            }
        }

        /// <summary>
        /// A random spot above the stage with solid ground below it and no lava / poison between the item and the
        /// ground. Tries a few random positions; false if none is safe.
        /// </summary>
        public static bool TryFindSkyItemSpot(Frame f, VersusStageData stage, out FPVector2 spot) {
            FP minX = stage.StageWorldMin.X + 1, maxX = stage.StageWorldMax.X - 1;
            FP y = FPMath.Max(stage.StageWorldMax.Y, stage.CameraMaxPosition.Y) + 1;
            FP fallDistance = y - stage.StageWorldMin.Y + 1;

            for (int attempt = 0; attempt < 10; attempt++) {
                FP x = maxX > minX ? f.RNG->Next(minX, maxX) : (minX + maxX) / 2;
                spot = new FPVector2(x, y);

                // Solid ground somewhere below?
                if (!PhysicsObjectSystem.Raycast(f, stage, spot, FPVector2.Down, fallDistance, out PhysicsContact ground)) {
                    continue; // nothing below: it would fall off the stage
                }
                FP groundY = ground.Position.Y;

                // Lava or poison between the item and the ground?
                bool dangerous = false;
                foreach ((var liquidEntity, var liquid) in f.Unsafe.GetComponentBlockIterator<Liquid>()) {
                    if (liquid->LiquidType == LiquidType.Water
                        || !f.Unsafe.TryGetPointer(liquidEntity, out Transform2D* liquidTransform)) {
                        continue;
                    }
                    // Liquid area: centered on its position, bottom at its position (WidthTiles x HeightTiles)...
                    FP halfWidth = liquid->WidthTiles * FP._0_25;
                    FP bottom = liquidTransform->Position.Y;
                    FP top = liquid->GetSurfaceHeight(liquidTransform) + FP._0_10;
                    FP centerX = liquidTransform->Position.X;
                    // ...or its physics box, if it is a simple box (compound shapes are skipped: their Box
                    // fields don't hold the real size, which made every spot look dangerous on lava maps)
                    if (f.Unsafe.TryGetPointer(liquidEntity, out PhysicsCollider2D* liquidCollider)
                        && liquidCollider->Shape.Type == Shape2DType.Box
                        && liquidCollider->Shape.Box.Extents.X > 0
                        && liquidCollider->Shape.Box.Extents.X <= halfWidth + 2) {
                        FPVector2 center = liquidTransform->Position + liquidCollider->Shape.Centroid;
                        FPVector2 extents = liquidCollider->Shape.Box.Extents;
                        if (FPMath.Abs(x - center.X) <= extents.X + FP._0_50
                            && center.Y + extents.Y >= groundY - FP._0_50 && center.Y - extents.Y <= y) {
                            dangerous = true;
                            break;
                        }
                    }
                    if (FPMath.Abs(x - centerX) <= halfWidth + FP._0_50 && top >= groundY - FP._0_50 && bottom <= y) {
                        dangerous = true;
                        break;
                    }
                }
                if (!dangerous) {
                    return true;
                }
            }

            spot = default;
            return false;
        }

        /// <summary>
        /// Smash Bros, per player and per frame: % reset, blast zones, short hitstun, double jump.
        /// </summary>
        private static void UpdateSmash(Frame f, SmashBrosGamemode smash, EntityRef entity, MarioPlayer* mario) {
            if (mario->IsDead || mario->IsRespawning) {
                if (!mario->SmashWasRespawning && mario->IsDead) {
                    // Died another way than a blast zone (lava, poison... on looping maps there are no side blast
                    // zones): same KO effect where they died, KO credit
                    smash.HandleKO(f, entity, mario, f.Unsafe.GetPointer<Transform2D>(entity)->Position, 4);
                    if (SmashBrosGamemode.IsTimeMode(f)) {
                        GameLogicSystem.CheckForGameEnd(f); // sudden death: this KO may decide the game
                    }
                }
                // New life: back to 0% (300% in sudden death), full shield
                smash.ResetPlayer(f, mario);
                mario->SmashWasRespawning = true;
                mario->SmashSpawnProtectFrames = 0;
                return;
            }

            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            var transform = f.Unsafe.GetPointer<Transform2D>(entity);
            var physics = f.Unsafe.GetPointer<PhysicsObject>(entity);
            FPVector2 pos = transform->Position;

            // Blast zones: launched (or fell) too far = lose a life
            bool outLeft = !stage.IsWrappingLevel && pos.X < stage.StageWorldMin.X - smash.BlastZoneSide;
            bool outRight = !stage.IsWrappingLevel && pos.X > stage.StageWorldMax.X + smash.BlastZoneSide;
            bool outTop = !stage.IsVerticalWrappingLevel && pos.Y > stage.StageWorldMax.Y + smash.BlastZoneTop;
            bool outBottom = !stage.IsVerticalWrappingLevel && pos.Y < stage.StageWorldMin.Y - smash.BlastZoneBottom;
            if (outLeft || outRight || outTop || outBottom) {
                f.Events.MorePowerupUsed(entity, PowerupState.BobombPower, pos); // KO "boom"
                // KO effect + credit first (Death() may end the game right away)
                smash.HandleKO(f, entity, mario, pos, (byte) (outLeft ? 0 : outRight ? 1 : outTop ? 2 : 3));
                mario->Death(f, entity, false, true, entity);
                return;
            }

            // Respawn protection (2 s): nothing can hit the player, who blinks. Attacking ends it.
            if (mario->SmashWasRespawning) {
                mario->SmashWasRespawning = false;
                mario->SmashSpawnProtectFrames = (ushort) System.Math.Clamp(smash.RespawnProtectionFrames, 0, ushort.MaxValue);
            }
            if (mario->SmashSpawnProtectFrames > 0) {
                bool attacking = f.Unsafe.TryGetPointer(entity, out BatSwinger* swinger) && (swinger->SwingFrames > 0 || swinger->Charging);
                if (attacking) {
                    mario->SmashSpawnProtectFrames = 0;
                    mario->DamageInvincibilityFrames = 0;
                } else {
                    mario->SmashSpawnProtectFrames--;
                    // Keeps the normal invincibility blinking going
                    mario->DamageInvincibilityFrames = (byte) System.Math.Max(mario->DamageInvincibilityFrames, System.Math.Min((int) mario->SmashSpawnProtectFrames, 255));
                }
            }

            // Hit pause: frozen in place, then launched with the stored velocity
            if (mario->SmashHitlagFrames > 0) {
                mario->SmashHitlagFrames--;
                physics->Velocity = mario->SmashHitlagFrames == 0 ? mario->SmashHitlagVelocity : FPVector2.Zero;
                if (mario->SmashHitlagFrames > 0) {
                    return;
                }
            }

            // Air dodge / roll in progress: intangible, fixed movement, no other action
            if (mario->SmashDodgeCooldown > 0) {
                mario->SmashDodgeCooldown--;
            }
            if (mario->SmashTapFrames > 0) {
                mario->SmashTapFrames--;
            }
            if (mario->SmashDodgeFrames > 0) {
                UpdateDodge(f, smash, mario, physics);
                return;
            }

            // Short hitstun: after it, a launched player can act again, in the air (to recover) or on the ground
            // (no slow "get up" and no long invincibility like in the normal game, so combos are possible).
            if (mario->IsInKnockback && !physics->IsUnderwater) {
                int hitstun = smash.HitstunBaseFrames + FPMath.RoundToInt(mario->SmashDamage * smash.HitstunFramesPer100Percent / 100);
                if (mario->KnockbackGetupFrames > 0 || f.Number - mario->KnockbackTick >= System.Math.Min(hitstun, smash.MaxHitstunFrames) + mario->SmashHitlagTotal) {
                    mario->ResetKnockback(f, entity);
                    mario->DamageInvincibilityFrames = 0;
                    mario->SmashHitlagTotal = 0;
                }
            }

            // Shield (crouch on the ground)
            if (mario->ShieldBreakFrames > 0) {
                // Broken shield: stunned (inputs are ignored, see MarioPlayerSystem)
                mario->IsShielding = false;
                if (physics->IsTouchingGround) {
                    physics->Velocity.X = 0;
                }
                if (--mario->ShieldBreakFrames == 0) {
                    mario->ShieldHealth = FPMath.Min(smash.ShieldHealthAfterBreak, smash.ShieldMaxHealth);
                }
            } else {
                bool wasShielding = mario->IsShielding;
                mario->IsShielding = smash.IsShieldEnabled(f) && mario->IsCrouching && physics->IsTouchingGround && !physics->IsUnderwater
                    && !mario->IsInKnockback && !f.Exists(mario->HeldEntity) && mario->ShieldHealth > 0
                    && mario->CurrentPowerupState != PowerupState.MegaMushroom;

                // Parry windows: first frames of the shield, and a few frames after lowering it
                if (mario->IsShielding) {
                    if (!wasShielding) {
                        mario->SmashShieldFrames = 0;
                    } else if (mario->SmashShieldFrames < byte.MaxValue) {
                        mario->SmashShieldFrames++;
                    }
                    mario->SmashShieldReleaseFrames = 0;
                } else if (wasShielding && mario->SmashShieldFrames != byte.MaxValue) {
                    mario->SmashShieldReleaseFrames = smash.ParryReleaseFrames;
                } else if (mario->SmashShieldReleaseFrames > 0) {
                    mario->SmashShieldReleaseFrames--;
                }

                // Roll: shield + left / right
                if (mario->IsShielding && wasShielding && smash.Roll && mario->SmashDodgeCooldown == 0 && mario->PlayerRef.IsValid) {
                    Input rollInput = *f.GetPlayerInput(mario->PlayerRef);
                    int rollDir = rollInput.Right.WasPressed && !rollInput.Left.IsDown ? 1 : rollInput.Left.WasPressed && !rollInput.Right.IsDown ? -1 : 0;
                    if (rollDir != 0) {
                        mario->IsShielding = false;
                        mario->SmashShieldReleaseFrames = 0;
                        StartDodge(f, smash, entity, mario, physics, true, rollDir);
                        return;
                    }
                }

                if (mario->IsShielding) {
                    mario->ShieldHealth -= smash.ShieldDrainPerSecond * f.DeltaTime;
                    if (mario->ShieldHealth <= 0) {
                        smash.BreakShield(f, entity, mario);
                    }
                } else {
                    mario->ShieldHealth = FPMath.Min(mario->ShieldHealth + smash.ShieldRegenPerSecond * f.DeltaTime, smash.ShieldMaxHealth);
                }
            }

            // Ledge grab (hanging on the edge of a block): handled first, it uses the jump button
            if (mario->SmashLedgeCooldown > 0) {
                mario->SmashLedgeCooldown--;
            }
            if (mario->SmashLedgeSide != 0) {
                UpdateLedgeHang(f, smash, entity, mario, transform, physics);
                return;
            }

            // Air dodge: double tap left / right in the air
            if (physics->IsTouchingGround || mario->IsWallsliding || physics->IsUnderwater) {
                mario->UsedAirDodge = false;
                mario->SmashTapFrames = 0;
            } else if (smash.AirDodge && mario->PlayerRef.IsValid) {
                Input tapInput = *f.GetPlayerInput(mario->PlayerRef);
                int tapDir = tapInput.Right.WasPressed ? 1 : tapInput.Left.WasPressed ? -1 : 0;
                if (tapDir != 0) {
                    if (mario->SmashTapFrames > 0 && mario->SmashTapDirection == tapDir && !mario->UsedAirDodge && mario->SmashDodgeCooldown == 0
                        && !mario->IsInKnockback && mario->ShieldBreakFrames == 0 && !mario->IsGroundpounding && !mario->IsDrilling
                        && !f.Exists(mario->CurrentPipe) && !f.Exists(mario->HeldEntity) && mario->CurrentPowerupState != PowerupState.MegaMushroom
                        && !f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {
                        mario->UsedAirDodge = true;
                        mario->SmashTapFrames = 0;
                        StartDodge(f, smash, entity, mario, physics, false, tapDir);
                        return;
                    }
                    mario->SmashTapDirection = (sbyte) tapDir;
                    mario->SmashTapFrames = smash.DoubleTapFrames;
                }
            }

            // Double jump, then recovery jump
            if (physics->IsTouchingGround || mario->IsWallsliding || physics->IsUnderwater) {
                mario->UsedAirJump = false;
                mario->UsedRecoveryJump = false;
            } else if (smash.IsDoubleJumpEnabled(f) && mario->PlayerRef.IsValid && mario->ShieldBreakFrames == 0
                && (!mario->UsedAirJump || (smash.RecoveryJump && !mario->UsedRecoveryJump))) {
                Input input = *f.GetPlayerInput(mario->PlayerRef);
                // The normal jump code (MarioPlayerSystem, earlier this frame) leaves JumpBufferFrames > 0 when the
                // press couldn't make a normal jump (in the air, no coyote time).
                if (input.Jump.WasPressed && mario->JumpBufferFrames > 0
                    && !mario->IsInKnockback && !mario->IsGroundpounding && !mario->IsDrilling && !mario->IsPropellerFlying
                    && mario->WalljumpFrames == 0 && !f.Exists(mario->CurrentPipe) && !f.Exists(mario->HeldEntity)
                    && mario->MegaMushroomStartFrames == 0 && !f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {

                    var physicsInfo = f.FindAsset(mario->PhysicsAsset);
                    mario->JumpBufferFrames = 0;
                    mario->IsSpinnerFlying = false;
                    if (!mario->UsedAirJump) {
                        physics->Velocity.Y = physicsInfo.JumpVelocity * smash.DoubleJumpVelocityMultiplier;
                        mario->UsedAirJump = true;
                        mario->JumpState = JumpState.DoubleJump;
                        f.Events.MarioPlayerJumped(entity, mario->CurrentPowerupState, JumpState.DoubleJump, false, false);
                    } else {
                        // Recovery jump: a big jump up (flip), a little toward the held direction
                        int dir = input.Right.IsDown == input.Left.IsDown ? 0 : input.Right.IsDown ? 1 : -1;
                        physics->Velocity.Y = physicsInfo.JumpVelocity * smash.RecoveryJumpVelocityMultiplier;
                        if (dir != 0) {
                            physics->Velocity.X = smash.RecoveryJumpSpeedX * dir;
                            mario->FacingRight = dir > 0;
                        }
                        mario->UsedRecoveryJump = true;
                        mario->JumpState = JumpState.TripleJump;
                        f.Events.MarioPlayerJumped(entity, mario->CurrentPowerupState, JumpState.TripleJump, false, false);
                        f.Events.SmashRecoveryJump(entity);
                    }
                }
            }

            // Grab a ledge while falling next to one
            if (smash.LedgeGrab) {
                TryGrabLedge(f, smash, stage, entity, mario, transform, physics);
            }
        }

        /// <summary>
        /// Smash Bros ledge grab: falling (or slowly rising) in the air next to the top corner of a block grabs it.
        /// The player hangs there (hands at the top of the block).
        /// </summary>
        private static void TryGrabLedge(Frame f, SmashBrosGamemode smash, VersusStageData stage, EntityRef entity, MarioPlayer* mario,
            Transform2D* transform, PhysicsObject* physics) {

            if (mario->SmashLedgeCooldown > 0 || physics->IsTouchingGround || physics->IsUnderwater || physics->Velocity.Y > 1
                || mario->IsInKnockback || mario->IsGroundpounding || mario->IsDrilling || mario->IsPropellerFlying
                || mario->ShieldBreakFrames > 0 || f.Exists(mario->CurrentPipe) || f.Exists(mario->HeldEntity)
                || mario->CurrentPowerupState == PowerupState.MegaMushroom || mario->MegaMushroomStartFrames > 0
                || !mario->PlayerRef.IsValid || f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f)) {
                return;
            }

            Input input = *f.GetPlayerInput(mario->PlayerRef);
            if (input.Down.IsDown) {
                return; // holding down = let me fall
            }

            Shape2D shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;
            FPVector2 center = transform->Position + shape.Centroid;
            FP halfWidth = shape.Box.Extents.X;
            FP top = center.Y + shape.Box.Extents.Y;

            // Facing side first, then the other one; never the side the player is holding away from
            int facing = mario->FacingRight ? 1 : -1;
            for (int i = 0; i < 2; i++) {
                int side = i == 0 ? facing : -facing;
                if ((side > 0 && input.Left.IsDown && !input.Right.IsDown) || (side < 0 && input.Right.IsDown && !input.Left.IsDown)) {
                    continue;
                }

                // 1. A wall within arm's reach, at the middle of the body
                if (!PhysicsObjectSystem.Raycast(f, stage, center, new FPVector2(side, 0), halfWidth + smash.LedgeReach, out PhysicsContact wall)) {
                    continue;
                }
                FP wallX = wall.Position.X;

                // 2. The top of that wall (from above, just inside it), near the hands
                FPVector2 probe = new(wallX + side * FP._0_10, top + smash.LedgeReach + FP._0_25);
                if (!PhysicsObjectSystem.Raycast(f, stage, probe, FPVector2.Down, smash.LedgeReach * 2 + FP._0_50, out PhysicsContact ledgeTop)
                    || ledgeTop.Position.Y >= probe.Y - FP._0_05) {
                    continue; // no top found, or the wall goes on higher up (not a ledge)
                }
                FP ledgeY = ledgeTop.Position.Y;
                if (ledgeY <= center.Y || ledgeY > top + smash.LedgeReach) {
                    continue;
                }

                // 3. Room to stand on top (so climbing works)
                FPVector2 standPosition = new(wallX + side * (halfWidth + FP._0_05) - shape.Centroid.X, ledgeY + FP._0_01);
                if (PhysicsObjectSystem.BoxInGround(f, standPosition, shape, false, stage, entity)) {
                    continue;
                }

                // Hang: side against the wall, hands at the top
                FP hangX = wallX - side * (halfWidth + FP._0_01) - shape.Centroid.X;
                FP hangY = ledgeY - FP._0_05 - (shape.Centroid.Y + shape.Box.Extents.Y);
                mario->SmashLedgeSide = (byte) (side > 0 ? 1 : 2);
                mario->SmashLedgeFrames = 0;
                mario->SmashLedgePosition = new FPVector2(hangX, hangY);
                mario->FacingRight = side > 0;
                mario->UsedAirJump = false;      // grabbing gives the jumps back
                mario->UsedRecoveryJump = false;
                mario->IsSpinnerFlying = false;
                mario->JumpState = JumpState.None;
                transform->Position = mario->SmashLedgePosition;
                physics->Velocity = FPVector2.Zero;
                mario->WallslideRight = side > 0; // "holding the wall" pose
                mario->WallslideLeft = side < 0;
                f.Events.SmashLedgeGrab(entity, false);
                return;
            }
        }

        /// <summary>
        /// Hanging on a ledge: up / toward the ledge = climb onto the block, jump = jump up from the ledge,
        /// down / away = let go (also after a while or when hit).
        /// </summary>
        private static void UpdateLedgeHang(Frame f, SmashBrosGamemode smash, EntityRef entity, MarioPlayer* mario,
            Transform2D* transform, PhysicsObject* physics) {

            int side = mario->SmashLedgeSide == 1 ? 1 : -1;
            Input input = mario->PlayerRef.IsValid ? *f.GetPlayerInput(mario->PlayerRef) : default;
            bool away = side > 0 ? input.Left.WasPressed : input.Right.WasPressed;

            if (mario->IsInKnockback || mario->ShieldBreakFrames > 0 || f.Exists(mario->CurrentPipe) || physics->IsTouchingGround
                || f.Unsafe.GetPointer<Freezable>(entity)->IsFrozen(f) || mario->CurrentPowerupState == PowerupState.MegaMushroom
                || input.Down.WasPressed || away || ++mario->SmashLedgeFrames > smash.MaxLedgeHangFrames) {
                // Let go
                ReleaseLedge(smash, mario);
                return;
            }

            // Short delay after grabbing, so the button that was held while falling doesn't climb right away
            bool canAct = mario->SmashLedgeFrames > 4;
            bool towardLedge = side > 0 ? input.Right.WasPressed : input.Left.WasPressed;
            var physicsInfo = f.FindAsset(mario->PhysicsAsset);
            Shape2D shape = f.Unsafe.GetPointer<PhysicsCollider2D>(entity)->Shape;

            if (canAct && (input.Up.WasPressed || towardLedge)) {
                // Climb: straight onto the block, with a little hop
                FP ledgeY = mario->SmashLedgePosition.Y + shape.Centroid.Y + shape.Box.Extents.Y + FP._0_05;
                FPVector2 stand = new(mario->SmashLedgePosition.X + side * (shape.Box.Extents.X * 2 + FP._0_10), ledgeY + FP._0_01);
                if (!PhysicsObjectSystem.BoxInGround(f, stand, shape, false, f.FindAsset<VersusStageData>(f.Map.UserAsset), entity)) {
                    transform->Teleport(f, stand);
                    physics->Velocity = new FPVector2(side * FP._1_50, 2);
                    ReleaseLedge(smash, mario);
                    mario->FacingRight = side > 0;
                    f.Events.SmashLedgeGrab(entity, true);
                    return;
                }
                // No room: jump instead
            }
            if (canAct && (input.Jump.WasPressed || input.Up.WasPressed || towardLedge)) {
                // Jump up from the ledge
                physics->Velocity = new FPVector2(side * FP._1_50, physicsInfo.JumpVelocity * smash.LedgeJumpVelocityMultiplier);
                ReleaseLedge(smash, mario);
                mario->FacingRight = side > 0;
                mario->JumpState = JumpState.SingleJump;
                f.Events.MarioPlayerJumped(entity, mario->CurrentPowerupState, JumpState.SingleJump, false, false);
                return;
            }

            // Keep hanging, "holding the wall" pose
            transform->Position = mario->SmashLedgePosition;
            physics->Velocity = FPVector2.Zero;
            mario->FacingRight = side > 0;
            mario->WalljumpFrames = 0;
            mario->JumpBufferFrames = 0;
            mario->WallslideRight = side > 0;
            mario->WallslideLeft = side < 0;
        }

        /// <summary>
        /// Starts an air dodge (dash sideways, gravity off) or a roll on the ground. Intangible during it
        /// (MarioPlayer.DoKnockback and AddDamage ignore the player).
        /// </summary>
        private static void StartDodge(Frame f, SmashBrosGamemode smash, EntityRef entity, MarioPlayer* mario, PhysicsObject* physics, bool roll, int dir) {
            byte frames = roll ? smash.RollFrames : smash.AirDodgeFrames;
            if (frames == 0) {
                return;
            }
            mario->SmashDodgeFrames = frames;
            mario->SmashDodgeIsRoll = roll;
            mario->SmashDodgeDirection = (sbyte) dir;
            mario->IsSpinnerFlying = false;
            if (f.Unsafe.TryGetPointer(entity, out BatSwinger* bat)) {
                bat->Charging = false;
                bat->ChargeFrames = 0;
            }
            physics->Velocity = new FPVector2(dir * (roll ? smash.RollSpeed : smash.AirDodgeSpeed), roll ? physics->Velocity.Y : 0);
            f.Events.SmashDodge(entity, roll, (sbyte) dir);
        }

        private static void UpdateDodge(Frame f, SmashBrosGamemode smash, MarioPlayer* mario, PhysicsObject* physics) {
            bool roll = mario->SmashDodgeIsRoll;
            int total = roll ? smash.RollFrames : smash.AirDodgeFrames;
            // Full speed for the first half, then slows down
            FP t = total > 0 ? (FP) mario->SmashDodgeFrames / total : 0;
            FP speed = (roll ? smash.RollSpeed : smash.AirDodgeSpeed) * FPMath.Clamp01(t * 2);
            physics->Velocity.X = speed * mario->SmashDodgeDirection;
            if (!roll) {
                physics->Velocity.Y = 0; // floats during the air dodge
            }
            mario->IsShielding = false;

            if (--mario->SmashDodgeFrames == 0) {
                mario->SmashDodgeCooldown = smash.DodgeCooldownFrames;
            }
        }

        private static void ReleaseLedge(SmashBrosGamemode smash, MarioPlayer* mario) {
            mario->SmashLedgeSide = 0;
            mario->SmashLedgeCooldown = (byte) System.Math.Clamp(smash.LedgeRegrabCooldownFrames, 0, 255);
            mario->JumpBufferFrames = 0;
            mario->WalljumpFrames = 0;
            mario->WallslideLeft = mario->WallslideRight = false;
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

            // Input buffer: a press during the cooldown / another swing is remembered for a few frames
            if (bat->SwingBuffer > 0) {
                bat->SwingBuffer--;
            }
            if (settings.SwingBufferFrames > 0 && mario->PlayerRef.IsValid && (bat->SwingFrames > 0 || bat->CooldownFrames > 0)) {
                Input input = *f.GetPlayerInput(mario->PlayerRef);
                if (input.PowerupAction.WasPressed || input.FireballPowerupAction.WasPressed) {
                    bat->SwingBuffer = settings.SwingBufferFrames;
                }
            }

            if (bat->SwingFrames > 0) {
                UpdateSwing(f, settings, entity, mario, bat);
            } else if (canStartSwing) {
                TryStartSwing(f, settings, entity, mario, bat);
            } else if (bat->Charging) {
                // Started shielding / got stunned while charging: the charge is lost
                bat->Charging = false;
                bat->ChargeFrames = 0;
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
            if (!mario->PlayerRef.IsValid) {
                return;
            }
            Input input = *f.GetPlayerInput(mario->PlayerRef);

            // Smash Bros charged swing: the press starts charging, the release (or a full charge) swings.
            if (bat->Charging) {
                if (!CanAct(f, entity, mario)) {
                    bat->Charging = false;
                    bat->ChargeFrames = 0;
                    return;
                }
                SmashBrosGamemode smash = settings.Smash;
                bool held = input.PowerupAction.IsDown || input.FireballPowerupAction.IsDown;
                if (held && smash != null && bat->ChargeFrames < smash.MaxChargeFrames) {
                    bat->ChargeFrames++;
                    return;
                }
                FP power = FP._1;
                if (smash != null && bat->ChargeFrames >= smash.MinChargeFrames && smash.MaxChargeFrames > smash.MinChargeFrames) {
                    FP charge = (FP) (bat->ChargeFrames - smash.MinChargeFrames) / (smash.MaxChargeFrames - smash.MinChargeFrames);
                    power = 1 + FPMath.Clamp01(charge) * (smash.MaxChargePower - 1);
                }
                bat->Charging = false;
                bat->ChargeFrames = 0;
                StartSwing(f, settings, entity, mario, bat, power);
                return;
            }

            if (bat->CooldownFrames > 0 || !CanAct(f, entity, mario)) {
                return;
            }
            if (!input.PowerupAction.WasPressed && !input.FireballPowerupAction.WasPressed && bat->SwingBuffer == 0) {
                return;
            }
            bat->SwingBuffer = 0;

            if (settings.Smash != null && settings.Smash.IsChargedSwingEnabled(f)) {
                bat->Charging = true;
                bat->ChargeFrames = 0;
                return;
            }
            StartSwing(f, settings, entity, mario, bat, FP._1);
        }

        private static void StartSwing(Frame f, in BatSettings settings, EntityRef entity, MarioPlayer* mario, BatSwinger* bat, FP power) {
            bat->SwingFrames = 1;
            bat->SwingDuration = settings.SwingDurationFrames;
            bat->HitCount = 0;
            bat->SwingPower = power;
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
                if (bat->SwingFrames == 0) {
                    return; // parried (Smash Bros): the swing was cancelled
                }
            }

            if (++bat->SwingFrames > settings.SwingDurationFrames) {
                bat->SwingFrames = 0;
                bat->CooldownFrames = settings.BallHitCooldownFrames > 0 && SwingHitABall(f, bat)
                    ? settings.BallHitCooldownFrames // hit the ball: ready again almost right away (quick returns)
                    : settings.SwingCooldownFrames;
            }
        }

        private static bool SwingHitABall(Frame f, BatSwinger* bat) {
            for (int i = 0; i < bat->HitCount && i < bat->Hits.Length; i++) {
                if (f.Has<TripleTBall>(bat->Hits[i])) {
                    return true;
                }
            }
            return false;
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
                if (settings.NoPlayerHits) {
                    break; // lethal ball: only the ball can hurt
                }
                if (otherEntity == entity
                    || other->IsDead
                    || other->IsRespawning
                    || AlreadyHit(bat, otherEntity)) {
                    continue;
                }

                int starsToDrop = settings.StarsToDrop;
                bool teammate = false;
                if (settings.UseTeamAttackRule) {
                    if (!other->CheckTeamAttack(f, entity, out bool dropStars)) {
                        continue;
                    }
                    if (!dropStars) {
                        starsToDrop = 0;
                        teammate = true; // "Team attack: knockback only": pushed, no %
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

                if (settings.Smash != null && (other->SmashDodgeFrames > 0 || other->SmashSpawnProtectFrames > 0)) {
                    continue; // intangible (dodging, just respawned): the swing goes through, can still hit later
                }

                if (bat->HitCount < bat->Hits.Length) {
                    bat->Hits[bat->HitCount++] = otherEntity;
                }

                // Smash Bros parry: perfect shield timing, the batter is frozen
                if (settings.Smash != null && SmashBrosGamemode.TryParry(f, otherEntity, other, entity)) {
                    break; // this swing is over
                }

                // Charged swing (Smash Bros): x1 to x1.8
                FP power = bat->SwingPower > 0 ? bat->SwingPower : FP._1;
                bool fromRight = direction < 0;

                // Smash Bros shield: the hit is blocked, the shield wears down (and may break)
                if (settings.Smash != null && other->IsShielding) {
                    other->ShieldHealth -= settings.Smash.BatDamagePercent * power * settings.Smash.ShieldHitDamageMultiplier;
                    if (other->ShieldHealth <= 0) {
                        settings.Smash.BreakShield(f, otherEntity, other);
                    } else {
                        f.Unsafe.GetPointer<PhysicsObject>(otherEntity)->Velocity.X = settings.Smash.ShieldPushback * direction;
                        f.Events.PlayBumpSound(otherEntity);
                    }
                    continue;
                }

                // Hit! Launched away from the batter, like a Bob-omb blast.
                if (other->DoKnockback(f, otherEntity, fromRight, starsToDrop, KnockbackStrength.Groundpound, entity,
                        bypassDamageInvincibility: settings.IgnoreInvincibility, ignoreInvincibleStates: settings.IgnoreInvincibility,
                        ignoreKnockbackImmunity: settings.IgnoreKnockbackImmunity)) {

                    // Smash Bros: the hit adds %, and the launch grows with the victim's %.
                    FP launch = FP._1;
                    if (settings.Smash != null) {
                        if (!teammate) {
                            settings.Smash.AddDamage(f, other, settings.Smash.BatDamagePercent * power, entity);
                        }
                        launch = settings.Smash.LaunchMultiplier(other->SmashDamage, settings.Smash.KnockbackGrowth) * power;
                    }

                    if (settings.LaunchSpeedX != 0 || settings.LaunchSpeedY != 0) {
                        f.Unsafe.GetPointer<PhysicsObject>(otherEntity)->Velocity = new FPVector2(
                            settings.LaunchSpeedX * direction * launch,
                            settings.LaunchSpeedY * launch);
                    }
                    if (settings.Smash != null) {
                        settings.Smash.StartHitlag(f, otherEntity, other, entity, launch);
                    }
                    f.Events.PlayKnockbackEffect(otherEntity, entity, KnockbackStrength.Groundpound, target, true);
                }
            }

            DoEnemyHits(f, entity, bat, boxCenter, halfRange, halfHeight);
            DoBallHits(f, entity, mario, bat, boxCenter, halfRange, halfHeight);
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
            // Smash Bros: other attacks (enemies, explosions...) add % instead
            if (SmashBrosGamemode.TryGet(f, out SmashBrosGamemode smash) && f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)
                && mario->DamageInvincibilityFrames == 0 && mario->SmashDodgeFrames == 0) {
                if (mario->IsShielding) {
                    // Blocked by the shield
                    mario->ShieldHealth -= smash.OtherDamagePercent * smash.ShieldHitDamageMultiplier;
                    if (mario->ShieldHealth <= 0) {
                        smash.BreakShield(f, entity, mario);
                    }
                } else {
                    smash.AddDamage(f, mario, smash.OtherDamagePercent);
                }
                mario->DamageInvincibilityFrames = 30; // avoid adding % every frame while touching an enemy
            }
        }
    }
}
