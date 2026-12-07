using Photon.Deterministic;
using System;

namespace Quantum {
    /// <summary>
    /// "Knockout": no stars, no powerups. Every player starts with a number of lives;
    /// the last team with lives remaining wins. If the timer runs out, the team with
    /// the most remaining lives wins.
    /// </summary>
    public unsafe class KnockoutGamemode : GamemodeAsset {

        public override void EnableGamemode(Frame f) {
            // No objective systems needed: stars and objective coins stay disabled.
            f.Global->AutomaticStageRefreshTimer = f.Global->AutomaticStageRefreshInterval = 0;
        }

        public override void DisableGamemode(Frame f) { }

        public override void OnReturnToRoom(Frame f) { }

        public override void CheckForGameEnd(Frame f) {
            // End Condition: only one team alive
            Span<int> objectiveCounts = stackalloc int[Constants.MaxPlayers];
            GetAllTeamsObjectiveCounts(f, objectiveCounts);

            int aliveTeamCount = 0;
            int aliveTeam = -1;
            for (int i = 0; i < objectiveCounts.Length; i++) {
                if (objectiveCounts[i] > -1) {
                    aliveTeamCount++;
                    aliveTeam = i;
                }
            }

            if (aliveTeamCount <= 1) {
                if (aliveTeam == -1) {
                    // Everyone is out at the same time: draw
                    GameLogicSystem.EndGame(f, false, null);
                    return;
                } else if (f.Global->RealPlayers > 1) {
                    // Last team standing wins (not in a solo game)
                    GameLogicSystem.EndGame(f, false, aliveTeam);
                    return;
                }
            }

            // End Condition: timer expires -> most lives remaining wins
            if (f.Global->Rules.IsTimerEnabled && f.Global->Timer <= 0) {
                int? winningTeam = GetWinningTeam(f, out _);
                if (f.Global->Rules.DrawOnTimeUp || winningTeam == null) {
                    GameLogicSystem.EndGame(f, false, null);
                    return;
                }

                GameLogicSystem.EndGame(f, false, winningTeam.Value);
            }
        }

        // The objective is the number of lives left. Eliminated players return -1.
        public override int GetObjectiveCount(Frame f, MarioPlayer* mario) {
            if (mario == null || !mario->IsValid(f)) {
                return -1;
            }

            return mario->Lives;
        }

        public override CoinItemAsset GetRandomItem(Frame f, MarioPlayer* mario, bool fromBlock) {
            // Should never be reached (DisableItems), but stay safe.
            return GetAllowedFallbackItem(f, fromBlock);
        }

        public override FP GetItemSpawnWeight(Frame f, CoinItemAsset item, int ourObjectiveCount) {
            return 0;
        }
    }
}
