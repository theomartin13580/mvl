using NSMB.UI.MainMenu.Submenus.InRoom;
using NSMB.UI.MainMenu.Submenus.Prompts;
using Quantum;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NSMB.Quantum {
    /// <summary>
    /// One-time setup for the Bomb Smash gamemode, run automatically when the editor loads:
    /// - fills BombSmashGamemode.BobombPrototype with the Bob-omb entity prototype;
    /// - adds the "Block respawn" rule (BlockRefreshSeconds) to the room's rules menu, in a Bomb Smash tab
    ///   (copy of the Knockout tab + the new rule), in the MainMenu scene.
    /// - same for the Hot Potato gamemode ("Virus timer" rule).
    /// Both can also be run by hand from Tools > MvLO.
    /// </summary>
    [InitializeOnLoad]
    public static class BombSmashGamemodeSetup {

        private const string GamemodePath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/BombSmashGamemode.asset";
        private const string HotPotatoPath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/HotPotatoGamemode.asset";
        private const string TripleTPath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/TripleTGamemode.asset";
        private const string KnockoutPath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/KnockoutGamemode.asset";
        private const string BobombPrototypePath = "Assets/QuantumUser/Resources/EntityPrototypes/Enemy/BobombEntityPrototype.qprototype";
        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";

        // Rules added to the Bomb Smash tab, in order, right after "Lives".
        private class RuleRowSpec {
            public string RowName, TranslationKey, LabelPrefix, LabelSuffix, DefaultText;
            public CommandChangeRules.Rules RuleType;
            public int Min, Max, Step;
            public bool MinIsOff = true;
        }

        private static readonly RuleRowSpec[] RuleRows = {
            new() {
                RowName = "BlockRefresh", RuleType = CommandChangeRules.Rules.BlockRefreshSeconds,
                TranslationKey = "ui.inroom.settings.game.blockrefresh", DefaultText = "Block respawn",
                LabelPrefix = "<sprite name=room_timer> ", LabelSuffix = "s",
                Min = 0, Max = 120, Step = 5,
            },
            new() {
                RowName = "BombKnockback", RuleType = CommandChangeRules.Rules.BombKnockbackPercent,
                TranslationKey = "ui.inroom.settings.game.bombknockback", DefaultText = "Bomb knockback",
                LabelPrefix = "", LabelSuffix = "%",
                Min = 0, Max = 300, Step = 25,
            },
        };

        // Rules added to the Hot Potato tab, right after "Lives".
        private static readonly RuleRowSpec[] HotPotatoRuleRows = {
            new() {
                RowName = "HotPotatoTimer", RuleType = CommandChangeRules.Rules.HotPotatoSeconds,
                TranslationKey = "ui.inroom.settings.game.hotpotato", DefaultText = "Virus timer",
                LabelPrefix = "<sprite name=room_timer> ", LabelSuffix = "s",
                Min = 10, Max = 180, Step = 5, MinIsOff = false,
            },
        };

        // Rules added to the Triple T tab, right after "Lives".
        private static readonly RuleRowSpec[] TripleTRuleRows = {
            new() {
                RowName = "BatKnockback", RuleType = CommandChangeRules.Rules.BatKnockbackPercent,
                TranslationKey = "ui.inroom.settings.game.batknockback", DefaultText = "Bat strength",
                LabelPrefix = "", LabelSuffix = "%",
                Min = 25, Max = 300, Step = 25, MinIsOff = false,
            },
        };

        static BombSmashGamemodeSetup() {
            EditorApplication.delayCall += () => {
                if (EditorApplication.isPlayingOrWillChangePlaymode) {
                    return;
                }
                AssignBobombPrototype();
                if (!IsRulesMenuSetUp()) {
                    SetupRulesMenu();
                }
            };
        }

        [MenuItem("Tools/MvLO/Bomb Smash/Fix Bob-omb Prototype")]
        private static void AssignBobombPrototype() {
            BombSmashGamemode gamemode = AssetDatabase.LoadAssetAtPath<BombSmashGamemode>(GamemodePath);
            if (!gamemode || gamemode.BobombPrototype.IsValid) {
                return;
            }

            EntityPrototype prototype = AssetDatabase.LoadAllAssetsAtPath(BobombPrototypePath)
                .OfType<EntityPrototype>()
                .FirstOrDefault();
            if (!prototype) {
                Debug.LogWarning($"[Bomb Smash] Bob-omb prototype not found at {BobombPrototypePath}. Assign 'Bobomb Prototype' on {GamemodePath} manually.");
                return;
            }

            gamemode.BobombPrototype = new AssetRef<EntityPrototype>(prototype.Guid.Value);
            EditorUtility.SetDirty(gamemode);
            AssetDatabase.SaveAssetIfDirty(gamemode);
            Debug.Log($"[Bomb Smash] Bob-omb prototype assigned ({prototype.Guid}).");
        }

        private static bool IsRulesMenuSetUp() {
            // Cheap text check, so the scene is only opened when something is missing.
            BombSmashGamemode gamemode = AssetDatabase.LoadAssetAtPath<BombSmashGamemode>(GamemodePath);
            if (!gamemode || !File.Exists(MainMenuScenePath)) {
                return true; // nothing we can do
            }
            GamemodeAsset hotPotato = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(HotPotatoPath);
            GamemodeAsset tripleT = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(TripleTPath);
            string text = File.ReadAllText(MainMenuScenePath);
            return RuleRows.Concat(HotPotatoRuleRows).Concat(TripleTRuleRows).All(spec => text.Contains("m_Name: " + spec.RowName + "\n") || text.Contains("m_Name: " + spec.RowName + "\r\n"))
                && text.Contains("Value: " + gamemode.Guid.Value)
                && (!hotPotato || text.Contains("Value: " + hotPotato.Guid.Value))
                && (!tripleT || text.Contains("Value: " + tripleT.Guid.Value));
        }

        [MenuItem("Tools/MvLO/Bomb Smash/Setup Rules Menu")]
        public static void SetupRulesMenu() {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                Debug.LogWarning("[Bomb Smash] Exit Play mode first.");
                return;
            }

            BombSmashGamemode bombSmash = AssetDatabase.LoadAssetAtPath<BombSmashGamemode>(GamemodePath);
            GamemodeAsset hotPotato = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(HotPotatoPath);
            if (bombSmash) {
                SetupRulesTab(bombSmash, RuleRows);
            }
            if (hotPotato) {
                SetupRulesTab(hotPotato, HotPotatoRuleRows);
            }
            GamemodeAsset tripleT = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(TripleTPath);
            if (tripleT) {
                SetupRulesTab(tripleT, TripleTRuleRows);
            }
        }

        // Adds a tab for 'gamemode' (copy of the Knockout tab) with the given extra rule rows right after "Lives".
        private static void SetupRulesTab(GamemodeAsset bombSmash, RuleRowSpec[] ruleRows) {
            GamemodeAsset knockout = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(KnockoutPath);
            if (!bombSmash || !knockout) {
                Debug.LogWarning("[Bomb Smash] Gamemode or Knockout gamemode asset not found.");
                return;
            }

            Scene scene = SceneManager.GetSceneByPath(MainMenuScenePath);
            bool openedHere = false;
            if (!scene.IsValid() || !scene.isLoaded) {
                scene = EditorSceneManager.OpenScene(MainMenuScenePath, OpenSceneMode.Additive);
                openedHere = true;
            }

            try {
                RulesGameSettingsPanel panel = scene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<RulesGameSettingsPanel>(true))
                    .FirstOrDefault();
                if (!panel) {
                    Debug.LogWarning("[Bomb Smash] RulesGameSettingsPanel not found in the MainMenu scene.");
                    return;
                }

                SerializedObject panelSo = new(panel);
                SerializedProperty tabs = panelSo.FindProperty("tabs");

                int knockoutTabIndex = FindTab(tabs, knockout.Guid.Value);
                if (knockoutTabIndex < 0) {
                    Debug.LogWarning("[Bomb Smash] No Knockout tab in the rules menu to copy from.");
                    return;
                }
                SerializedProperty knockoutNormal = tabs.GetArrayElementAtIndex(knockoutTabIndex).FindPropertyRelative("NormalRules");

                // The "Lives" row is used as a template for the new rule.
                GameObject livesRow = Enumerable.Range(0, knockoutNormal.arraySize)
                    .Select(i => knockoutNormal.GetArrayElementAtIndex(i).objectReferenceValue as GameObject)
                    .FirstOrDefault(go => go && go.GetComponentsInChildren<NumberChangeableRule>(true)
                        .Any(r => r.ruleType == CommandChangeRules.Rules.Lives));
                if (!livesRow) {
                    Debug.LogWarning("[Bomb Smash] Couldn't find the Lives rule row to copy.");
                    return;
                }

                // Bomb Smash tab = Knockout tab + the new rows right after Lives.
                int bombTabIndex = FindTab(tabs, bombSmash.Guid.Value);
                if (bombTabIndex < 0) {
                    tabs.arraySize++;
                    bombTabIndex = tabs.arraySize - 1;
                    knockoutNormal = tabs.GetArrayElementAtIndex(knockoutTabIndex).FindPropertyRelative("NormalRules");
                    SerializedProperty knockoutAdvanced = tabs.GetArrayElementAtIndex(knockoutTabIndex).FindPropertyRelative("AdvancedRules");

                    SerializedProperty bombTab = tabs.GetArrayElementAtIndex(bombTabIndex);
                    bombTab.FindPropertyRelative("Gamemode.Id.Value").longValue = bombSmash.Guid.Value;
                    CopyObjectList(knockoutNormal, bombTab.FindPropertyRelative("NormalRules"));
                    CopyObjectList(knockoutAdvanced, bombTab.FindPropertyRelative("AdvancedRules"));
                }

                SerializedProperty bombNormal = tabs.GetArrayElementAtIndex(bombTabIndex).FindPropertyRelative("NormalRules");
                GameObject previousRow = livesRow;
                foreach (RuleRowSpec spec in ruleRows) {
                    Transform existingRow = livesRow.transform.parent.Find(spec.RowName);
                    GameObject row = existingRow ? existingRow.gameObject : CreateRuleRow(livesRow, previousRow, spec);

                    bool hasRow = Enumerable.Range(0, bombNormal.arraySize)
                        .Any(i => bombNormal.GetArrayElementAtIndex(i).objectReferenceValue == row);
                    if (!hasRow) {
                        int previousIndex = Enumerable.Range(0, bombNormal.arraySize)
                            .FirstOrDefault(i => bombNormal.GetArrayElementAtIndex(i).objectReferenceValue == previousRow);
                        bombNormal.InsertArrayElementAtIndex(previousIndex);
                        bombNormal.GetArrayElementAtIndex(previousIndex + 1).objectReferenceValue = row;
                    }
                    previousRow = row;
                }

                panelSo.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"[Bomb Smash] {bombSmash.name} rules added to the rules menu (MainMenu scene saved).");
            } finally {
                if (openedHere) {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        private static GameObject CreateRuleRow(GameObject livesRow, GameObject previousRow, RuleRowSpec spec) {
            GameObject row = Object.Instantiate(livesRow, livesRow.transform.parent);
            row.name = spec.RowName;
            row.transform.SetSiblingIndex(previousRow.transform.GetSiblingIndex() + 1);

            NumberChangeableRule rule = row.GetComponentInChildren<NumberChangeableRule>(true);
            SerializedObject ruleSo = new(rule);
            ruleSo.FindProperty("ruleType").intValue = (int) spec.RuleType;
            ruleSo.FindProperty("labelPrefix").stringValue = spec.LabelPrefix;
            ruleSo.FindProperty("labelSuffix").stringValue = spec.LabelSuffix;
            ruleSo.FindProperty("minValue").intValue = spec.Min;
            ruleSo.FindProperty("maxValue").intValue = spec.Max;
            ruleSo.FindProperty("step").intValue = spec.Step;
            ruleSo.FindProperty("minimumValueIsOff").boolValue = spec.MinIsOff;
            ruleSo.FindProperty("applyPrefixSuffixWhenOff").boolValue = false;
            ruleSo.ApplyModifiedPropertiesWithoutUndo();

            ChangeTextOnSelect description = row.GetComponentInChildren<ChangeTextOnSelect>(true);
            if (description) {
                SerializedObject descriptionSo = new(description);
                descriptionSo.FindProperty("translationKey").stringValue = spec.TranslationKey + ".description";
                descriptionSo.ApplyModifiedPropertiesWithoutUndo();
            }

            SelectablePromptLabel label = row.GetComponentInChildren<SelectablePromptLabel>(true);
            if (label) {
                SerializedObject labelSo = new(label);
                labelSo.FindProperty("translationKey").stringValue = spec.TranslationKey;
                labelSo.ApplyModifiedPropertiesWithoutUndo();
                if (label.TryGetComponent(out TMPro.TMP_Text text)) {
                    text.text = spec.DefaultText;
                }
            }

            return row;
        }

        private static int FindTab(SerializedProperty tabs, long gamemodeGuid) {
            for (int i = 0; i < tabs.arraySize; i++) {
                if (tabs.GetArrayElementAtIndex(i).FindPropertyRelative("Gamemode.Id.Value").longValue == gamemodeGuid) {
                    return i;
                }
            }
            return -1;
        }

        private static void CopyObjectList(SerializedProperty source, SerializedProperty destination) {
            destination.arraySize = source.arraySize;
            for (int i = 0; i < source.arraySize; i++) {
                destination.GetArrayElementAtIndex(i).objectReferenceValue = source.GetArrayElementAtIndex(i).objectReferenceValue;
            }
        }
    }
}
