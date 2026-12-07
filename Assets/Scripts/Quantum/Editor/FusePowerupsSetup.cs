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
    /// Adds the "Fuse powerups" and "Stomp removes a powerup" toggles to the room rules menu (MainMenu scene),
    /// right after "Custom powerups", in every gamemode tab. Runs automatically once when the editor loads, or from Tools > MvLO.
    /// </summary>
    [InitializeOnLoad]
    public static class FusePowerupsSetup {

        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";

        // Toggles added after "Custom powerups", in this order.
        private static readonly (string RowName, CommandChangeRules.Rules Rule, string TranslationKey, string DefaultText)[] Rows = {
            ("FusePowerups", CommandChangeRules.Rules.FusePowerups, "ui.inroom.settings.game.fusepowerups", "Fuse powerups"),
            ("StompRemovesPowerup", CommandChangeRules.Rules.StompRemovesPowerup, "ui.inroom.settings.game.stompremovespowerup", "Stomp removes a powerup"),
            ("UpgradePowerups", CommandChangeRules.Rules.UpgradePowerups, "ui.inroom.settings.game.upgradepowerups", "Upgrade powerups"),
        };

        static FusePowerupsSetup() {
            EditorApplication.delayCall += () => {
                if (EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(MainMenuScenePath)) {
                    return;
                }
                string text = File.ReadAllText(MainMenuScenePath);
                if (Rows.Any(r => !text.Contains("m_Name: " + r.RowName + "\n") && !text.Contains("m_Name: " + r.RowName + "\r\n"))) {
                    Setup();
                }
            };
        }

        [MenuItem("Tools/MvLO/Powerups/Add Powerup Rules To Room Menu")]
        public static void Setup() {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                Debug.LogWarning("[FusePowerups] Exit Play mode first.");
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
                    Debug.LogWarning("[FusePowerups] RulesGameSettingsPanel not found in the MainMenu scene.");
                    return;
                }

                // Template: the "Custom powerups" toggle row
                ToggleChangeableRule templateRule = panel.GetComponentsInChildren<ToggleChangeableRule>(true)
                    .FirstOrDefault(r => r.ruleType == CommandChangeRules.Rules.CustomPowerupsEnabled);
                if (!templateRule) {
                    Debug.LogWarning("[FusePowerups] \"Custom powerups\" rule row not found.");
                    return;
                }
                GameObject templateRow = FindRow(panel, templateRule.gameObject);

                SerializedObject panelSo = new(panel);
                SerializedProperty tabs = panelSo.FindProperty("tabs");

                GameObject previousRow = templateRow;
                foreach (var spec in Rows) {
                    Transform existing = templateRow.transform.parent.Find(spec.RowName);
                    GameObject row = existing ? existing.gameObject : CreateRow(templateRow, previousRow, spec.RowName, spec.Rule, spec.TranslationKey, spec.DefaultText);
                    InsertAfter(tabs, previousRow, row);
                    previousRow = row;
                }

                panelSo.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log("[FusePowerups] Powerup rules added to the room rules menu (MainMenu scene saved).");
            } finally {
                if (openedHere) {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        // Adds 'row' right after 'previousRow' in every tab list (normal or advanced rules) that has 'previousRow'.
        private static void InsertAfter(SerializedProperty tabs, GameObject previousRow, GameObject row) {
            for (int t = 0; t < tabs.arraySize; t++) {
                foreach (string listName in new[] { "NormalRules", "AdvancedRules" }) {
                    SerializedProperty list = tabs.GetArrayElementAtIndex(t).FindPropertyRelative(listName);
                    if (list == null) {
                        continue;
                    }
                    int previousIndex = -1;
                    bool hasRow = false;
                    for (int i = 0; i < list.arraySize; i++) {
                        Object o = list.GetArrayElementAtIndex(i).objectReferenceValue;
                        if (o == previousRow) {
                            previousIndex = i;
                        }
                        if (o == row) {
                            hasRow = true;
                        }
                    }
                    if (previousIndex >= 0 && !hasRow) {
                        list.InsertArrayElementAtIndex(previousIndex);
                        list.GetArrayElementAtIndex(previousIndex + 1).objectReferenceValue = row;
                    }
                }
            }
        }

        // The row object referenced by the tabs: the rule itself or one of its parents.
        private static GameObject FindRow(RulesGameSettingsPanel panel, GameObject ruleObject) {
            SerializedProperty tabs = new SerializedObject(panel).FindProperty("tabs");
            for (Transform t = ruleObject.transform; t; t = t.parent) {
                for (int i = 0; i < tabs.arraySize; i++) {
                    foreach (string listName in new[] { "NormalRules", "AdvancedRules" }) {
                        SerializedProperty list = tabs.GetArrayElementAtIndex(i).FindPropertyRelative(listName);
                        for (int j = 0; list != null && j < list.arraySize; j++) {
                            if (list.GetArrayElementAtIndex(j).objectReferenceValue == t.gameObject) {
                                return t.gameObject;
                            }
                        }
                    }
                }
            }
            return ruleObject;
        }

        private static GameObject CreateRow(GameObject templateRow, GameObject previousRow, string rowName,
            CommandChangeRules.Rules ruleType, string translationKey, string defaultText) {

            GameObject row = Object.Instantiate(templateRow, templateRow.transform.parent);
            row.name = rowName;
            row.transform.SetSiblingIndex(previousRow.transform.GetSiblingIndex() + 1);

            ToggleChangeableRule rule = row.GetComponentInChildren<ToggleChangeableRule>(true);
            SerializedObject ruleSo = new(rule);
            ruleSo.FindProperty("ruleType").intValue = (int) ruleType;
            ruleSo.ApplyModifiedPropertiesWithoutUndo();

            ChangeTextOnSelect description = row.GetComponentInChildren<ChangeTextOnSelect>(true);
            if (description) {
                SerializedObject descriptionSo = new(description);
                descriptionSo.FindProperty("translationKey").stringValue = translationKey + ".description";
                descriptionSo.ApplyModifiedPropertiesWithoutUndo();
            }

            SelectablePromptLabel label = row.GetComponentInChildren<SelectablePromptLabel>(true);
            if (label) {
                SerializedObject labelSo = new(label);
                labelSo.FindProperty("translationKey").stringValue = translationKey;
                labelSo.ApplyModifiedPropertiesWithoutUndo();
                if (label.TryGetComponent(out TMPro.TMP_Text text)) {
                    text.text = defaultText;
                }
            }
            return row;
        }
    }
}
