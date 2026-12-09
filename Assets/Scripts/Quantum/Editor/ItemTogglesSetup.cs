using NSMB.UI.MainMenu.Submenus.InRoom;
using NSMB.UI.MainMenu.Submenus.Prompts;
using Quantum;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace NSMB.Quantum {
    /// <summary>
    /// Adds one checkbox per item ("Fire Flower: ON / OFF"...) at the end of the advanced room rules of every gamemode
    /// that has items, so the host can choose which items can appear in the game (see ItemToggleChangeableRule).
    /// Runs automatically when the editor loads if rows are missing, or from Tools > MvLO > Powerups.
    /// </summary>
    [InitializeOnLoad]
    public static class ItemTogglesSetup {

        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";
        private const string RowPrefix = "ItemToggle_";
        private const string DescriptionKey = "ui.inroom.settings.game.itemtoggle.description";
        // Items removed from the game: their checkbox rows are deleted from the room menu
        private static readonly string[] RemovedItems = { "PowPowerup" };

        static ItemTogglesSetup() {
            EditorApplication.delayCall += () => {
                if (EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(MainMenuScenePath)) {
                    return;
                }
                string text = File.ReadAllText(MainMenuScenePath);
                if (RemovedItems.Any(item => text.Contains("m_Name: " + RowPrefix + item))) {
                    RemoveRows();
                    text = File.ReadAllText(MainMenuScenePath);
                }
                // Marker: the row of the last added item (re-run the menu item after adding more items)
                if (!text.Contains("m_Name: " + RowPrefix + "FireSnakePowerup")) {
                    Setup();
                }
            };
        }

        [MenuItem("Tools/MvLO/Powerups/Add Item Checkboxes To Room Menu")]
        public static void Setup() {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                Debug.LogWarning("[ItemToggles] Exit Play mode first.");
                return;
            }

            MonoScript itemToggleScript = AssetDatabase.FindAssets("ItemToggleChangeableRule t:MonoScript")
                .Select(g => AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(g)))
                .FirstOrDefault(s => s && s.GetClass() == typeof(ItemToggleChangeableRule));
            if (!itemToggleScript) {
                Debug.LogWarning("[ItemToggles] ItemToggleChangeableRule script not found (not compiled yet?).");
                return;
            }

            // All gamemodes and items, by Quantum guid
            Dictionary<AssetGuid, GamemodeAsset> gamemodes = AssetDatabase.FindAssets("t:GamemodeAsset")
                .Select(g => AssetDatabase.LoadAssetAtPath<GamemodeAsset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(a => a)
                .GroupBy(a => a.Guid).ToDictionary(g => g.Key, g => g.First());
            Dictionary<AssetGuid, CoinItemAsset> items = AssetDatabase.FindAssets("t:CoinItemAsset")
                .Select(g => AssetDatabase.LoadAssetAtPath<CoinItemAsset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(a => a)
                .GroupBy(a => a.Guid).ToDictionary(g => g.Key, g => g.First());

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
                    Debug.LogWarning("[ItemToggles] RulesGameSettingsPanel not found in the MainMenu scene.");
                    return;
                }

                // Template: the "Custom powerups" toggle row
                ToggleChangeableRule templateRule = panel.GetComponentsInChildren<ToggleChangeableRule>(true)
                    .FirstOrDefault(r => r.GetType() == typeof(ToggleChangeableRule) && r.ruleType == CommandChangeRules.Rules.CustomPowerupsEnabled);
                if (!templateRule) {
                    Debug.LogWarning("[ItemToggles] \"Custom powerups\" rule row not found.");
                    return;
                }
                GameObject templateRow = FindRow(panel, templateRule.gameObject);
                if (!templateRow.GetComponentInParent<ScrollRect>(true)) {
                    Debug.LogWarning("[ItemToggles] The rules list has no ScrollRect: the item rows may not fit on screen.");
                }

                SerializedObject panelSo = new(panel);
                SerializedProperty tabs = panelSo.FindProperty("tabs");
                Dictionary<AssetGuid, GameObject> rows = new();
                int created = 0;

                for (int t = 0; t < tabs.arraySize; t++) {
                    SerializedProperty tab = tabs.GetArrayElementAtIndex(t);
                    long gamemodeId = tab.FindPropertyRelative("Gamemode.Id.Value").longValue;
                    if (!gamemodes.TryGetValue(new AssetGuid(gamemodeId), out GamemodeAsset gamemode) || gamemode.AllCoinItems == null) {
                        continue;
                    }
                    SerializedProperty advanced = tab.FindPropertyRelative("AdvancedRules");

                    foreach (AssetRef<CoinItemAsset> itemRef in gamemode.AllCoinItems) {
                        if (!items.TryGetValue(itemRef.Id, out CoinItemAsset item) || string.IsNullOrEmpty(item.TranslationKey)) {
                            continue;
                        }
                        if (!rows.TryGetValue(item.Guid, out GameObject row)) {
                            Transform existing = templateRow.transform.parent.Find(RowPrefix + item.name);
                            if (existing) {
                                row = existing.gameObject;
                            } else {
                                row = CreateRow(templateRow, itemToggleScript, item);
                                created++;
                            }
                            rows[item.Guid] = row;
                        }
                        if (!Contains(advanced, row)) {
                            advanced.InsertArrayElementAtIndex(advanced.arraySize);
                            advanced.GetArrayElementAtIndex(advanced.arraySize - 1).objectReferenceValue = row;
                        }
                    }
                }

                panelSo.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"[ItemToggles] {rows.Count} item checkboxes in the advanced room rules ({created} new). MainMenu scene saved.");
            } finally {
                if (openedHere) {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        /// <summary>
        /// Deletes the checkbox rows of the removed items (RemovedItems) from the room menu, in every gamemode tab.
        /// </summary>
        [MenuItem("Tools/MvLO/Powerups/Remove Checkboxes Of Removed Items")]
        public static void RemoveRows() {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                Debug.LogWarning("[ItemToggles] Exit Play mode first.");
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
                    return;
                }
                HashSet<string> names = new(RemovedItems.Select(item => RowPrefix + item));
                List<GameObject> rows = panel.GetComponentsInChildren<Transform>(true)
                    .Where(t => names.Contains(t.name)).Select(t => t.gameObject).ToList();
                if (rows.Count == 0) {
                    return;
                }

                SerializedObject panelSo = new(panel);
                SerializedProperty tabs = panelSo.FindProperty("tabs");
                for (int t = 0; t < tabs.arraySize; t++) {
                    foreach (string listName in new[] { "NormalRules", "AdvancedRules" }) {
                        SerializedProperty list = tabs.GetArrayElementAtIndex(t).FindPropertyRelative(listName);
                        for (int i = list.arraySize - 1; i >= 0; i--) {
                            if (list.GetArrayElementAtIndex(i).objectReferenceValue is GameObject row && rows.Contains(row)) {
                                list.GetArrayElementAtIndex(i).objectReferenceValue = null;
                                list.DeleteArrayElementAtIndex(i);
                            }
                        }
                    }
                }
                panelSo.ApplyModifiedPropertiesWithoutUndo();
                foreach (GameObject row in rows) {
                    Object.DestroyImmediate(row);
                }
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"[ItemToggles] {rows.Count} checkbox row(s) of removed items deleted. MainMenu scene saved.");
            } finally {
                if (openedHere) {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        private static bool Contains(SerializedProperty list, Object o) {
            for (int i = 0; i < list.arraySize; i++) {
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == o) {
                    return true;
                }
            }
            return false;
        }

        // The row object referenced by the tabs: the rule itself or one of its parents.
        private static GameObject FindRow(RulesGameSettingsPanel panel, GameObject ruleObject) {
            SerializedProperty tabs = new SerializedObject(panel).FindProperty("tabs");
            for (Transform t = ruleObject.transform; t; t = t.parent) {
                for (int i = 0; i < tabs.arraySize; i++) {
                    foreach (string listName in new[] { "NormalRules", "AdvancedRules" }) {
                        SerializedProperty list = tabs.GetArrayElementAtIndex(i).FindPropertyRelative(listName);
                        if (list != null && Contains(list, t.gameObject)) {
                            return t.gameObject;
                        }
                    }
                }
            }
            return ruleObject;
        }

        private static GameObject CreateRow(GameObject templateRow, MonoScript itemToggleScript, CoinItemAsset item) {
            GameObject row = Object.Instantiate(templateRow, templateRow.transform.parent);
            row.name = RowPrefix + item.name;
            row.transform.SetAsLastSibling();

            // Same component, script swapped to ItemToggleChangeableRule: keeps every serialized reference
            // (label, arrows, sounds, canvas, navigation).
            ToggleChangeableRule toggle = row.GetComponentInChildren<ToggleChangeableRule>(true);
            GameObject ruleObject = toggle.gameObject;
            SerializedObject ruleSo = new(toggle);
            ruleSo.FindProperty("m_Script").objectReferenceValue = itemToggleScript;
            ruleSo.ApplyModifiedPropertiesWithoutUndo();

            ItemToggleChangeableRule itemRule = ruleObject.GetComponent<ItemToggleChangeableRule>();
            SerializedObject itemSo = new(itemRule);
            itemSo.FindProperty("ruleType").intValue = 0;
            itemSo.FindProperty("coinItem.Id.Value").longValue = item.Guid.Value;
            itemSo.ApplyModifiedPropertiesWithoutUndo();

            ChangeTextOnSelect description = row.GetComponentInChildren<ChangeTextOnSelect>(true);
            if (description) {
                SerializedObject descriptionSo = new(description);
                descriptionSo.FindProperty("translationKey").stringValue = DescriptionKey;
                descriptionSo.ApplyModifiedPropertiesWithoutUndo();
            }

            SelectablePromptLabel label = row.GetComponentInChildren<SelectablePromptLabel>(true);
            if (label) {
                SerializedObject labelSo = new(label);
                labelSo.FindProperty("translationKey").stringValue = item.TranslationKey;
                labelSo.ApplyModifiedPropertiesWithoutUndo();
                if (label.TryGetComponent(out TMPro.TMP_Text text)) {
                    text.text = item.name;
                }
            }
            return row;
        }
    }
}
