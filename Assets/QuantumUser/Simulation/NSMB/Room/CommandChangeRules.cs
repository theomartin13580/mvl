using Photon.Deterministic;
using System;

namespace Quantum {
    public class CommandChangeRules : DeterministicCommand, ILobbyCommand {

        public Rules EnabledChanges;

        public AssetRef<Map> Stage;
        public AssetRef<GamemodeAsset> Gamemode;
        public int StarsToWin;
        public int CoinsForPowerup;
        public int Lives;
        public int TimerMinutes;
        public bool TeamsEnabled;
        public bool CustomPowerupsEnabled;
        public bool DrawOnTimeUp;
        public int StarFountain;
        public int CoinDeathPenalty;
        public StageChooseMode ChooseMode;
        public int TeamAttack;
        public int BlockRefreshSeconds;
        public int BombKnockbackPercent;
        public int HotPotatoSeconds;
        public int BatKnockbackPercent;
        public bool FusePowerups;
        public bool StompRemovesPowerup;
        public bool UpgradePowerups;
        public int SmashDamagePercent;
        public int SmashItemSeconds;
        public int SmashDoubleJump;
        public int SmashShield;
        public int SmashChargedSwing;
        public int TripleTHitMode;

        public override void Serialize(BitStream stream) {
            // Flags are 32 bits, sent as two ushorts (low, high).
            if (stream.Writing) {
                stream.WriteUShort((ushort) ((uint) EnabledChanges & 0xFFFF));
                stream.WriteUShort((ushort) ((uint) EnabledChanges >> 16));
            } else {
                uint low = stream.ReadUShort();
                uint high = stream.ReadUShort();
                EnabledChanges = (Rules) (low | (high << 16));
            }

            stream.Serialize(ref Stage);
            stream.Serialize(ref Gamemode);
            stream.Serialize(ref StarsToWin);
            stream.Serialize(ref CoinsForPowerup);
            stream.Serialize(ref Lives);
            stream.Serialize(ref TimerMinutes);
            stream.Serialize(ref TeamsEnabled);
            stream.Serialize(ref CustomPowerupsEnabled);
            stream.Serialize(ref DrawOnTimeUp);
            stream.Serialize(ref StarFountain);
            stream.Serialize(ref CoinDeathPenalty);

            if (stream.Writing) {
                stream.WriteByte((byte) ChooseMode);
            } else {
                ChooseMode = (StageChooseMode) stream.ReadByte();
            }

            stream.Serialize(ref TeamAttack);
            stream.Serialize(ref BlockRefreshSeconds);
            stream.Serialize(ref BombKnockbackPercent);
            stream.Serialize(ref HotPotatoSeconds);
            stream.Serialize(ref BatKnockbackPercent);
            stream.Serialize(ref FusePowerups);
            stream.Serialize(ref StompRemovesPowerup);
            stream.Serialize(ref UpgradePowerups);
            stream.Serialize(ref SmashDamagePercent);
            stream.Serialize(ref SmashItemSeconds);
            stream.Serialize(ref SmashDoubleJump);
            stream.Serialize(ref SmashShield);
            stream.Serialize(ref SmashChargedSwing);
            stream.Serialize(ref TripleTHitMode);
        }

        public unsafe void Execute(Frame f, PlayerRef sender, PlayerData* playerData) {
            if (f.Global->GameState != GameState.PreGameRoom
                || !playerData->IsRoomHost(f)) {
                // Only the host can change rules.
                return;
            }

            Rules rulesChanges = EnabledChanges;
            var rules = f.Global->Rules;
            bool gamemodeChanged = false;
            bool levelChanged = false;

            if (rulesChanges.HasFlag(Rules.Gamemode)) {
                gamemodeChanged = rules.Gamemode != Gamemode;

                GameRules newRules = default;
                f.FindAsset(Gamemode).DefaultRules.Materialize(f, ref newRules);
                newRules.Stage = rules.Stage;
                newRules.ChooseMode = rules.ChooseMode;
                newRules.RandomDisabledStages = rules.RandomDisabledStages;
                // keep the item checkboxes (allowed items) when changing gamemode
                newRules.CoinItemCustomSpawnWeights = rules.CoinItemCustomSpawnWeights;

                rules = newRules;
            }
            if (rulesChanges.HasFlag(Rules.Stage)) {
                levelChanged = rules.Stage != Stage;
                rules.Stage = Stage;
            }
            if (rulesChanges.HasFlag(Rules.StarsToWin)) {
                rules.StarsToWin = StarsToWin;
            }
            if (rulesChanges.HasFlag(Rules.CoinsForPowerup)) {
                rules.CoinsForPowerup = CoinsForPowerup;
            }
            if (rulesChanges.HasFlag(Rules.Lives)) {
                rules.Lives = Lives;
            }
            if (rulesChanges.HasFlag(Rules.TimerMinutes)) {
                rules.TimerMinutes = TimerMinutes;
            }
            if (rulesChanges.HasFlag(Rules.TeamsEnabled)) {
                rules.TeamsEnabled = TeamsEnabled;
            }
            if (rulesChanges.HasFlag(Rules.CustomPowerupsEnabled)) {
                rules.CustomPowerupsEnabled = CustomPowerupsEnabled;
            }
            if (rulesChanges.HasFlag(Rules.DrawOnTimeUp)) {
                rules.DrawOnTimeUp = DrawOnTimeUp;
            }
            if (rulesChanges.HasFlag(Rules.StarFountain)) {
                rules.StarFountain = StarFountain;
            }
            if (rulesChanges.HasFlag(Rules.CoinDeathPenalty)) {
                rules.CoinDeathPenalty = CoinDeathPenalty;
            }
            if (rulesChanges.HasFlag(Rules.StageChooseMode)) {
                rules.ChooseMode = ChooseMode;
            }
            if (rulesChanges.HasFlag(Rules.TeamAttack)) {
                rules.TeamAttack = (TeamAttackOptions) TeamAttack;
            }
            if (rulesChanges.HasFlag(Rules.BlockRefreshSeconds)) {
                rules.BlockRefreshSeconds = Math.Max(0, BlockRefreshSeconds);
            }
            if (rulesChanges.HasFlag(Rules.BombKnockbackPercent)) {
                rules.BombKnockbackPercent = Math.Max(0, Math.Min(BombKnockbackPercent, 500));
            }
            if (rulesChanges.HasFlag(Rules.HotPotatoSeconds)) {
                rules.HotPotatoSeconds = Math.Max(5, Math.Min(HotPotatoSeconds, 600));
            }
            if (rulesChanges.HasFlag(Rules.BatKnockbackPercent)) {
                rules.BatKnockbackPercent = Math.Max(0, Math.Min(BatKnockbackPercent, 500));
            }
            if (rulesChanges.HasFlag(Rules.FusePowerups)) {
                rules.FusePowerups = FusePowerups;
            }
            if (rulesChanges.HasFlag(Rules.StompRemovesPowerup)) {
                rules.StompRemovesPowerup = StompRemovesPowerup;
            }
            if (rulesChanges.HasFlag(Rules.UpgradePowerups)) {
                rules.UpgradePowerups = UpgradePowerups;
            }
            if (rulesChanges.HasFlag(Rules.SmashDamagePercent)) {
                rules.SmashDamagePercent = Math.Max(10, Math.Min(SmashDamagePercent, 500));
            }
            if (rulesChanges.HasFlag(Rules.SmashItemSeconds)) {
                rules.SmashItemSeconds = Math.Max(0, Math.Min(SmashItemSeconds, 300));
            }
            if (rulesChanges.HasFlag(Rules.SmashDoubleJump)) {
                rules.SmashDoubleJump = SmashDoubleJump != 0 ? 1 : 0;
            }
            if (rulesChanges.HasFlag(Rules.SmashShield)) {
                rules.SmashShield = SmashShield != 0 ? 1 : 0;
            }
            if (rulesChanges.HasFlag(Rules.SmashChargedSwing)) {
                rules.SmashChargedSwing = SmashChargedSwing != 0 ? 1 : 0;
            }
            if (rulesChanges.HasFlag(Rules.TripleTHitMode)) {
                rules.TripleTHitMode = Math.Max(0, Math.Min(TripleTHitMode, 2));
            }

            // Some gamemodes (e.g. Knockout) can't work with infinite lives.
            // Smash Bros with a timer and no lives = time mode (most KOs wins), see SmashBrosGamemode.IsTimeMode.
            if (f.TryFindAsset(rules.Gamemode, out GamemodeAsset currentGamemode)
                && currentGamemode.RequiresLives && rules.Lives <= 0
                && !(currentGamemode is SmashBrosGamemode && rules.TimerMinutes > 0)) {
                rules.Lives = 1;
            }
            // Some gamemodes are played on one map only (e.g. Bomb Smash on bomb-bomb-battlefield).
            if (currentGamemode != null && currentGamemode.ForceDefaultStage && currentGamemode.DefaultRules.Stage.IsValid) {
                levelChanged |= rules.Stage != currentGamemode.DefaultRules.Stage;
                rules.Stage = currentGamemode.DefaultRules.Stage;
                rules.ChooseMode = StageChooseMode.Choose;
            }

            f.Global->Rules = rules;
            f.Events.RulesChanged(gamemodeChanged, levelChanged);
        }

        [Flags]
        public enum Rules : uint {
            None = 0,
            Stage = 1 << 0,
            Gamemode = 1 << 1,
            StarsToWin = 1 << 2,
            CoinsForPowerup = 1 << 3,
            Lives = 1 << 4,
            TimerMinutes = 1 << 5,
            TeamsEnabled = 1 << 6,
            CustomPowerupsEnabled = 1 << 7,
            DrawOnTimeUp = 1 << 8,
            StarFountain = 1 << 9, // only for Star Chasers
            CoinDeathPenalty = 1 << 10, // only for Coin Runners
            StageChooseMode = 1 << 11,
            TeamAttack = 1 << 12,
            BlockRefreshSeconds = 1 << 13, // only for Bomb Smash
            BombKnockbackPercent = 1 << 14, // only for Bomb Smash
            HotPotatoSeconds = 1 << 15, // only for Hot Potato
            BatKnockbackPercent = 1 << 16, // only for Triple T
            FusePowerups = 1 << 17,
            StompRemovesPowerup = 1 << 18,
            UpgradePowerups = 1 << 19,
            SmashDamagePercent = 1 << 20, // only for Smash Bros
            SmashItemSeconds = 1 << 21, // only for Smash Bros
            SmashDoubleJump = 1 << 22, // only for Smash Bros
            SmashShield = 1 << 23, // only for Smash Bros
            SmashChargedSwing = 1 << 24, // only for Smash Bros
            TripleTHitMode = 1 << 25, // only for Triple T
        }
    }
}