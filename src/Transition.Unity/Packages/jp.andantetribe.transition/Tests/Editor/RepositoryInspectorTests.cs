#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Transition.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static Transition.Tests.SceneTestAssets;
using Object = UnityEngine.Object;
#if ENABLE_ADDRESSABLE
using UnityEngine.AddressableAssets;
#endif

namespace Transition.Tests
{
    [TestFixture(typeof(ContentRepository))]
#if ENABLE_ADDRESSABLE
    [TestFixture(typeof(AddressableRepository))]
#endif
    public sealed class RepositoryInspectorTests
    {
        private readonly Type _type;
        private ScriptableObject _repository = null!;
        private SerializedObject _serialized = null!;

        public RepositoryInspectorTests(Type type) => _type = type;

        [OneTimeSetUp]
        public void CreateScenes() => SceneTestAssets.Setup();

        [OneTimeTearDown]
        public void DeleteScenes() => SceneTestAssets.Cleanup();

        [SetUp]
        public void SetUp()
        {
            _repository = CreateEmpty(_type);
            _serialized = new SerializedObject(_repository);
        }

        [TearDown]
        public void TearDown()
        {
            _serialized.Dispose();
            Object.DestroyImmediate(_repository);
        }

        private IReadOnlyList<string> Validate()
        {
            _serialized.ApplyModifiedPropertiesWithoutUndo();
#if ENABLE_ADDRESSABLE
            if (_repository is AddressableRepository addressable)
            {
                return AddressableSceneRepositoryValidator.Validate(addressable);
            }
#endif
            return ContentDirectorySceneRepositoryValidator.Validate((ContentRepository)_repository);
        }

        [Test]
        public void DifferentKindsCanShareScenesAndEmptyKindsAreValid()
        {
            Add(_serialized, SceneKind.Title, Guid("Title"), Guid("Shared"));
            Add(_serialized, SceneKind.Game, Guid("Shared"), Guid("Map"));
            Add(_serialized, SceneKind.Empty);
            Add(_serialized, PopupKind.Menu, Guid("Popup"));
            Assert.That(Validate(), Is.Empty);
        }

        [Test]
        public void DuplicateWarningsIdentifyTheOriginalRegistration()
        {
            Add(_serialized, SceneKind.Title, Guid("Shared"), Guid("Title"), Guid("Shared"));
            Add(_serialized, SceneKind.Game, Guid("Shared"));
            Add(_serialized, PopupKind.Menu, Guid("Title"));
            Add(_serialized, PopupKind.Dialog, Guid("Title"));
            CollectionAssert.AreEquivalent(new[]
            {
                "Title: Elements 0 and 2 reference the same scene.",
                "Popup Menu references a scene also registered in Title.",
                "Popup Dialog references a scene also registered in Title.",
                "Popups Menu and Dialog reference the same scene."
            }, Validate());
        }

        [Test]
        public void MissingAndDeletedReferencesAreDistinguishedForScenesAndPopups()
        {
            var missing = GUID.Generate();
            var other = GUID.Generate();
            Add(_serialized, SceneKind.Title, default, missing);
            Add(_serialized, PopupKind.Menu, default);
            Add(_serialized, PopupKind.Dialog, other);
            CollectionAssert.AreEquivalent(new[]
            {
                "Title: Element 0 has no scene assigned.",
                $"Title: Element 1 does not reference an existing scene asset (GUID: {missing}).",
                "Popup Menu has no scene assigned.",
                $"Popup Dialog does not reference an existing scene asset (GUID: {other})."
            }, Validate());
        }

        [Test]
        public void ChangingTheBuildListInvalidatesOnlyEnabledScenes()
        {
            Add(_serialized, SceneKind.Title, Guid("Title"), Guid("Shared"));
            Add(_serialized, PopupKind.Menu, Guid("Popup"));
            var original = EditorBuildSettings.scenes;
            try
            {
                EditorBuildSettings.scenes = new[]
                {
                    new EditorBuildSettingsScene(Path("Title"), true),
                    new EditorBuildSettingsScene(Path("Shared"), false),
                    new EditorBuildSettingsScene(Path("Popup"), true)
                };
                var warnings = Validate();
                Assert.That(warnings, Has.Count.EqualTo(2));
                Assert.That(warnings, Has.Some.Contains("Title: Remove element 0"));
                Assert.That(warnings, Has.Some.Contains("popup Menu"));
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
            Assert.That(Validate(), Is.Empty);
        }

        [Test]
        public void InspectorShowsEachWarningAndBothRegistrationLists()
        {
            Add(_serialized, SceneKind.Title, Guid("Title"), default);
            Add(_serialized, PopupKind.Dialog, default);
            var warnings = Validate();
            Assert.That(warnings, Has.Count.EqualTo(2));
            var editor = UnityEditor.Editor.CreateEditor(_repository);
            try
            {
                var root = editor.CreateInspectorGUI();
                var paths = root.Query<PropertyField>().ToList().Select(field => field.bindingPath);
                Assert.That(paths, Does.Contain("_scenes").And.Contain("_popups").And.Contain("_setActiveScene"));
                Assert.That(_serialized.FindProperty("_setActiveScene").boolValue, Is.True);
                var boxes = root.Query<HelpBox>().ToList();
                Assert.That(boxes.All(box => box.messageType == HelpBoxMessageType.Warning));
                CollectionAssert.AreEquivalent(warnings, boxes.Select(box => box.text));
            }
            finally
            {
                Object.DestroyImmediate(editor);
            }
        }

        [UnityTest]
        public IEnumerator BoundInspectorClearsWarningsWhenTheRegistrationIsFixed()
        {
            Add(_serialized, SceneKind.Title, default(GUID));
            _serialized.ApplyModifiedPropertiesWithoutUndo();
            var editor = UnityEditor.Editor.CreateEditor(_repository);
            var window = ScriptableObject.CreateInstance<InspectorHost>();
            try
            {
                var root = editor.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.ShowUtility();
                root.Bind(editor.serializedObject);
                yield return null;
                var warning = root.Query<HelpBox>().ToList().Single(box => box.text.Contains("no scene assigned"));
                var ids = _serialized.FindProperty("_scenes").GetArrayElementAtIndex(0).FindPropertyRelative("value");
                Assign(ids.GetArrayElementAtIndex(0), Guid("Title"));
                _serialized.ApplyModifiedPropertiesWithoutUndo();
                var deadline = EditorApplication.timeSinceStartup + 3;
                while (warning.parent != null && EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                }
                Assert.That(root.Query<HelpBox>().ToList().Select(box => box.text), Does.Not.Contain(warning.text));
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(editor);
            }
        }

        private sealed class InspectorHost : EditorWindow { }
    }

    public sealed class RepositoryWithoutPopupsTests
    {
        [TestCase(typeof(ContentWithoutPopups))]
#if ENABLE_ADDRESSABLE
        [TestCase(typeof(AddressableWithoutPopups))]
#endif
        public void InspectorHidesOnlyPopups(Type type)
        {
            var repository = CreateEmpty(type);
            var editor = UnityEditor.Editor.CreateEditor(repository);
            try
            {
                var fields = editor.CreateInspectorGUI().Query<PropertyField>().ToList();
                var paths = fields.Select(field => field.bindingPath);
                Assert.That(paths, Does.Contain("_scenes").And.Contain("_setActiveScene").And.Not.Contain("_popups"));
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(repository);
            }
        }
    }

#if ENABLE_ADDRESSABLE
    public sealed class AddressableReferenceTests
    {
        [OneTimeSetUp]
        public void CreateScenes() => SceneTestAssets.Setup();

        [OneTimeTearDown]
        public void DeleteScenes() => SceneTestAssets.Cleanup();

        [Test]
        public void NewRepositoryTreatsMissingDictionariesAsUnregisteredKeys()
        {
            var repository = ScriptableObject.CreateInstance<AddressableRepository>();
            try
            {
                var controller = new SceneController<SceneKind, PopupKind>(repository);
                var scene = Assert.Throws<ArgumentException>(() => controller.LoadAsync(SceneKind.Title, default).GetAwaiter().GetResult());
                Assert.That(scene.ParamName, Is.EqualTo("next"));
                Assert.That(controller.CurrentScene, Is.Null);
                var popup = Assert.Throws<ArgumentException>(() => { _ = repository.LoadAsync(PopupKind.Menu); });
                Assert.That(popup.ParamName, Is.EqualTo("kind"));
            }
            finally
            {
                Object.DestroyImmediate(repository);
            }
        }

        [Test]
        public void NewlyCreatedAssetsCanBeInspectedBeforeAnyRegistrations()
        {
            for (var i = 0; i < 2; i++)
            {
                var repository = ScriptableObject.CreateInstance<AddressableRepository>();
                var path = $"{Folder}/Repository{i}.asset";
                AssetDatabase.CreateAsset(repository, path);
                var asset = AssetDatabase.LoadAssetAtPath<AddressableRepository>(path);
                Assert.That(asset, Is.Not.Null);
                var editor = UnityEditor.Editor.CreateEditor(asset);
                try
                {
                    Assert.That(editor.CreateInspectorGUI().Query<HelpBox>().ToList(), Is.Empty);
                }
                finally
                {
                    Object.DestroyImmediate(editor);
                }
            }
        }

        [UnityTest]
        public IEnumerator NewArrayElementExposesAnEditableSceneReference()
        {
            var repository = CreateEmpty(typeof(AddressableRepository));
            try
            {
                using var serialized = new SerializedObject(repository);
                var ids = Add(serialized, SceneKind.Title);
                ids.arraySize = 1;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                serialized.Update();
                var element = ids.GetArrayElementAtIndex(0);
                Assert.That(element.boxedValue.ToString(), Is.Empty);
                yield return Pick(element, "Title");
                Assert.That(AddressableSceneRepositoryValidator.Validate((AddressableRepository)repository), Is.Empty);
                yield return Pick(element, null);
                Assert.That(element.FindPropertyRelative("_scene").managedReferenceValue, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(repository);
            }
        }

        [Test]
        public void ScenePickerRejectsNonScenesDeletedScenesAndEnabledPlayerScenes()
        {
            var reference = Reference(Guid("Title"));
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(Path("Title"));
            var original = EditorBuildSettings.scenes;
            try
            {
                Assert.That(reference.ValidateAsset(scene), Is.True);
                Assert.That(reference.ValidateAsset("Assets"), Is.False);
                Assert.That(reference.ValidateAsset(Path("Missing")), Is.False);
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Path("Title"), true) };
                Assert.That(reference.ValidateAsset(scene), Is.False);
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Path("Title"), false) };
                Assert.That(reference.ValidateAsset(Path("Title")), Is.True);
            }
            finally
            {
                EditorBuildSettings.scenes = original;
            }
        }

        [Test]
        public void SerializedCopySharesGuidsButEditingOneRegistrationKeepsTheOther()
        {
            var source = (AddressableRepository)CreateEmpty(typeof(AddressableRepository));
            AddressableRepository? copy = null;
            try
            {
                using var serialized = new SerializedObject(source);
                Add(serialized, SceneKind.Title, Guid("Shared"));
                Add(serialized, SceneKind.Game, Guid("Shared"));
                serialized.ApplyModifiedPropertiesWithoutUndo();
                copy = Object.Instantiate(source);
                using var loaded = new SerializedObject(copy);
                var scenes = loaded.FindProperty("_scenes");
                SerializedProperty SceneAt(int index) => scenes.GetArrayElementAtIndex(index)
                    .FindPropertyRelative("value").GetArrayElementAtIndex(0);
                AssetReference Read(int index) => (AssetReference)SceneAt(index).FindPropertyRelative("_scene").managedReferenceValue;
                Assert.That(Read(0), Is.SameAs(Read(1)));
                Assert.That(Read(0).Equals((object)Reference(Guid("Shared"))), Is.True);
                Assert.That(Read(0).Equals((object)Reference(Guid("Map"))), Is.False);
                Assign(SceneAt(0), Guid("Map"));
                loaded.ApplyModifiedPropertiesWithoutUndo();
                loaded.Update();
                Assert.That(Read(0).AssetGUID, Is.EqualTo(Guid("Map").ToString()));
                Assert.That(Read(1).AssetGUID, Is.EqualTo(Guid("Shared").ToString()),
                    "Changing Title to Map also changed Game's scene.");
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(source);
            }
        }

        [UnityTest]
        public IEnumerator PickerEditsOnlyTheSelectedRegistrationAndRestoresSharingOnUndo()
        {
            var repository = (AddressableRepository)CreateEmpty(typeof(AddressableRepository));
            var path = $"{Folder}/Shared.asset";
            AssetDatabase.CreateAsset(repository, path);
            using (var serialized = new SerializedObject(repository))
            {
                Add(serialized, SceneKind.Title, Guid("Shared"));
                Add(serialized, SceneKind.Game, Guid("Shared"));
                Add(serialized, PopupKind.Menu, Guid("Shared"));
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(repository);
            Resources.UnloadAsset(repository);
            repository = AssetDatabase.LoadAssetAtPath<AddressableRepository>(path);
            using var loaded = new SerializedObject(repository);
            SerializedProperty SceneAt(int index) => loaded.FindProperty("_scenes").GetArrayElementAtIndex(index)
                .FindPropertyRelative("value").GetArrayElementAtIndex(0);
            SerializedProperty Popup() => loaded.FindProperty("_popups").GetArrayElementAtIndex(0).FindPropertyRelative("value");
            static AssetReference Read(SerializedProperty row) => (AssetReference)row.FindPropertyRelative("_scene").managedReferenceValue;

            Assert.That(Read(SceneAt(0)), Is.SameAs(Read(SceneAt(1))));
            Assert.That(Read(Popup()), Is.SameAs(Read(SceneAt(1))));
            yield return Pick(SceneAt(0), "Map");
            Assert.That(Read(SceneAt(1)).AssetGUID, Is.EqualTo(Guid("Shared").ToString()));
            Assert.That(Read(Popup()), Is.SameAs(Read(SceneAt(1))));
            Undo.PerformUndo();
            loaded.Update();
            Assert.That(Read(SceneAt(0)), Is.SameAs(Read(SceneAt(1))));
            Undo.PerformRedo();
            loaded.Update();
            Assert.That(Read(SceneAt(0)).AssetGUID, Is.EqualTo(Guid("Map").ToString()));
            yield return Pick(Popup(), "Popup");
            Assert.That(Read(SceneAt(1)).AssetGUID, Is.EqualTo(Guid("Shared").ToString()));
            yield return Pick(SceneAt(0), "Shared");
            AssetDatabase.SaveAssetIfDirty(repository);
            loaded.Update();
            Assert.That(Read(SceneAt(0)), Is.SameAs(Read(SceneAt(1))));
            Assert.That(Read(Popup()).AssetGUID, Is.EqualTo(Guid("Popup").ToString()));
        }

        private sealed class PickerHost : EditorWindow { }

        private static IEnumerator Pick(SerializedProperty element, string? name)
        {
            var existing = Resources.FindObjectsOfTypeAll<SceneReferenceDrawer.ScenePicker>();
            var window = ScriptableObject.CreateInstance<PickerHost>();
            try
            {
                var scene = element.FindPropertyRelative("_scene");
                var original = scene.managedReferenceValue as AssetReference;
                var field = new PropertyField(element);
                window.rootVisualElement.Add(field);
                window.ShowUtility();
                field.Bind(element.serializedObject);
                yield return null;
                var picker = Resources.FindObjectsOfTypeAll<SceneReferenceDrawer.ScenePicker>().Except(existing).Single();
                using var serialized = new SerializedObject(picker);
                var input = serialized.FindProperty(nameof(picker.Scene));
                Assert.That(field.Query<PropertyField>().Where(f => f.bindingPath == input.propertyPath).First().enabledInHierarchy, Is.True);
                var reference = (AssetReference)input.boxedValue;
                Assert.That(reference, Is.Not.Null.And.Not.SameAs(original));
                Assert.That(reference.AssetGUID, Is.EqualTo(original?.AssetGUID ?? string.Empty));
                Assert.That(reference.ValidateAsset("Assets"), Is.False);
                Assert.That(scene.managedReferenceValue, Is.SameAs(original));

                // Write the selection as AssetReferenceDrawer does, without changing the project's Addressables groups.
                Undo.IncrementCurrentGroup();
                var asset = name == null ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(Path(name));
                Assert.That(reference.SetEditorAsset(asset), Is.True);
                input.boxedValue = reference;
                serialized.ApplyModifiedProperties();
                window.Repaint();
                var expected = name == null ? null : Guid(name).ToString();
                var deadline = EditorApplication.timeSinceStartup + 3;
                while ((scene.managedReferenceValue as AssetReference)?.AssetGUID != expected && EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                }
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                Assert.That((scene.managedReferenceValue as AssetReference)?.AssetGUID, Is.EqualTo(expected));
                field.RemoveFromHierarchy();
                Assert.That(picker == null, Is.True);
            }
            finally
            {
                window.Close();
            }
        }
    }
#endif
}