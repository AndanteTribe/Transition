#nullable enable

using UnityEditor;
using UnityEditor.UIElements;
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
            foreach (var message in ContentDirectorySceneRepositoryValidator.Validate(repository))
            {
                warnings.Add(new HelpBox(message, HelpBoxMessageType.Warning));
            }
        }
    }
}
