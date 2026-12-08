using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// Hot Potato rules (only enabled while the HotPotatoGamemode is active):
    /// - one player carries the virus; touching another (non-teammate) player passes it on;
    /// - when the countdown (room rule "Virus timer") reaches 0, the carrier explodes and loses a life;
    /// - the virus then jumps to a random player still in the game;
    /// - nobody takes damage otherwise.
    /// </summary>
    public unsafe class HotPotatoSystem : SystemMainThread, ISignalOnMarioPlayerTakeDamage {

        public override bool StartEnabled => false;

        public override void Update(Frame f) {
            if (f.Global->GameState != GameState.Playing
                || !f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset)
                || asset is not HotPotatoGamemode gamemode) {
                return;
            }

            var global = f.Global;
            if (global->HotPotatoCooldown > 0) {
                global->HotPotatoCooldown--;
            }

            // No carrier (start of the game, after an explosion, carrier fell or left): pick a random one.
            if (!CanCarry(f, global->HotPotatoCarrier, out _)) {
                if (f.Exists(global->HotPotatoCarrier)) {
                    // The carrier died some other way (fell off the map...) or left: the virus moves on.
                    global->HotPotatoCarrier = EntityRef.None;
                    global->HotPotatoCooldown = gamemode.NewCarrierDelayFrames;
                }
                if (global->HotPotatoCooldown == 0) {
                    GiveToRandomPlayer(f, gamemode);
                }
                return;
            }

            // Countdown
            if (--global->HotPotatoFrames <= 0) {
                Explode(f, gamemode);
                return;
            }

            // Passing the virus by touching someone
            if (global->HotPotatoCooldown == 0) {
                TryPass(f, gamemode);
            }
        }

        private static int MaxFrames(Frame f) {
            return Math.Max(1, f.Global->Rules.HotPotatoSeconds) * f.UpdateRate;
        }

        private static bool CanCarry(Frame f, EntityRef entity, out MarioPlayer* mario) {
            mario = null;
            return f.Unsafe.TryGetPointer(entity, out mario)
                && mario->IsValid(f)
                && !mario->IsDead
                && !mario->IsRespawning;
        }

        private static void SetCarrier(Frame f, HotPotatoGamemode gamemode, EntityRef from, EntityRef to, bool resetTimer) {
            var global = f.Global;
            global->HotPotatoPreviousCarrier = from;
            global->HotPotatoCarrier = to;
            if (resetTimer || global->HotPotatoFrames <= 0) {
                global->HotPotatoFrames = global->HotPotatoMaxFrames = MaxFrames(f);
            } else if (f.Exists(from) && global->HotPotatoFrames < gamemode.LowTimerThresholdSeconds * f.UpdateRate) {
                // Passed with little time left (< 5 s): the countdown goes back up to 8 s.
                int resetFrames = gamemode.LowTimerResetSeconds * f.UpdateRate;
                if (resetFrames > global->HotPotatoFrames) {
                    global->HotPotatoFrames = resetFrames;
                    global->HotPotatoMaxFrames = Math.Max(global->HotPotatoMaxFrames, resetFrames);
                }
            }
            global->HotPotatoCooldown = gamemode.PassCooldownFrames;
            f.Events.HotPotatoPassed(from, to);
        }

        private static void GiveToRandomPlayer(Frame f, HotPotatoGamemode gamemode) {
            Span<EntityRef> candidates = stackalloc EntityRef[Constants.MaxPlayers];
            int count = 0;
            foreach ((var entity, _) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (count < candidates.Length && CanCarry(f, entity, out _)) {
                    candidates[count++] = entity;
                }
            }
            if (count == 0) {
                return;
            }

            SetCarrier(f, gamemode, EntityRef.None, candidates[f.RNG->Next(0, count)], true);
        }

        private static void TryPass(Frame f, HotPotatoGamemode gamemode) {
            EntityRef carrierEntity = f.Global->HotPotatoCarrier;
            var carrier = f.Unsafe.GetPointer<MarioPlayer>(carrierEntity);
            var carrierTransform = f.Unsafe.GetPointer<Transform2D>(carrierEntity);
            var carrierShape = f.Unsafe.GetPointer<PhysicsCollider2D>(carrierEntity)->Shape;
            bool teams = f.Global->Rules.TeamsEnabled;
            byte? carrierTeam = carrier->GetTeam(f);

            foreach ((var otherEntity, var other) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                if (otherEntity == carrierEntity
                    || !CanCarry(f, otherEntity, out _)
                    || (teams && carrierTeam.HasValue && other->GetTeam(f) == carrierTeam)) {
                    continue;
                }

                var otherTransform = f.Unsafe.GetPointer<Transform2D>(otherEntity);
                var otherShape = f.Unsafe.GetPointer<PhysicsCollider2D>(otherEntity)->Shape;
                QuantumUtils.UnwrapWorldLocations(f, carrierTransform->Position + carrierShape.Centroid, otherTransform->Position + otherShape.Centroid,
                    out FPVector2 carrierCenter, out FPVector2 otherCenter);

                FPVector2 diff = otherCenter - carrierCenter;
                FP maxX = carrierShape.Box.Extents.X + otherShape.Box.Extents.X + gamemode.TouchMargin;
                FP maxY = carrierShape.Box.Extents.Y + otherShape.Box.Extents.Y + gamemode.TouchMargin;
                if (FPMath.Abs(diff.X) <= maxX && FPMath.Abs(diff.Y) <= maxY) {
                    SetCarrier(f, gamemode, carrierEntity, otherEntity, gamemode.ResetTimerOnPass);
                    return;
                }
            }
        }

        private static void Explode(Frame f, HotPotatoGamemode gamemode) {
            var global = f.Global;
            EntityRef carrierEntity = global->HotPotatoCarrier;
            EntityRef attacker = global->HotPotatoPreviousCarrier;

            global->HotPotatoCarrier = EntityRef.None;
            global->HotPotatoPreviousCarrier = EntityRef.None;
            global->HotPotatoFrames = 0;
            global->HotPotatoCooldown = gamemode.NewCarrierDelayFrames;

            f.Events.HotPotatoExploded(carrierEntity);
            if (f.Unsafe.TryGetPointer(carrierEntity, out MarioPlayer* mario)) {
                mario->Death(f, carrierEntity, true, false, f.Exists(attacker) ? attacker : EntityRef.None);
            }
        }

        public void OnMarioPlayerTakeDamage(Frame f, EntityRef entity, ref QBoolean keepDamage) {
            // Only the virus (or falling) can take a life.
            keepDamage = false;
        }
    }
}
