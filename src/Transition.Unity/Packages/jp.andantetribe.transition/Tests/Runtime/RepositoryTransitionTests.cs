#if UNITY_EDITOR
#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using static Transition.Tests.SceneTestAssets;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace Transition.Tests
{
    public sealed class ContentDirectoryTests : RepositoryTransitionTests
    {
        protected override SceneRepository<SceneKind, PopupKind> CreateRepository() =>
            (ContentRepository)CreateEmpty(typeof(ContentRepository));

        [UnityTest]
        public IEnumerator DeletedSceneFailsAfterFirstLoadAndLeavesNoPendingScenes() => UniTask.ToCoroutine(async () =>
        {
            using var serialized = new SerializedObject(Repository);
            var missing = GUID.Generate();
            Add(serialized, SceneKind.Unknown, Guid("Title"), missing);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            LogAssert.Expect(LogType.Error, $"Couldn't resolve LoadableSceneId with GUID. Error: {missing}");
            var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Unknown, default));
            Assert.That(error, Is.InstanceOf<InvalidOperationException>());
            Assert.That(error.Message, Does.Contain("did not start"));
            AssertState(null);
            await Controller.LoadAsync(SceneKind.Title, default);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
        });
    }

    // Both backends must preserve actual scene instances, not just the same set of names.
    public abstract class RepositoryTransitionTests
    {
        protected SceneRepository<SceneKind, PopupKind> Repository = null!;
        protected SceneController<SceneKind, PopupKind> Controller = null!;
        private readonly List<string> _activated = new();

        protected abstract SceneRepository<SceneKind, PopupKind> CreateRepository();

        [OneTimeSetUp]
        public void CreateScenes() => SceneTestAssets.Setup();

        [OneTimeTearDown]
        public void DeleteScenes() => SceneTestAssets.Cleanup();

        [SetUp]
        public void SetUp()
        {
            var template = CreateRepository();
            try
            {
                using var serialized = new SerializedObject(template);
                Add(serialized, SceneKind.Title, Guid("Title"), Guid("Shared"), Guid("Menu"));
                Add(serialized, SceneKind.Game, Guid("Map"), Guid("Shared"), Guid("HUD"));
                Add(serialized, SceneKind.Other, Guid("Shared"));
                Add(serialized, SceneKind.SharedFirst, Guid("Shared"), Guid("Map"));
                Add(serialized, SceneKind.Empty);
                Add(serialized, PopupKind.Menu, Guid("Popup"));
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Repository = Object.Instantiate(template);
            }
            finally
            {
                Object.DestroyImmediate(template);
            }
            Controller = new SceneController<SceneKind, PopupKind>(Repository);
            _activated.Clear();
            SceneManager.sceneLoaded += OnLoaded;
        }

        private void OnLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path == Path(scene.name))
            {
                _activated.Add(scene.name);
            }
        }

        [UnityTearDown]
        public IEnumerator TearDown() => UniTask.ToCoroutine(async () =>
        {
            SceneManager.sceneLoaded -= OnLoaded;
            try
            {
                await Controller.UnloadAllAsync(default);
            }
            finally
            {
                foreach (var scene in LoadedScenes())
                {
                    if (scene.isLoaded)
                    {
                        await SceneManager.UnloadSceneAsync(scene);
                    }
                }
                Object.DestroyImmediate(Repository);
            }
        });

        protected static Scene Find(string name) => SceneManager.GetSceneByPath(Path(name));

        private static Scene[] LoadedScenes() => Enumerable.Range(0, SceneManager.sceneCount)
            .Select(SceneManager.GetSceneAt).Where(scene => scene.path == Path(scene.name)).ToArray();

        protected void AssertState(SceneKind? current, params string[] names)
        {
            Assert.That(Controller.CurrentScene, Is.EqualTo(current));
            var scenes = LoadedScenes();
            CollectionAssert.AreEquivalent(names, scenes.Select(scene => scene.name));
            Assert.That(scenes.All(scene => scene.isLoaded), Is.True, "A scene is still awaiting activation or unloading.");
        }

        protected static async UniTask<Exception> ObserveFailure(UniTask operation)
        {
            try
            {
                await operation;
            }
            catch (Exception error)
            {
                return error;
            }
            throw new AssertionException("The operation unexpectedly succeeded.");
        }

        [UnityTest]
        public IEnumerator CancelAtRepositoryEntryDoesNotStartAnyLoadOrUnload() => UniTask.ToCoroutine(async () =>
        {
            // Cancel after the controller has acquired its slot but before the backend issues its first operation.
            var boundary = ScriptableObject.CreateInstance<CancelOnEntry>();
            boundary.Backend = Repository;
            Controller = new SceneController<SceneKind, PopupKind>(boundary);
            try
            {
                using var initial = new CancellationTokenSource();
                boundary.BeforeLoad = initial.Cancel;
                Assert.That(await Controller.LoadAsync(SceneKind.Title, initial.Token).SuppressCancellationThrow(), Is.True);
                AssertState(null);
                Assert.That(_activated, Is.Empty);

                boundary.BeforeLoad = null;
                await Controller.LoadAsync(SceneKind.Other, default);
                var shared = Find("Shared");
                using var transition = new CancellationTokenSource();
                boundary.BeforeUnload = transition.Cancel;
                Assert.That(await Controller.LoadAsync(SceneKind.Empty, transition.Token).SuppressCancellationThrow(), Is.True);
                AssertState(SceneKind.Other, "Shared");
                using var all = new CancellationTokenSource();
                boundary.BeforeUnload = all.Cancel;
                Assert.That(await Controller.UnloadAllAsync(all.Token).SuppressCancellationThrow(), Is.True);
                AssertState(SceneKind.Other, "Shared");
                Assert.That(Find("Shared"), Is.EqualTo(shared));
            }
            finally
            {
                boundary.BeforeUnload = null;
                await Controller.UnloadAllAsync(default);
                Object.DestroyImmediate(boundary);
            }
        });

        private sealed class CancelOnEntry : SceneRepository<SceneKind, PopupKind>
        {
            public SceneRepository<SceneKind, PopupKind> Backend = null!;
            public Action? BeforeLoad;
            public Action? BeforeUnload;

            public override NativeArray<Scene> GetLoadedScenes(SceneKind kind, Allocator allocator) =>
                Backend.GetLoadedScenes(kind, allocator);

            public override UniTask LoadAsync(SceneKind next, CancellationToken cancellationToken)
            {
                BeforeLoad?.Invoke();
                return Backend.LoadAsync(next, cancellationToken);
            }

            public override UniTask LoadAsync(SceneKind current, SceneKind next, CancellationToken cancellationToken) =>
                Backend.LoadAsync(current, next, cancellationToken);

            public override UniTask UnloadAsync(SceneKind current, CancellationToken cancellationToken)
            {
                BeforeUnload?.Invoke();
                return Backend.UnloadAsync(current, cancellationToken);
            }

            public override UniTask UnloadAsync(SceneKind current, SceneKind next, CancellationToken cancellationToken)
            {
                BeforeUnload?.Invoke();
                return Backend.UnloadAsync(current, next, cancellationToken);
            }

            public override UniTask<IUniTaskAsyncDisposable> LoadAsync(PopupKind kind, CancellationToken cancellationToken) =>
                Backend.LoadAsync(kind, cancellationToken);
        }

        [UnityTest]
        public IEnumerator GetLoadedScenesReturnsSnapshotInRegistrationOrder() => UniTask.ToCoroutine(async () =>
        {
            AssertScenes(SceneKind.Unknown);
            AssertScenes(SceneKind.Empty);
            AssertScenes(SceneKind.Game);
            await Controller.LoadAsync(SceneKind.Title);
            var shared = Find("Shared");
            AssertScenes(SceneKind.Game, shared);

            using var snapshot = Repository.GetLoadedScenes(SceneKind.Game, Allocator.Persistent);
            await Controller.LoadAsync(SceneKind.Game);
            AssertScenes(SceneKind.Game, Find("Map"), shared, Find("HUD"));
            AssertScenes(SceneKind.Title, shared);
            Assert.That(() => Repository.GetLoadedScenes(SceneKind.Game).Dispose(), Is.Not.AllocatingGCMemory());
            Assert.That(snapshot.Length, Is.EqualTo(1));
            Assert.That(snapshot[0], Is.EqualTo(shared));

            await Controller.UnloadAllAsync();
            AssertScenes(SceneKind.Game);

            void AssertScenes(SceneKind kind, params Scene[] expected)
            {
                using var scenes = Repository.GetLoadedScenes(kind);
                Assert.That(scenes.IsCreated, Is.EqualTo(expected.Length > 0));
                Assert.That(scenes.Length, Is.EqualTo(expected.Length));
                var index = 0;
                foreach (var scene in scenes)
                {
                    Assert.That(scene, Is.EqualTo(expected[index++]));
                }
                Assert.That(index, Is.EqualTo(expected.Length));
            }
        });

        [UnityTest]
        public IEnumerator SharedSceneSurvivesReorderedGroupsRepeatedRequestsAndSubset() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title, default);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
            CollectionAssert.AreEqual(new[] { "Title", "Shared", "Menu" }, _activated);
            var shared = Find("Shared");
            var title = Find("Title");
            _activated.Clear();
            await Controller.LoadAsync(SceneKind.Game, default);
            AssertState(SceneKind.Game, "Map", "Shared", "HUD");
            Assert.That(title.isLoaded, Is.False);
            Assert.That(Find("Shared"), Is.EqualTo(shared));
            await Controller.LoadAsync(SceneKind.Game, default);
            await Controller.LoadAsync(SceneKind.Other, default);
            AssertState(SceneKind.Other, "Shared");
            Assert.That(Find("Shared"), Is.EqualTo(shared));
            CollectionAssert.AreEqual(new[] { "Map", "HUD" }, _activated);
            await Controller.LoadAsync(SceneKind.Empty, default);
            AssertState(SceneKind.Empty);
            await Controller.UnloadAllAsync(default);
            await Controller.UnloadAllAsync(default);
            AssertState(null);
        });

        [UnityTest]
        public IEnumerator DisablingSetActiveSceneKeepsTheOriginalSceneActive() => UniTask.ToCoroutine(async () =>
        {
            using var serialized = new SerializedObject(Repository);
            serialized.FindProperty("_setActiveScene").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            var initial = SceneManager.GetActiveScene();
            await Controller.LoadAsync(SceneKind.Title);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(initial));
            await Controller.LoadAsync(SceneKind.Game);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(initial));
        });

        [UnityTest]
        public IEnumerator ActiveSceneFollowsRegistrationOrderIncludingSharedScenes() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Title")));

            var shared = Find("Shared");
            await Controller.LoadAsync(SceneKind.Other);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(shared));
            await Controller.LoadAsync(SceneKind.Game);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Map")));

            await using var popup = await Controller.LoadAsync(PopupKind.Menu);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Map")));
            Assert.That(SceneManager.SetActiveScene(Find("Popup")), Is.True);
            await Controller.LoadAsync(SceneKind.Empty);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Popup")));
        });

        [UnityTest]
        public IEnumerator SharedFirstSceneBecomesActiveOnlyAfterTheRemainingLoadSucceeds() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title);
            var title = Find("Title");
            var shared = Find("Shared");
            using var source = new CancellationTokenSource();
            var load = Controller.LoadAsync(SceneKind.SharedFirst, source.Token);
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(title));
            source.Cancel();
            Assert.That(await load.SuppressCancellationThrow(), Is.True);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(title));

            await Controller.LoadAsync(SceneKind.SharedFirst);
            AssertState(SceneKind.SharedFirst, "Shared", "Map");
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(shared));
        });

        [UnityTest]
        public IEnumerator QueuedUnloadThenImmediateReloadUsesFreshScenes() => UniTask.ToCoroutine(async () =>
        {
            var first = Controller.LoadAsync(SceneKind.Title, default);
            var unload = Controller.UnloadAllAsync(default);
            var reload = Controller.LoadAsync(SceneKind.Title, default);
            Assert.That(reload.Status, Is.EqualTo(UniTaskStatus.Pending));
            await first;
            await unload;
            await reload;
            CollectionAssert.AreEqual(new[] { "Title", "Shared", "Menu", "Title", "Shared", "Menu" }, _activated);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
        });

        [UnityTest]
        public IEnumerator CancelPendingSingleSceneOperationsRollsBackLoadAndRestoresUnload() => UniTask.ToCoroutine(async () =>
        {
            using var loading = new CancellationTokenSource();
            var load = Controller.LoadAsync(SceneKind.Other, loading.Token);
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            loading.Cancel();
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(await load.SuppressCancellationThrow(), Is.True);
            AssertState(null);

            await Controller.LoadAsync(SceneKind.Other);
            var original = Find("Shared");
            using var unloading = new CancellationTokenSource();
            var unload = Controller.UnloadAllAsync(unloading.Token);
            Assert.That(unload.Status, Is.EqualTo(UniTaskStatus.Pending));
            unloading.Cancel();
            Assert.That(unload.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(await unload.SuppressCancellationThrow(), Is.True);
            AssertState(SceneKind.Other, "Shared");
            Assert.That(original.isLoaded, Is.False);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Shared")));
        });

        [UnityTest]
        public IEnumerator CancelAfterInitialLoadsAreIssuedDrainsEveryOperationBeforeRetry() => UniTask.ToCoroutine(async () =>
        {
            using var source = new CancellationTokenSource();
            var load = Controller.LoadAsync(SceneKind.Title, source.Token);
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            source.Cancel();
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(await load.SuppressCancellationThrow(), Is.True);
            AssertState(null);
            await Controller.LoadAsync(SceneKind.Title, default);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
        });

        [UnityTest]
        public IEnumerator CancelWhenFirstTargetActivatesPreservesTheOriginalSharedInstance() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title, default);
            var shared = Find("Shared");
            using var source = new CancellationTokenSource();
            void OnMapLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path == Path("Map"))
                {
                    source.Cancel();
                }
            }
            SceneManager.sceneLoaded += OnMapLoaded;
            try
            {
                var load = Controller.LoadAsync(SceneKind.Game, source.Token);
                Assert.That(await load.SuppressCancellationThrow(), Is.True);
            }
            finally
            {
                SceneManager.sceneLoaded -= OnMapLoaded;
            }
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
            Assert.That(Find("Shared"), Is.EqualTo(shared));
        });

        [UnityTest]
        public IEnumerator CancelAfterUnloadAllStartsWaitsForAllUnloadsThenRestores() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Game, default);
            using var source = new CancellationTokenSource();
            var unload = Controller.UnloadAllAsync(source.Token);
            source.Cancel();
            Assert.That(unload.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(await unload.SuppressCancellationThrow(), Is.True);
            AssertState(SceneKind.Game, "Map", "Shared", "HUD");
            Assert.That(_activated.Count, Is.EqualTo(6));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Map")));
        });

        [UnityTest]
        public IEnumerator DestroyingTheCallerDuringUnloadRestoresItsSceneButNotTheObject() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title, default);
            var caller = new GameObject("Transition caller").AddComponent<TransitionCaller>();
            SceneManager.MoveGameObjectToScene(caller.gameObject, Find("Title"));
            var token = caller.destroyCancellationToken;
            var load = Controller.LoadAsync(SceneKind.Game, token);
            Assert.That(await load.SuppressCancellationThrow(), Is.True);
            Assert.That(token.IsCancellationRequested, Is.True);
            Assert.That(caller == null, Is.True);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Title")));
        });

        [UnityTest]
        public IEnumerator UnknownTargetDoesNotDisturbCurrentSceneOrLaterLoads() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Other, default);
            var shared = Find("Shared");
            var error = Assert.Throws<ArgumentException>(() => Controller.LoadAsync(SceneKind.Unknown, default).GetAwaiter().GetResult());
            Assert.That(error.ParamName, Is.EqualTo("next"));
            AssertState(SceneKind.Other, "Shared");
            await Controller.LoadAsync(SceneKind.Game, default);
            Assert.That(Find("Shared"), Is.EqualTo(shared));
        });

        [UnityTest]
        public IEnumerator SceneAndPopupLoadAndUnloadWithoutCancellationTokens() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Other);
            AssertState(SceneKind.Other, "Shared");

            await using (var popup = await Controller.LoadAsync(PopupKind.Menu))
            {
                AssertState(SceneKind.Other, "Shared", "Popup");
            }
            AssertState(SceneKind.Other, "Shared");

            await Controller.UnloadAllAsync();
            AssertState(null);
        });

        [UnityTest]
        public IEnumerator TwoPopupsCanCloseIndependentlyAndReopen() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Other, default);
            var first = await Controller.LoadAsync(PopupKind.Menu, default);
            var original = Find("Popup");
            var second = await Controller.LoadAsync(PopupKind.Menu, default);
            AssertState(SceneKind.Other, "Shared", "Popup", "Popup");
            await second.DisposeAsync();
            await second.DisposeAsync();
            Assert.That(original.isLoaded, Is.True);
            AssertState(SceneKind.Other, "Shared", "Popup");
            await first.DisposeAsync();
            AssertState(SceneKind.Other, "Shared");
            await using (var reopened = await Controller.LoadAsync(PopupKind.Menu, default))
            {
                await Controller.UnloadAllAsync(default);
                AssertState(null, "Popup");
            }
            AssertState(null);
        });

        [UnityTest]
        public IEnumerator CancelPopupWhileLoadingWaitsForCleanupAndAllowsRetry() => UniTask.ToCoroutine(async () =>
        {
            using var source = new CancellationTokenSource();
            var popup = Controller.LoadAsync(PopupKind.Menu, source.Token);
            Assert.That(popup.Status, Is.EqualTo(UniTaskStatus.Pending));
            var unload = Controller.UnloadAllAsync(default);
            source.Cancel();
            Assert.That(unload.Status, Is.EqualTo(UniTaskStatus.Pending));
            var (canceled, _) = await popup.SuppressCancellationThrow();
            Assert.That(canceled, Is.True);
            await unload;
            AssertState(null);
            var retry = await Controller.LoadAsync(PopupKind.Menu, default);
            await retry.DisposeAsync();
            AssertState(null);
        });

        [Test]
        public void OnlyTheRepositoryValidatesThePopupBeforeCheckingCancellation()
        {
            var token = new CancellationToken(true);
            var canceled = Controller.LoadAsync(PopupKind.Unknown, token);
            Assert.That(canceled.Status, Is.EqualTo(UniTaskStatus.Canceled));
            var error = Assert.Catch<OperationCanceledException>(() => canceled.GetAwaiter().GetResult());
            Assert.That(error.CancellationToken, Is.EqualTo(token));

            Assert.Throws<ArgumentException>(() => { _ = Repository.LoadAsync(PopupKind.Unknown, token); });
            var popup = Repository.LoadAsync(PopupKind.Menu, token);
            Assert.That(popup.Status, Is.EqualTo(UniTaskStatus.Canceled));
            Assert.Catch<OperationCanceledException>(() => popup.GetAwaiter().GetResult());
            AssertState(null);
        }
    }

    public sealed class PopupSupportTests
    {
        [TestCase(typeof(ContentWithoutPopups))]
#if ENABLE_ADDRESSABLE
        [TestCase(typeof(AddressableWithoutPopups))]
#endif
        public void SceneOnlyControllerLoadsAndUnloadsWithoutAPopupKind(Type type)
        {
            var repository = (SceneRepository<SceneKind, SceneRepository.DefaultPopupKind>)CreateEmpty(type);
            try
            {
                using var serialized = new SerializedObject(repository);
                Add(serialized, SceneKind.Title);
                serialized.ApplyModifiedPropertiesWithoutUndo();

                var controller = new SceneController<SceneKind>(repository);
                // A default literal must resolve unambiguously to the scene overload.
                controller.LoadAsync(default).GetAwaiter().GetResult();
                Assert.That(controller.CurrentScene, Is.EqualTo(SceneKind.Title));
                controller.UnloadAllAsync().GetAwaiter().GetResult();
                Assert.That(controller.CurrentScene, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(repository);
            }
        }

        [TestCase(typeof(ContentWithoutPopups))]
#if ENABLE_ADDRESSABLE
        [TestCase(typeof(AddressableWithoutPopups))]
#endif
        public void DefaultPopupRespectsCancellationAndOtherwiseRejectsTheRequest(Type type)
        {
            var repository = (SceneRepository<SceneKind, SceneRepository.DefaultPopupKind>)ScriptableObject.CreateInstance(type);
            try
            {
                Assert.Throws<NotSupportedException>(() => { _ = repository.LoadAsync(SceneRepository.DefaultPopupKind.Empty); });
                var popup = repository.LoadAsync(SceneRepository.DefaultPopupKind.Empty, new CancellationToken(true));
                Assert.Catch<OperationCanceledException>(() => popup.GetAwaiter().GetResult());
            }
            finally
            {
                Object.DestroyImmediate(repository);
            }
        }
    }
}
#endif