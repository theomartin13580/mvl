using NSMB.Entities.Player;
using NSMB.Utilities;
using NSMB.Utilities.Extensions;
using Quantum;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NSMB.UI.Game {
    public class PlayerNametag : MonoBehaviour {

        //---Properties
        public EntityRef Entity => parent.EntityRef;

        //---Serailzied Variables
        [SerializeField] private GameObject nametag;
        [SerializeField] private TMP_Text text;
        [SerializeField] private Image arrow;
        [SerializeField] private Canvas parentCanvas;

        [SerializeField] private Vector2 temp = Vector2.one;

        //---Private Variables
        private MarioPlayerAnimator parent;
        private CharacterAsset character;
        private VersusStageData stage;

        private PlayerElements elements;
        private string cachedNickname = "noname";
        private NicknameColor nicknameColor = NicknameColor.White;
        private QuantumGame game;
        private StringBuilder stringBuilder = new();

        // Hot Potato: countdown shown above the virus carrier's head.
        private int hotPotatoSeconds = -1;
        private int smashPercent = -1;
        private bool smashStunned;
        private byte bombSpecial;
        private BatSwingEffect bat;
        private BblEffect bbl;
        private SpinyEffect spiny;
        private MorePowerupsEffect morePowerups;
        private bool spinyUnavailable;
        private static GameObject hotPotatoExplosionPrefab;
        private static bool hotPotatoExplosionPrefabLoaded;

        public unsafe void Initialize(QuantumGame game, Frame f, PlayerElements elements, MarioPlayerAnimator parent) {
            this.game = game;
            this.elements = elements;
            this.parent = parent;

            var mario = f.Unsafe.GetPointer<MarioPlayer>(Entity);
            character = f.FindAsset(mario->CharacterAsset);
            stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            UpdateCachedNickname(f, mario);

            arrow.color = parent.GlowColor;
            text.color = nicknameColor.Sample();
            gameObject.SetActive(true);

            UpdateText(f);
            Settings.OnColorblindModeChanged += OnColorblindModeChanged;
        }

        public void Start() {
            QuantumEvent.Subscribe<EventMarioPlayerCollectedStar>(this, OnMarioPlayerCollectedStar);
            QuantumEvent.Subscribe<EventMarioPlayerDroppedStar>(this, OnMarioPlayerDroppedStar);
            QuantumEvent.Subscribe<EventMarioPlayerObjectiveCoinsChanged>(this, OnMarioPlayerObjectiveCoinsChanged);
            QuantumEvent.Subscribe<EventMarioPlayerDied>(this, OnMarioPlayerDied);
            QuantumEvent.Subscribe<EventMarioPlayerPreRespawned>(this, OnMarioPlayerPreRespawned);
            QuantumEvent.Subscribe<EventPlayerRemoved>(this, OnPlayerRemoved);
            QuantumEvent.Subscribe<EventHotPotatoExploded>(this, OnHotPotatoExploded);
            QuantumCallback.Subscribe<CallbackGameResynced>(this, OnGameResynced);

            var game = QuantumRunner.DefaultGame;
            if (game != null) {
                UpdateText(game.Frames.Predicted);
            }
        }

        public void OnDestroy() {
            Settings.OnColorblindModeChanged -= OnColorblindModeChanged;
        }

        public unsafe void LateUpdate() {
            // If our parent object despawns, we also die.
            if (!parent) {
                Destroy(gameObject);
                return;
            }

            // The game we were created for may have been shut down (e.g. while a new game is starting).
            Frame f = game?.Frames?.Predicted;
            if (f == null || !stage || !elements || !elements.Camera) {
                return;
            }
            if (!f.Unsafe.TryGetPointer(Entity, out MarioPlayer* mario)) {
                return;
            }

            // Triple T: every player holds a baseball bat.
            if (!bat && BatSwingEffect.HasBat(f, mario)) {
                bat = BatSwingEffect.Create(game, Entity, parent);
            }

            // BBL powerup: big bottom on the model.
            if (!bbl && BblEffect.HasBbl(mario)) {
                bbl = BblEffect.Create(game, Entity, parent);
            }

            // Spiny powerup: red spiky shell on the back.
            if (!spiny && !spinyUnavailable && SpinyEffect.HasSpiny(mario)) {
                spiny = SpinyEffect.Create(game, Entity, parent);
                spinyUnavailable = !spiny; // no hammer shell in this player prefab
            }

            // Cape, sticky bomb, cloud, ice shield, pipe...
            if (!morePowerups) {
                morePowerups = MorePowerupsEffect.Create(game, Entity, parent);
            }

            // Hot Potato: refresh the text when the carrier's countdown changes.
            int newHotPotatoSeconds = GetHotPotatoSeconds(f);
            if (newHotPotatoSeconds != hotPotatoSeconds) {
                hotPotatoSeconds = newHotPotatoSeconds;
                UpdateText(f);
            }

            // Smash Bros: refresh the text when the damage % changes.
            int newSmashPercent = GetSmashPercent(f, mario);
            bool newSmashStunned = newSmashPercent >= 0 && mario->ShieldBreakFrames > 0;
            if (newSmashPercent != smashPercent || newSmashStunned != smashStunned || mario->BombSmashSpecial != bombSpecial) {
                smashPercent = newSmashPercent;
                smashStunned = newSmashStunned;
                bombSpecial = mario->BombSmashSpecial;
                UpdateText(f);
            }

            bool shouldBeInactive = f.Global->GameState < GameState.Playing
                || (elements.Entity == Entity && hotPotatoSeconds < 0 && smashPercent < 0) // our own tag only shows our virus timer / %
                || mario->IsRespawning
                || (mario->IsDead && parent.IsBelowDeathplane)
                || (mario->BooFrames > 0 && elements.Entity != Entity); // Boo powerup: hidden from the others

            if (shouldBeInactive && nametag.activeSelf) {
                nametag.SetActive(false);
                return;
            } else if (!shouldBeInactive && !nametag.activeSelf) {
                nametag.SetActive(true);
            }

            var shape = f.Unsafe.GetPointer<PhysicsCollider2D>(Entity)->Shape;
            Vector2 worldPos = parent.ModelRoot.transform.position;
            worldPos.y += shape.Box.Extents.Y.AsFloat * 2.4f + 0.5f;

            Camera cam = elements.Camera;
            if (stage.IsWrappingLevel) {
                // Wrapping
                if (Mathf.Abs(worldPos.x - cam.transform.position.x) > (stage.TileDimensions.X * 0.25f)) {
                    worldPos.x += (cam.transform.position.x > ((stage.StageWorldMin.X + stage.StageWorldMax.X) / 2).AsFloat ? 1 : -1) * (stage.TileDimensions.X * 0.5f);
                }
            }

            RectTransform parentTransform = (RectTransform) transform.parent;
            transform.localPosition = (cam.WorldToViewportPoint(worldPos) * 2) - Vector3.one;
            transform.localPosition = transform.localPosition.Multiply(parentTransform.rect.size / 2);
            transform.localScale = Vector3.one * (3.5f / cam.orthographicSize);

            if (!nicknameColor.Constant) {
                text.color = nicknameColor.Sample();
            }
        }

        public unsafe void UpdateText(Frame f) {
            if (!f.Unsafe.TryGetPointer(Entity, out MarioPlayer* mario)) {
                return;
            }
            var gamemode = f.FindAsset(f.Global->Rules.Gamemode);

            stringBuilder.Clear();

            // Hot Potato: virus countdown on top (red, blinking during the last 10 seconds).
            int virusSeconds = GetHotPotatoSeconds(f);
            if (virusSeconds >= 0) {
                bool blink = virusSeconds <= 10 && virusSeconds % 2 == 0;
                stringBuilder.Append(blink ? "<color=#FFFF40>" : "<color=#FF3030>")
                    .Append("<b>VIRUS ").Append(virusSeconds).Append("</b></color>");
                if (elements && elements.Entity == Entity) {
                    // Our own tag: only the countdown.
                    text.SetText(stringBuilder);
                    return;
                }
                stringBuilder.AppendLine();
            }

            // Smash Bros: damage % on top, from white (0%) to yellow, orange and dark red (150%+).
            int percent = GetSmashPercent(f, mario);
            if (percent >= 0) {
                stringBuilder.Append("<size=110%><color=#").Append(SmashPercentColor(percent)).Append('>')
                    .Append(percent).Append("%</color></size>"); // no <b>: fake bold makes the pixel font blobby
                if (mario->ShieldBreakFrames > 0) {
                    // Shield broken: stunned
                    stringBuilder.Append(" <color=#FFE04A><b>ETOURDI</b></color>");
                }
                if (mario->BombSmashSpecial != 0) {
                    // Bomb Smash: special bomb ready for the next throw
                    stringBuilder.Append(" <b>").Append(SpecialBombLabel(mario->BombSmashSpecial)).Append("</b>");
                }
                if (elements && elements.Entity == Entity) {
                    // Our own tag: only the %.
                    text.SetText(stringBuilder);
                    return;
                }
                stringBuilder.AppendLine();
            }

            if (Settings.Instance.GraphicsColorblind) {
                if (f.Global->Rules.TeamsEnabled && mario->GetTeam(f) is byte teamIndex) {
                    var teams = f.Context.GetAllAssets<TeamAsset>();
                    TeamAsset team = teams[teamIndex % teams.Count];
                    stringBuilder.Append(team.textSpriteColorblindBig);
                } else {
                    stringBuilder.Append(Utils.GetPlayerIcon(f, mario->PlayerRef));
                }
            }
            stringBuilder.AppendLine(cachedNickname);

            if (f.Global->Rules.IsLivesEnabled) {
                stringBuilder.Append(character.UiString).Append(Utils.GetSymbolString("x" + mario->Lives)).Append(' ');
            }

            stringBuilder.Append(Utils.GetSymbolString(gamemode.ObjectiveSymbolPrefix + "x" + Mathf.Max(0, gamemode.GetObjectiveCount(f, mario))));

            text.SetText(stringBuilder);
        }

        public unsafe void UpdateCachedNickname(Frame f, MarioPlayer* mario) {
            RuntimePlayer runtimePlayer = f.GetPlayerData(mario->PlayerRef);
            if (runtimePlayer != null) {
                cachedNickname = runtimePlayer.PlayerNickname.ToValidNickname(f, mario->PlayerRef);
                nicknameColor = NicknameColor.Parse(runtimePlayer.NicknameColor);
            }
        }

        private void OnMarioPlayerDied(EventMarioPlayerDied e) {
            if (e.Entity != Entity) {
                return;
            }

            UpdateText(e.Game.Frames.Predicted);
        }

        private void OnMarioPlayerCollectedStar(EventMarioPlayerCollectedStar e) {
            if (e.Entity != Entity) {
                return;
            }

            UpdateText(e.Game.Frames.Predicted);
        }

        private void OnMarioPlayerObjectiveCoinsChanged(EventMarioPlayerObjectiveCoinsChanged e) {
            if (e.Entity != Entity) {
                return;
            }

            UpdateText(e.Game.Frames.Predicted);
        }

        private void OnMarioPlayerDroppedStar(EventMarioPlayerDroppedStar e) {
            if (e.Entity != Entity) {
                return;
            }

            UpdateText(e.Game.Frames.Predicted);
        }

        private void OnMarioPlayerPreRespawned(EventMarioPlayerPreRespawned e) {
            if (e.Entity != Entity) {
                return;
            }

            UpdateText(e.Game.Frames.Predicted);
        }

        private void OnGameResynced(CallbackGameResynced e) {
            UpdateText(e.Game.Frames.Predicted);
        }

        private unsafe void OnPlayerRemoved(EventPlayerRemoved e) {
            Frame f = e.Game.Frames.Verified;
            if (f.Unsafe.TryGetPointer(Entity, out MarioPlayer* mario)) {
                UpdateCachedNickname(f, mario);
            }
            UpdateText(f);
        }

        // Smash Bros damage %, or -1 outside of that gamemode.
        private unsafe int GetSmashPercent(Frame f, MarioPlayer* mario) {
            if (f.Global->GameState != GameState.Playing || mario->IsDead || mario->IsRespawning || !(SmashBrosGamemode.IsSmashActive(f) || BombSmashGamemode.IsActive(f) || IsTripleTPercent(f))) {
                return -1; // (Bomb Smash: cumulative knockback %, Triple T: "Ball hit" rule = Launch + %)
            }
            return Mathf.FloorToInt(mario->SmashDamage.AsFloat);
        }

        private static unsafe bool IsTripleTPercent(Frame f) {
            return f.Global->Rules.TripleTHitMode == 2
                && f.TryFindAsset(f.Global->Rules.Gamemode, out GamemodeAsset asset) && asset is TripleTGamemode tripleT && tripleT.IsLethal;
        }

        // Bomb Smash special bomb (BombSmashGamemode.SpecialBombType), colored like the bomb itself.
        public static string SpecialBombLabel(byte type) {
            return type switch {
                1 => "<color=#FF4040>MEGA</color>",
                2 => "<color=#6FD8FF>GLACE</color>",
                3 => "<color=#7CFF5A>COLLANTE</color>",
                4 => "<color=#FFB020>X3</color>",
                _ => "",
            };
        }

        private static string SmashPercentColor(int percent) {
            return percent switch {
                < 30 => "FFFFFF",
                < 60 => "FFF07A",
                < 100 => "FFB03A",
                < 150 => "FF5A2A",
                _ => "C0141E",
            };
        }

        // Seconds left before this player explodes, or -1 if they don't carry the Hot Potato virus.
        private unsafe int GetHotPotatoSeconds(Frame f) {
            if (f.Global->HotPotatoCarrier != Entity
                || f.Global->HotPotatoFrames <= 0
                || f.Global->GameState != GameState.Playing
                || !HotPotatoGamemode.IsActive(f)) {
                return -1;
            }
            return Mathf.CeilToInt((float) f.Global->HotPotatoFrames / f.UpdateRate);
        }

        private void OnHotPotatoExploded(EventHotPotatoExploded e) {
            if (e.Entity != Entity || !parent) {
                return;
            }

            if (!hotPotatoExplosionPrefabLoaded) {
                hotPotatoExplosionPrefabLoaded = true;
                GameObject bobomb = Resources.Load<GameObject>("EntityPrototypes/Enemy/Bobomb");
                var animator = bobomb ? bobomb.GetComponentInChildren<NSMB.Entities.Enemies.BobombAnimator>(true) : null;
                hotPotatoExplosionPrefab = animator ? animator.ExplosionPrefab : null;
            }
            if (hotPotatoExplosionPrefab) {
                Instantiate(hotPotatoExplosionPrefab, parent.ModelRoot.transform.position + Vector3.up * 0.5f, Quaternion.identity);
            }
        }

        private void OnColorblindModeChanged() {
            if (QuantumRunner.DefaultGame != null) {
                UpdateText(QuantumRunner.DefaultGame.Frames.Predicted);
            }
        }
    }
}
