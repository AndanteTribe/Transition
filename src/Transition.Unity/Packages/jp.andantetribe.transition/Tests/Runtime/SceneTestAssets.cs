#if UNITY_EDITOR
#nullable enable

using System;
using UnityEditor;
using UnityEngine;
#if ENABLE_ADDRESSABLE
using UnityEngine.AddressableAssets;
#endif

namespace Transition.Tests
{
    public enum SceneKind { Title, Game, Empty, Other, Unknown }
    public enum PopupKind { Menu, Dialog, Unknown }

    public sealed class ContentWithoutPopups : ContentDirectorySceneRepository<SceneKind> { }
#if ENABLE_ADDRESSABLE
    public sealed class AddressableWithoutPopups : AddressableSceneRepository<SceneKind> { }
#endif

    public static class SceneTestAssets
    {
        private const string Template = "Packages/jp.andantetribe.transition/Tests/Runtime/Empty.unity";
        public static string Folder { get; private set; } = "";
        public static string Path(string name) => $"{Folder}/{name}.unity";
        public static GUID Guid(string name) => AssetDatabase.GUIDFromAssetPath(Path(name));

        public static ScriptableObject CreateEmpty(Type type)
        {
            var repository = ScriptableObject.CreateInstance(type);
            // Start from deserialized empty dictionaries, as when opening an existing repository asset.
            JsonUtility.FromJsonOverwrite("{\"_scenes\":[],\"_popups\":[]}", repository);
            return repository;
        }

        public static void Setup()
        {
            Folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", $"TransitionTests_{System.Guid.NewGuid():N}"));
            try
            {
                foreach (var name in new[] { "Shared", "Title", "Menu", "Map", "HUD", "Popup" })
                {
                    if (!AssetDatabase.CopyAsset(Template, Path(name)))
                    {
                        throw new InvalidOperationException($"Cannot create test scene {name}.");
                    }
                }
            }
            catch
            {
                Cleanup();
                throw;
            }
        }

        public static void Cleanup()
        {
            if (Folder.StartsWith("Assets/TransitionTests_", StringComparison.Ordinal))
            {
                AssetDatabase.DeleteAsset(Folder);
            }
            Folder = "";
        }

#if ENABLE_ADDRESSABLE
        public static AssetReference Reference(GUID guid) => new AssetSceneReference(guid.ToString());
#endif

        public static SerializedProperty Add(SerializedObject repository, SceneKind kind, params GUID[] scenes)
        {
            var ids = AddEntry(repository, "_scenes", (int)kind);
            ids.arraySize = scenes.Length;
            for (var i = 0; i < scenes.Length; i++)
            {
                Assign(ids.GetArrayElementAtIndex(i), scenes[i]);
            }
            return ids;
        }

        public static void Add(SerializedObject repository, PopupKind kind, GUID scene) =>
            Assign(AddEntry(repository, "_popups", (int)kind), scene);

        public static SerializedProperty AddEntry(SerializedObject repository, string field, int key)
        {
            var dictionary = repository.FindProperty(field);
            var index = dictionary.arraySize;
            dictionary.arraySize = index + 1;
            var entry = dictionary.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative("key").intValue = key;
            return entry.FindPropertyRelative("value");
        }

        public static void Assign(SerializedProperty id, GUID guid)
        {
#if ENABLE_ADDRESSABLE
            if (id.FindPropertyRelative("_scene") is { } reference)
            {
                reference.managedReferenceValue = guid == default ? null : Reference(guid);
                return;
            }
#endif
            id.FindPropertyRelative("m_SceneGUID").guidValue = guid;
        }
    }
}
#endif
