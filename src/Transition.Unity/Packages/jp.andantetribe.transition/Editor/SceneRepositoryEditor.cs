#nullable enable

using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Transition.Editor
{
    [CustomEditor(typeof(SceneRepository<,>), true)]
    [CanEditMultipleObjects]
    internal class SceneRepositoryEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);
            if (Array.Exists(targets, static repository => !SupportsPopups(repository.GetType())))
            {
                var popups = root.Query<PropertyField>().Where(static field => field.bindingPath == "_popups").First();
                popups?.RemoveFromHierarchy();
            }
            return root;
        }

        private static bool SupportsPopups(Type repositoryType)
        {
            for (var type = repositoryType; type != null; type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SceneRepository<,>))
                {
                    return type.GetGenericArguments()[1] != typeof(SceneRepository.DefaultPopupKind);
                }
            }
            return false;
        }
    }
}
