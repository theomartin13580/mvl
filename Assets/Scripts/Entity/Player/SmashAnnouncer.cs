using NSMB.Cameras;
using NSMB.Sound;
using NSMB.Utilities;
using NSMB.Utilities.Extensions;
using Quantum;
using TMPro;
using UnityEngine;

namespace NSMB.Entities.Player {
    /// <summary>
    /// Smash Bros announcer (view only), created once per game by MorePowerupsEffect:
    ///  - "3, 2, 1, GO!" at the start of the game;
    ///  - "SUDDEN DEATH" when the timer ends on a tie (time mode);
    ///  - "GAME!" at the end, with a slow motion + camera zoom on the last KO when the game ended on a KO.
    /// Big outlined text on a screen-space canvas, using the game's own font.
    /// </summary>
    public unsafe class SmashAnnouncer : MonoBehaviour {

        private static SmashAnnouncer instance;

        private QuantumGame game;
        private TextMeshProUGUI text, shadow;
        private AudioSource stageSfx, fallbackSfx;
        private int lastCountdown = -1;
        private GameState lastState = GameState.PreGameRoom;
        private float showTime, showDuration, popScale = 1;
        private Color showColor = Color.white;
        private Vector2 lastKOPosition;
        private float lastKOTime = -100, slowMotionEnd = -1;

        // Created with each loaded scene while a game is running (the stage scene loads before the countdown)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init() {
            // Named handler, removed first: "Reload Domain" is off, statics survive between Play sessions
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            TryCreate();
        }

        private static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) {
            TryCreate();
        }

        private static void TryCreate() {
            if (QuantumRunner.DefaultGame is QuantumGame running) {
                Ensure(running);
            }
        }

        public static void Ensure(QuantumGame game) {
            if (instance) {
                instance.game = game;
                return;
            }
            GameObject root = new("SmashAnnouncer");
            instance = root.AddComponent<SmashAnnouncer>();
            instance.game = game;
            instance.Build();
        }

        private void Build() {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            var scaler = gameObject.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = 1;

            // Drop shadow (a dark copy behind, created first so it draws below). No TMP outline: the pixel font
            // of the game has almost no padding, an outline covers the whole letters and turns them black.
            GameObject shadowObject = new("Shadow", typeof(RectTransform));
            shadowObject.transform.SetParent(transform, false);
            shadow = shadowObject.AddComponent<TextMeshProUGUI>();

            GameObject textObject = new("Text", typeof(RectTransform));
            textObject.transform.SetParent(transform, false);
            text = textObject.AddComponent<TextMeshProUGUI>();
            var rect = text.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            text.alignment = TextAlignmentOptions.Center;
            text.fontSize = 140;
            text.fontStyle = FontStyles.Normal; // no fake bold: it fills the letters of the pixel font
            text.characterSpacing = 4;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.raycastTarget = false;
            // The game's font (same look as the rest of the UI)
            foreach (TMP_Text existing in FindObjectsByType<TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (existing && existing.font && existing.font.HasCharacters("GAMEOSUBIT0123!")) {
                    text.font = existing.font;
                    break;
                }
            }
            text.text = "";
            if (text.font && text.font.material) {
                text.fontSharedMaterial = text.font.material; // the font's default material (no dark preset)
            }
            CopyStyle(text, shadow);
            shadow.rectTransform.offsetMin = new Vector2(8, -8);
            shadow.rectTransform.offsetMax = new Vector2(8, -8);

            QuantumEvent.Subscribe<EventSmashKO>(this, OnSmashKO, QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventSmashSuddenDeath>(this, OnSuddenDeath, QuantumViewUtils.FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventGameEnded>(this, OnGameEnded, QuantumViewUtils.FilterOutReplayFastForward);
        }

        public void OnDestroy() {
            if (slowMotionEnd >= 0) {
                Time.timeScale = 1;
            }
            if (instance == this) {
                instance = null;
            }
        }

        private bool IsSmash(out Frame f) {
            f = game?.Frames?.Predicted;
            return f != null && SmashBrosGamemode.IsSmashActive(f);
        }

        public void Update() {
            if (game == null || QuantumRunner.DefaultGame != game) {
                Destroy(gameObject);
                return;
            }

            // Slow motion on the last KO: back to normal speed
            if (slowMotionEnd >= 0 && Time.unscaledTime >= slowMotionEnd) {
                Time.timeScale = 1;
                slowMotionEnd = -1;
            }

            if (IsSmash(out Frame f) && !QuantumViewUtils.IsReplayFastForwarding) {
                GameState state = f.Global->GameState;
                if (state == GameState.Starting) {
                    // 3, 2, 1 during the last seconds of the start
                    int seconds = Mathf.CeilToInt(f.Global->GameStartFrames / (float) f.UpdateRate);
                    if (seconds >= 1 && seconds <= 3 && seconds != lastCountdown) {
                        Show(seconds.ToString(), new Color(1f, 0.85f, 0.25f), 0.9f, 1.6f);
                        PlaySfx(SoundEffect.UI_Countdown_0);
                    }
                    lastCountdown = seconds;
                } else if (state == GameState.Playing && lastState == GameState.Starting) {
                    Show("GO !", new Color(0.4f, 1f, 0.45f), 0.9f, 1.8f);
                    PlaySfx(SoundEffect.UI_Countdown_1);
                }
                lastState = state;
            }

            Animate();
        }

        /// <summary>Through the stage sound source (game volume settings), or a local one if there is none.</summary>
        private void PlaySfx(SoundEffect sound) {
            if (!stageSfx) {
                var stageSounds = FindFirstObjectByType<StageSoundManager>();
                stageSfx = stageSounds ? stageSounds.GetComponent<AudioSource>() : null;
            }
            AudioSource source = stageSfx;
            if (!source) {
                if (!fallbackSfx) {
                    fallbackSfx = gameObject.AddComponent<AudioSource>();
                    fallbackSfx.playOnAwake = false;
                }
                source = fallbackSfx;
            }
            source.PlayOneShot(sound);
        }

        private void Show(string message, Color color, float duration, float pop, float yOffset = 0) {
            text.rectTransform.anchoredPosition = new Vector2(0, yOffset);
            shadow.rectTransform.anchoredPosition = new Vector2(8, yOffset - 8);
            text.text = message;
            shadow.text = message;
            showColor = color;
            showTime = Time.unscaledTime;
            showDuration = duration;
            popScale = pop;
        }

        /// <summary>Pops in big, settles, then fades out.</summary>
        private void Animate() {
            float elapsed = Time.unscaledTime - showTime;
            if (elapsed > showDuration || string.IsNullOrEmpty(text.text)) {
                text.text = "";
                shadow.text = "";
                return;
            }
            float pop = Mathf.Clamp01(elapsed / 0.12f);
            float scale = Mathf.Lerp(popScale, 1f, 1 - (1 - pop) * (1 - pop));
            float fade = Mathf.Clamp01((showDuration - elapsed) / 0.25f);
            text.rectTransform.localScale = Vector3.one * scale;
            Color c = showColor;
            c.a = fade;
            text.color = c;
            shadow.rectTransform.localScale = text.rectTransform.localScale;
            shadow.color = new Color(0.08f, 0.04f, 0.16f, fade * 0.85f);
        }

        private static void CopyStyle(TextMeshProUGUI from, TextMeshProUGUI to) {
            RectTransform rect = to.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            to.alignment = from.alignment;
            to.fontSize = from.fontSize;
            to.fontStyle = from.fontStyle;
            to.characterSpacing = from.characterSpacing;
            to.textWrappingMode = from.textWrappingMode;
            to.raycastTarget = false;
            to.font = from.font;
            to.fontSharedMaterial = from.fontSharedMaterial;
            to.text = "";
        }

        private void OnSmashKO(EventSmashKO e) {
            Frame f = e.Game.Frames.Predicted;
            var stage = f.FindAsset<VersusStageData>(f.Map.UserAsset);
            // Inside the visible stage (blast zones are off-screen)
            float minX = stage.StageWorldMin.X.AsFloat + 1, maxX = Mathf.Max(minX, stage.StageWorldMax.X.AsFloat - 1);
            float minY = Mathf.Max(stage.StageWorldMin.Y.AsFloat, stage.CameraMinPosition.Y.AsFloat) + 1;
            float maxY = Mathf.Max(minY, Mathf.Max(stage.StageWorldMax.Y.AsFloat, stage.CameraMaxPosition.Y.AsFloat) - 1);
            Vector2 ko = e.Position.ToUnityVector2();
            lastKOPosition = new Vector2(Mathf.Clamp(ko.x, minX, maxX), Mathf.Clamp(ko.y, minY, maxY));
            lastKOTime = Time.unscaledTime;
        }

        private void OnSuddenDeath(EventSmashSuddenDeath e) {
            Show("MORT SUBITE !", new Color(1f, 0.3f, 0.25f), 2.2f, 2f);
            PlaySfx(SoundEffect.UI_Countdown_1);
            CameraAnimator.TriggerScreenshake(0.3f);
        }

        // ---- End-of-game stats (under the results screen) ----

        private UnityEngine.UI.Image statsPanel;
        private TextMeshProUGUI statsText;
        private float statsShowTime = -1;

        private void ShowStats(Frame f) {
            if (!statsPanel) {
                GameObject panel = new("SmashStats", typeof(RectTransform));
                panel.transform.SetParent(transform, false);
                statsPanel = panel.AddComponent<UnityEngine.UI.Image>();
                statsPanel.color = new Color(0.05f, 0.03f, 0.12f, 0.85f);
                statsPanel.raycastTarget = false;
                var panelRect = statsPanel.rectTransform;
                panelRect.anchorMin = panelRect.anchorMax = new Vector2(0.5f, 0);
                panelRect.pivot = new Vector2(0.5f, 0);
                panelRect.anchoredPosition = new Vector2(0, 16);

                GameObject textObject = new("Text", typeof(RectTransform));
                textObject.transform.SetParent(panel.transform, false);
                statsText = textObject.AddComponent<TextMeshProUGUI>();
                statsText.font = text.font;
                statsText.fontSize = 22;
                statsText.alignment = TextAlignmentOptions.TopLeft;
                statsText.textWrappingMode = TextWrappingModes.NoWrap;
                statsText.raycastTarget = false;
                statsText.richText = true;
                var textRect = statsText.rectTransform;
                textRect.anchorMin = Vector2.zero;
                textRect.anchorMax = Vector2.one;
                textRect.offsetMin = new Vector2(18, 8);
                textRect.offsetMax = new Vector2(-18, -8);
            }

            // One line per player, most KOs first
            var rows = new System.Collections.Generic.List<(string name, Color color, MarioPlayer stats)>();
            for (int i = 0; i < f.Global->RealPlayers; i++) {
                PlayerInformation info = f.Global->PlayerInfo[i];
                foreach ((_, var mario) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
                    if (mario->PlayerRef == info.PlayerRef && info.PlayerRef.IsValid) {
                        rows.Add((info.Nickname.ToString().ToValidNickname(f, info.PlayerRef, false),
                            Utils.GetPlayerColor(f, info.PlayerRef, s: 0.5f, considerDisqualifications: false), *mario));
                        break;
                    }
                }
            }
            if (rows.Count == 0) {
                return;
            }
            rows.Sort((a, b) => b.stats.SmashKOs != a.stats.SmashKOs ? b.stats.SmashKOs - a.stats.SmashKOs : a.stats.SmashFalls - b.stats.SmashFalls);

            var sb = new System.Text.StringBuilder();
            sb.Append("<color=#FFD54A><pos=0%>JOUEUR<pos=44%>KO<pos=56%>CHUTES<pos=72%>DEGATS<pos=88%>MAX</color>");
            foreach (var (name, color, stats) in rows) {
                string shortName = name.Length > 16 ? name.Substring(0, 16) : name;
                sb.Append('\n')
                  .Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append("><pos=0%>").Append(shortName).Append("</color>")
                  .Append("<pos=44%>").Append(stats.SmashKOs)
                  .Append("<pos=56%>").Append(stats.SmashFalls)
                  .Append("<pos=72%>").Append(Mathf.RoundToInt(stats.SmashDamageDealt.AsFloat)).Append('%')
                  .Append("<pos=88%>").Append(Mathf.RoundToInt(stats.SmashBestHit.AsFloat)).Append('%');
            }
            statsText.text = sb.ToString();
            statsPanel.rectTransform.sizeDelta = new Vector2(720, 16 + 30 * (rows.Count + 1));
            statsPanel.gameObject.SetActive(true);
            statsShowTime = Time.unscaledTime;
        }

        private System.Collections.IEnumerator ShowStatsLater(float delay) {
            yield return new WaitForSecondsRealtime(delay);
            TryShowStats();
        }

        private void TryShowStats() {
            if (game?.Frames?.Verified is Frame f && f.Global->GameState == GameState.Ended) {
                ShowStats(f);
            }
        }

        public void LateUpdate() {
            if (!statsPanel || !statsPanel.gameObject.activeSelf) {
                return;
            }
            Frame f = game?.Frames?.Predicted;
            if (f == null || f.Global->GameState != GameState.Ended) {
                statsPanel.gameObject.SetActive(false); // back to the room
                return;
            }
            // Slide up + fade in
            float t = Mathf.Clamp01((Time.unscaledTime - statsShowTime) / 0.3f);
            statsPanel.rectTransform.anchoredPosition = new Vector2(0, Mathf.Lerp(-200, 16, 1 - (1 - t) * (1 - t)));
        }

        private void OnGameEnded(EventGameEnded e) {
            if (e.EndedByHost || !IsSmash(out _)) {
                return;
            }
            StartCoroutine(ShowStatsLater(5.8f)); // when the results screen comes in (ResultsHandler: 5.5 s)
            Show("GAME !", Color.white, 2.6f, 2.4f, -260); // below the game's own result text
            PlaySfx(SoundEffect.UI_Countdown_1);

            // Ended on a KO: slow motion + zoom on it
            if (Time.unscaledTime - lastKOTime < 1.5f) {
                CameraAnimator.FocusOn(lastKOPosition, 1.6f, 2.2f);
                if (!QuantumViewUtils.IsReplay) {
                    Time.timeScale = 0.25f;
                    slowMotionEnd = Time.unscaledTime + 1.4f;
                }
            }
        }
    }
}
