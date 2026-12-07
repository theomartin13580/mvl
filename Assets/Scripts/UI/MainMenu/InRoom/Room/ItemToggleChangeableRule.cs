using NSMB.UI.Translation;
using Photon.Deterministic;
using Quantum;

namespace NSMB.UI.MainMenu.Submenus.InRoom {
    /// <summary>
    /// Room rule row: one checkbox per item, "is this item allowed in the game?".
    /// Uses the game's existing per-item spawn weight (GameRules.CoinItemCustomSpawnWeights):
    /// a weight of FP.UseableMin = disabled (never spawns from coins, blocks or roulette blocks), 0 = normal.
    /// Rows are created by the editor setup script (Tools > MvLO > Powerups > Add Item Checkboxes To Room Menu).
    /// </summary>
    public class ItemToggleChangeableRule : ChangeableRule {

        //---Serialized Variables
        public AssetRef<CoinItemAsset> coinItem;

        //---Properties
        public override bool CanIncreaseValue => value is bool b && !b;
        public override bool CanDecreaseValue => value is bool b && b;

        protected override void Start() {
            base.Start();
            QuantumEvent.Subscribe<EventCoinItemCustomSpawnWeightChanged>(this, OnWeightChanged);
        }

        protected override void OnEnable() {
            base.OnEnable();
            // the row may have been hidden when the value changed
            Frame f = QuantumRunner.DefaultGame?.Frames?.Predicted;
            if (f != null) {
                FindValue(f);
            }
        }

        protected override unsafe void FindValue(Frame f) {
            value = !f.Global->Rules.IsCoinItemDisabled(f, coinItem);
            UpdateState();
        }

        private unsafe void OnWeightChanged(EventCoinItemCustomSpawnWeightChanged e) {
            if (e.CoinItem == coinItem) {
                FindValue(e.Game.Frames.Predicted);
            }
        }

        protected override void IncreaseValueInternal() {
            if (value is bool b && !b) {
                value = true;
                cursorSfx.Play();
                SendCommand();
            }
        }

        protected override void DecreaseValueInternal() {
            if (value is bool b && b) {
                value = false;
                cursorSfx.Play();
                SendCommand();
            }
        }

        private unsafe void SendCommand() {
            QuantumGame game = QuantumRunner.DefaultGame;
            PlayerRef host = game.Frames.Predicted.Global->Host;
            if (!game.PlayerIsLocal(host)) {
                return;
            }
            var cmd = new CommandChangeCoinItemAdjustment {
                CoinItem = coinItem,
                CustomWeight = (bool) value ? FP._0 : FP.UseableMin,
            };
            game.SendCommand(game.GetLocalPlayerSlots()[game.GetLocalPlayers().IndexOf(host)], cmd);
        }

        protected override void UpdateLabel() {
            TranslationManager tm = GlobalController.Instance.translationManager;
            if (value is bool boolValue) {
                label.text = labelPrefix + tm.GetTranslation(boolValue ? "ui.generic.on" : "ui.generic.off");
            }
        }
    }
}
