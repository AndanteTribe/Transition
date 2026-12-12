#nullable enable

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Transition.Editor
{
    internal static class SceneRepositoryValidator
    {
        internal static IReadOnlyList<string> Validate(SerializedObject repository, Func<SerializedProperty, GUID> getGuid)
        {
            var warnings = new List<string>();
            var playerScenes = new HashSet<GUID>();
            foreach (var scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled)
                {
                    playerScenes.Add(scene.guid);
                }
            }
            var scenes = repository.FindProperty("_scenes");
            var firstSceneEntry = new Dictionary<GUID, int>();
            var firstIndex = new Dictionary<GUID, int>();
            for (var i = 0; i < scenes.arraySize; i++)
            {
                firstIndex.Clear();
                var entry = scenes.GetArrayElementAtIndex(i);
                var ids = entry.FindPropertyRelative("value");
                for (var j = 0; j < ids.arraySize; j++)
                {
                    var guid = getGuid(ids.GetArrayElementAtIndex(j));
                    if (guid == default)
                    {
                        warnings.Add($"{GetKindName(entry)}: Element {j} has no scene assigned.");
                        continue;
                    }
                    if (AssetDatabase.GetMainAssetTypeFromGUID(guid) != typeof(SceneAsset))
                    {
                        warnings.Add($"{GetKindName(entry)}: Element {j} does not reference an existing scene asset (GUID: {guid}).");
                    }
                    if (playerScenes.Contains(guid))
                    {
                        warnings.Add($"{GetKindName(entry)}: Remove element {j}; this scene is already included in the Player's Scene List.");
                    }
                    _ = firstSceneEntry.TryAdd(guid, i);
                    if (firstIndex.TryAdd(guid, j))
                    {
                        continue;
                    }

                    var kind = GetKindName(entry);
                    warnings.Add($"{kind}: Elements {firstIndex[guid]} and {j} reference the same scene.");
                }
            }

            var popups = repository.FindProperty("_popups");
            firstIndex.Clear();
            for (var i = 0; i < popups.arraySize; i++)
            {
                var entry = popups.GetArrayElementAtIndex(i);
                var guid = getGuid(entry.FindPropertyRelative("value"));
                if (guid == default)
                {
                    warnings.Add($"Popup {GetKindName(entry)} has no scene assigned.");
                    continue;
                }
                if (AssetDatabase.GetMainAssetTypeFromGUID(guid) != typeof(SceneAsset))
                {
                    warnings.Add($"Popup {GetKindName(entry)} does not reference an existing scene asset (GUID: {guid}).");
                }
                if (playerScenes.Contains(guid))
                {
                    warnings.Add($"Remove the scene registered for popup {GetKindName(entry)}; this scene is already included in the Player's Scene List.");
                }
                if (firstSceneEntry.TryGetValue(guid, out var sceneIndex))
                {
                    var sceneKind = GetKindName(scenes.GetArrayElementAtIndex(sceneIndex));
                    warnings.Add($"Popup {GetKindName(entry)} references a scene also registered in {sceneKind}.");
                }
                if (firstIndex.TryAdd(guid, i))
                {
                    continue;
                }

                var first = popups.GetArrayElementAtIndex(firstIndex[guid]);
                warnings.Add($"Popups {GetKindName(first)} and {GetKindName(entry)} reference the same scene.");
            }
            return warnings;
        }

        private static string GetKindName(SerializedProperty entry)
        {
            var key = entry.FindPropertyRelative("key");
            return key.enumValueIndex >= 0 ? key.enumDisplayNames[key.enumValueIndex] : key.intValue.ToString();
        }
    }
}
