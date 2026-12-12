#if ENABLE_ADDRESSABLE
#nullable enable

using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Transition.Editor
{
    [CustomPropertyDrawer(typeof(SceneReference))]
    internal sealed class SceneReferenceDrawer : PropertyDrawer
    {
        // The Addressables drawer needs a non-null reference and edits it in place.
        // Give each field its own copy, since registrations can share a managed reference.
        internal sealed class ScenePicker : ScriptableObject
        {
            public AssetSceneReference Scene = null!;
        }

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var field = new PropertyField { label = preferredLabel ?? property.displayName };
            var root = new VisualElement();
            root.Add(field);
            root.RegisterCallback<AttachToPanelEvent, (SerializedObject, string, PropertyField)>(static (evt, state) =>
            {
                var (repository, path, input) = state;
                var element = (VisualElement)evt.currentTarget;
                using var scene = repository.FindProperty(path);
                if (scene == null)
                {
                    return;
                }
                var guid = ReadGuid(scene);
                var picker = ScriptableObject.CreateInstance<ScenePicker>();
                picker.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
                picker.Scene = new AssetSceneReference(guid);
                var serialized = new SerializedObject(picker);
                input.BindProperty(serialized.FindProperty(nameof(ScenePicker.Scene)));

                // Ignore delayed notifications for our own edits, but follow Undo and external changes.
                element.TrackPropertyValue(scene, current =>
                {
                    var value = ReadGuid(current);
                    if (value != guid)
                    {
                        guid = value;
                        picker.Scene = new AssetSceneReference(guid);
                        serialized.Update();
                    }
                });
                input.TrackSerializedObjectValue(serialized, _ =>
                {
                    if (picker.Scene.AssetGUID == guid)
                    {
                        return;
                    }
                    using var current = repository.FindProperty(path);
                    if (current != null && ReadGuid(current) == guid)
                    {
                        guid = picker.Scene.AssetGUID;
                        current.managedReferenceValue = string.IsNullOrEmpty(guid) ? null : new AssetSceneReference(guid);
                        repository.ApplyModifiedProperties();
                    }
                });
                element.RegisterCallbackOnce<DetachFromPanelEvent, (SerializedObject data, ScenePicker picker)>(static (e, args) =>
                {
                    ((VisualElement)e.currentTarget).Unbind();
                    args.data.Dispose();
                    Object.DestroyImmediate(args.picker);
                }, (serialized, picker));
            }, (property.serializedObject, property.propertyPath + "._scene", field));
            return root;

            static string ReadGuid(SerializedProperty scene) =>
                (scene.managedReferenceValue as AssetSceneReference)?.AssetGUID ?? string.Empty;
        }
    }
}
#endif
