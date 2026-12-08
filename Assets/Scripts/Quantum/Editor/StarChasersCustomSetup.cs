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

namespace NSMB.Quantum {
    /// <summary>
    /// "Star Chasers (Custom)" = Star Chasers with every added powerup and the fusion / upgrade rules.
    /// "Star Chasers (Classic)" = the original one: vanilla powerups only, no fusion / upgrade / stomp rules.
    /// This setup (run once, automatically when the editor loads):
    ///  - adds a rules tab for the Custom gamemode in the room menu (copy of the Star Chasers tab, with every rule);
    ///  - removes from the Classic tab the checkboxes of the added items and the fusion / upgrade / stomp rules.
    /// Also in Tools > MvLO > Star Chasers.
    /// </summary>
    [InitializeOnLoad]
    public static class StarChasersCustomSetup {

        private const string ClassicPath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/StarChasersGamemode.asset";
        private const string CustomPath = "Assets/QuantumUser/Resources/AssetObjects/Gamemodes/StarChasersCustomGamemode.asset";
        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";

        // Rules that only make sense with the added powerups (hidden in the Classic tab).
        private static readonly CommandChangeRules.Rules[] CustomOnlyRules = {
            CommandChangeRules.Rules.FusePowerups,
            CommandChangeRules.Rules.UpgradePowerups,
            CommandChangeRules.Rules.StompRemovesPowerup,
        };

        static StarChasersCustomSetup() {
            EditorApplication.delayCall += () => {
                if (EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(MainMenuScenePath)) {
                    return;
                }
                GamemodeAsset custom = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(CustomPath);
                if (custom && !File.ReadAllText(MainMenuScenePath).Contains("Value: " + custom.Guid.Value)) {
                    Setup();
                }
            };
        }

        [MenuItem("Tools/MvLO/Star Chasers/Setup Classic + Custom Tabs")]
        public static void Setup() {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                Debug.LogWarning("[Star Chasers] Exit Play mode first.");
                return;
            }
            GamemodeAsset classic = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(ClassicPath);
            GamemodeAsset custom = AssetDatabase.LoadAssetAtPath<GamemodeAsset>(CustomPath);
            if (!classic || !custom) {
                Debug.LogWarning("[Star Chasers] Gamemode assets not found.");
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
                    Debug.LogWarning("[Star Chasers] RulesGameSettingsPanel not found in the MainMenu scene.");
                    return;
                }

                SerializedObject panelSo = new(panel);
                SerializedProperty tabs = panelSo.FindProperty("tabs");
                int classicIndex = FindTab(tabs, classic.Guid.Value);
                if (classicIndex < 0) {
                    Debug.LogWarning("[Star Chasers] No Star Chasers tab in the rules menu.");
                    return;
                }

                // 1. Custom tab = copy of the current Star Chasers tab (every rule and item checkbox)
                if (FindTab(tabs, custom.Guid.Value) < 0) {
                    tabs.arraySize++;
                    SerializedProperty classicTab = tabs.GetArrayElementAtIndex(classicIndex);
                    SerializedProperty customTab = tabs.GetArrayElementAtIndex(tabs.arraySize - 1);
                    customTab.FindPropertyRelative("Gamemode.Id.Value").longValue = custom.Guid.Value;
                    CopyObjectList(classicTab.FindPropertyRelative("NormalRules"), customTab.FindPropertyRelative("NormalRules"));
                    CopyObjectList(classicTab.FindPropertyRelative("AdvancedRules"), customTab.FindPropertyRelative("AdvancedRules"));
                }

                // 2. Classic tab: vanilla items only, no fusion / upgrade / stomp rules
                HashSet<long> classicItems = new((classic.AllCoinItems ?? new AssetRef<CoinItemAsset>[0]).Select(i => i.Id.Value));
                int removed = 0;
                foreach (string listName in new[] { "NormalRules", "AdvancedRules" }) {
                    SerializedProperty list = tabs.GetArrayElementAtIndex(classicIndex).FindPropertyRelative(listName);
                    for (int i = list.arraySize - 1; i >= 0; i--) {
                        if (list.GetArrayElementAtIndex(i).objectReferenceValue is GameObject row && IsCustomOnly(row, classicItems)) {
                            list.GetArrayElementAtIndex(i).objectReferenceValue = null;
                            list.DeleteArrayElementAtIndex(i);
                            removed++;
                        }
                    }
                }

                panelSo.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"[Star Chasers] Custom tab ready, {removed} custom rule(s) removed from the Classic tab. MainMenu scene saved.");
            } finally {
                if (openedHere) {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        private static bool IsCustomOnly(GameObject row, HashSet<long> classicItems) {
            ItemToggleChangeableRule itemRule = row.GetComponentInChildren<ItemToggleChangeableRule>(true);
            if (itemRule) {
                long itemId = new SerializedObject(itemRule).FindProperty("coinItem.Id.Value").longValue;
                return !classicItems.Contains(itemId);
            }
            ChangeableRule rule = row.GetComponentInChildren<ChangeableRule>(true);
            return rule && CustomOnlyRules.Contains(rule.ruleType);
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
