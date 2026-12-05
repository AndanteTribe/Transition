#nullable enable

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Transition.Editor
{
    public static class ContentDirectorySceneRepositoryValidator
    {
        /// <summary>
        /// Returns registration warnings for this repository, or an empty list if none are found.
        /// </summary>
        public static IReadOnlyList<string> Validate<TSceneKind, TPopupKind>(ContentDirectorySceneRepository<TSceneKind, TPopupKind> repository)
            where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
        {
            using var serialized = new SerializedObject(repository);
            return Validate(serialized);
        }

        internal static IReadOnlyList<string> Validate(SerializedObject repository)
        {
            var warnings = new List<string>();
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
                    var guid = ids.GetArrayElementAtIndex(j).FindPropertyRelative("m_SceneGUID").guidValue;
                    if (guid == default)
                    {
                        warnings.Add($"{GetKindName(entry)}: Element {j} has no scene assigned.");
                        continue;
                    }
                    if (AssetDatabase.GetMainAssetTypeFromGUID(guid) != typeof(SceneAsset))
                    {
                        warnings.Add($"{GetKindName(entry)}: Element {j} does not reference an existing scene asset (GUID: {guid}).");
                    }
                    firstSceneEntry.TryAdd(guid, i);
                    if (firstIndex.TryAdd(guid, j))
                    {
                        continue;
                    }

                    var kind = GetKindName(entry);
                    warnings.Add($"{kind}: Elements {firstIndex[guid]} and {j} reference the same scene.");
                }
            }

            if (!SupportsPopups(repository.targetObject.GetType()))
            {
                return warnings;
            }

            var popups = repository.FindProperty("_popups");
            firstIndex.Clear();
            for (var i = 0; i < popups.arraySize; i++)
            {
                var entry = popups.GetArrayElementAtIndex(i);
                var guid = entry.FindPropertyRelative("value").FindPropertyRelative("m_SceneGUID").guidValue;
                if (guid == default)
                {
                    warnings.Add($"Popup {GetKindName(entry)} has no scene assigned.");
                    continue;
                }
                if (AssetDatabase.GetMainAssetTypeFromGUID(guid) != typeof(SceneAsset))
                {
                    warnings.Add($"Popup {GetKindName(entry)} does not reference an existing scene asset (GUID: {guid}).");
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

        internal static bool SupportsPopups(Type repositoryType)
        {
            for (Type? type = repositoryType; type != null; type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ContentDirectorySceneRepository<>))
                {
                    return false;
                }
            }
            return true;
        }

        private static string GetKindName(SerializedProperty entry)
        {
            var key = entry.FindPropertyRelative("key");
            return key.enumValueIndex >= 0 ? key.enumDisplayNames[key.enumValueIndex] : key.intValue.ToString();
        }
    }
}
