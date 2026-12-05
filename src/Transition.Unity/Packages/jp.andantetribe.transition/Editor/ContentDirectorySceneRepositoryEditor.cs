#nullable enable

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Transition.Editor
{
    [CustomEditor(typeof(ContentDirectorySceneRepository<,>), true)]
    internal sealed class ContentDirectorySceneRepositoryEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);
            var warnings = new VisualElement();
            root.Add(warnings);
            RefreshWarnings(serializedObject, warnings);
            root.TrackSerializedObjectValue(serializedObject, obj => RefreshWarnings(obj, warnings));
            return root;
        }

        private static void RefreshWarnings(SerializedObject repository, VisualElement warnings)
        {
            warnings.Clear();
            var scenes = repository.FindProperty("_scenes");
            var firstIndex = new Dictionary<GUID, int>();
            for (var i = 0; i < scenes.arraySize; i++)
            {
                firstIndex.Clear();
                var entry = scenes.GetArrayElementAtIndex(i);
                var ids = entry.FindPropertyRelative("value");
                for (var j = 0; j < ids.arraySize; j++)
                {
                    var guid = ids.GetArrayElementAtIndex(j).FindPropertyRelative("m_SceneGUID").guidValue;
                    if (guid == default || firstIndex.TryAdd(guid, j))
                    {
                        continue;
                    }

                    var kind = GetKindName(entry);
                    warnings.Add(new HelpBox($"{kind}: Elements {firstIndex[guid]} and {j} reference the same scene.", HelpBoxMessageType.Warning));
                }
            }

            var popups = repository.FindProperty("_popups");
            firstIndex.Clear();
            for (var i = 0; i < popups.arraySize; i++)
            {
                var entry = popups.GetArrayElementAtIndex(i);
                var guid = entry.FindPropertyRelative("value").FindPropertyRelative("m_SceneGUID").guidValue;
                if (guid == default || firstIndex.TryAdd(guid, i))
                {
                    continue;
                }

                var first = popups.GetArrayElementAtIndex(firstIndex[guid]);
                warnings.Add(new HelpBox($"Popups {GetKindName(first)} and {GetKindName(entry)} reference the same scene.", HelpBoxMessageType.Warning));
            }
        }

        private static string GetKindName(SerializedProperty entry)
        {
            var key = entry.FindPropertyRelative("key");
            return key.enumValueIndex >= 0 ? key.enumDisplayNames[key.enumValueIndex] : key.intValue.ToString();
        }
    }
}
