using Photon.Deterministic;

namespace Quantum {
    /// <summary>
    /// "Hot Potato" (Patate chaude): one player carries a "virus" with a countdown above their head.
    /// Touching another player passes the virus on. When the countdown reaches 0, the carrier explodes
    /// and loses a life, and the virus jumps to a random player.
    /// Nobody takes damage otherwise (you can still fall off the map).
    /// Lives and win conditions behave like Knockout: the last player standing wins.
    /// </summary>
    public unsafe class HotPotatoGamemode : KnockoutGamemode {

        // Frames during which the virus can't be passed again after a transfer (no instant ping-pong).
        public ushort PassCooldownFrames = 60;
        // Frames between an explosion and the virus jumping to a new random player.
        public ushort NewCarrierDelayFrames = 120;
        // true = the countdown restarts from the full time every time the virus changes hands.
        public bool ResetTimerOnPass = false;
        // Extra distance (in units) counted as "touching".
        public FP TouchMargin = FP._0_05;
        // When the virus is passed with less than LowTimerThresholdSeconds left, the countdown goes back up to
        // LowTimerResetSeconds, so the new carrier always has a chance to pass it on.
        public int LowTimerThresholdSeconds = 5;
        public int LowTimerResetSeconds = 8;
        // Speed bonus of the virus carrier (1.2 = +20% max speed and acceleration).
        public FP CarrierSpeedMultiplier = FP._1 + FP._0_20;

        public static bool IsActive(Frame f) {
            return f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode) && gamemode is HotPotatoGamemode;
        }

        /// <summary>
        /// Speed multiplier for this player: CarrierSpeedMultiplier if they carry the virus in Hot Potato, else 1.
        /// </summary>
        public static FP GetSpeedMultiplier(Frame f, EntityRef entity) {
            if (entity == EntityRef.None || f.Global->HotPotatoCarrier != entity
                || !f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset gamemode)
                || gamemode is not HotPotatoGamemode hotPotato) {
                return FP._1;
            }
            return hotPotato.CarrierSpeedMultiplier;
        }

        public override void EnableGamemode(Frame f) {
            base.EnableGamemode(f);
            f.Global->HotPotatoCarrier = EntityRef.None;
            f.Global->HotPotatoPreviousCarrier = EntityRef.None;
            f.Global->HotPotatoFrames = 0;
            f.Global->HotPotatoMaxFrames = 0;
            f.Global->HotPotatoCooldown = 0;
            f.SystemEnable<HotPotatoSystem>();
        }

        public override void DisableGamemode(Frame f) {
            base.DisableGamemode(f);
            f.SystemDisable<HotPotatoSystem>();
            f.Global->HotPotatoCarrier = EntityRef.None;
        }
    }
}
