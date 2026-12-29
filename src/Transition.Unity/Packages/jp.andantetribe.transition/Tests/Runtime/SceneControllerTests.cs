#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Transition.Tests
{
    public class SceneControllerTests
    {
        private Repository _repository = null!;
        private SceneController<Kind> _controller = null!;

        [SetUp]
        public void SetUp()
        {
            _repository = ScriptableObject.CreateInstance<Repository>();
            _controller = new SceneController<Kind>(_repository);
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_repository);

        [Test]
        public void NullRepositoryIsRejectedAtConstruction()
        {
            var error = Assert.Throws<ArgumentNullException>(() => new SceneController<Kind>(null!));
            Assert.That(error.ParamName, Is.EqualTo("repository"));
        }

        [Test]
        public void PreCanceledCallsDoNotCancelTheActiveLoadOrChangeTheQueue()
        {
#if UNITY_EDITOR
            using var scenes = new RestartSceneList(true);
#endif
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            var active = _controller.LoadAsync(Kind.Game, default);
            var canceled = new CancellationToken(true);
            AssertCanceled(_controller.LoadAsync(Kind.Title, canceled));
            AssertCanceled(_controller.UnloadAllAsync(canceled));
            AssertCanceled(_controller.RestartAsync(true, canceled));
            AssertCanceled(_controller.RestartAsync(false, canceled));
            Assert.That(active.Status, Is.EqualTo(UniTaskStatus.Pending));
            gate.TrySetResult();
            active.GetAwaiter().GetResult();
            CollectionAssert.AreEquivalent(Repository.Game, _repository.Loaded);

            void AssertCanceled(UniTask task)
            {
                Assert.That(task.Status, Is.EqualTo(UniTaskStatus.Canceled));
                var error = Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
                Assert.That(error.CancellationToken, Is.EqualTo(canceled));
            }
        }

        [Test]
        public void CancelingAPreviousCallerAfterCompletionCannotCancelAReusedSource()
        {
            using var previous = new CancellationTokenSource();
            _controller.LoadAsync(Kind.Title, previous.Token).GetAwaiter().GetResult();
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            var next = _controller.LoadAsync(Kind.Game, default);
            previous.Cancel();
            gate.TrySetResult();
            next.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Game));
        }

        [Test]
        public void CancelingOnlyTheMiddleWaiterDoesNotCancelOtherRequests()
        {
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            var first = _controller.LoadAsync(Kind.Title, default);
            using var caller = new CancellationTokenSource();
            var middle = _controller.UnloadAllAsync(caller.Token);
            var last = _controller.LoadAsync(Kind.Game, default);
            caller.Cancel();
            Assert.Catch<OperationCanceledException>(() => middle.GetAwaiter().GetResult());
            Assert.That(last.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(_controller.CurrentScene, Is.Null);
            gate.TrySetResult();
            first.GetAwaiter().GetResult();
            last.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Game));
            CollectionAssert.AreEquivalent(Repository.Game, _repository.Loaded);
        }

        [Test]
        public void FailedLoadPreservesSharedSceneAndCanBeRetried()
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            _repository.FailLoad = "HUD";
            _ = Assert.Throws<InvalidOperationException>(() => _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult());
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);

            _repository.FailLoad = null;
            _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult();
            CollectionAssert.AreEquivalent(Repository.Game, _repository.Loaded);
        }

        [Test]
        public void CanceledLoadWaitsForTheIssuedLoadAndRollback()
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            var loading = new UniTaskCompletionSource();
            var unloading = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = loading.Task;
            _repository.WaitForUnload = unloading.Task;
            using var cancellation = new CancellationTokenSource();
            var load = _controller.LoadAsync(Kind.Game, cancellation.Token);

            cancellation.Cancel();
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = loading.TrySetResult();
            Assert.That(load.Status, Is.EqualTo(UniTaskStatus.Pending));
            CollectionAssert.Contains(_repository.Loaded, "Map");

            _ = unloading.TrySetResult();
            _ = Assert.Catch<OperationCanceledException>(() => load.GetAwaiter().GetResult());
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
        }

        [Test]
        public void FailedInitialLoadReportsItsOwnCleanupError()
        {
            _repository.FailLoad = "HUD";
            _repository.FailUnload = "Map";
            var error = Assert.Throws<AggregateException>(() => _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult());
            Assert.That(error.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(error.InnerExceptions[0].Message, Is.EqualTo("HUD"));
            Assert.That(error.InnerExceptions[1].Message, Is.EqualTo("Map"));
            Assert.That(_controller.CurrentScene, Is.Null);
        }

        [Test]
        public void FailedRollbackDoesNotRetryOrBlockQueuedRequests()
        {
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            _repository.FailLoad = "HUD";
            _repository.FailUnload = "Map";
            var first = _controller.LoadAsync(Kind.Game, default);
            var queued = _controller.LoadAsync(Kind.Title, default);
            gate.TrySetResult();
            var error = Assert.Throws<AggregateException>(() => first.GetAwaiter().GetResult());
            Assert.That(error.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(_repository.UnloadAttempts, Is.EqualTo(1));
            queued.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            _repository.FailUnload = null;
            _controller.UnloadAllAsync(default).GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.Null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestoreReportsAllFailuresInOperationOrder(bool failRestore)
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            _repository.FailUnload = "Title";
            _repository.FailCleanup = "Map";
            if (failRestore)
            {
                _repository.FailLoad = "Menu";
            }
            var error = Assert.Throws<AggregateException>(() => _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult());
            var messages = error.InnerExceptions.Select(ex => ex.Message);
            CollectionAssert.AreEqual(failRestore ? new[] { "Title", "Menu", "Map" } : new[] { "Title", "Map" }, messages);
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
        }

        [Test]
        public void FailedUnloadRestoresOnlyMissingScenes()
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            _repository.FailUnload = "Title";
            _ = Assert.Throws<InvalidOperationException>(() => _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult());
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
        }

        [Test]
        public void TargetIsCleanedUpEvenWhenRestoringThePreviousSceneFails()
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            _repository.FailUnload = "Title";
            _repository.FailLoad = "Menu";
            var error = Assert.Throws<AggregateException>(() => _controller.LoadAsync(Kind.Game, default).GetAwaiter().GetResult());
            Assert.That(error.InnerExceptions[0].Message, Is.EqualTo("Title"));
            Assert.That(error.InnerExceptions[1].Message, Is.EqualTo("Menu"));
            CollectionAssert.AreEquivalent(new[] { "Base", "Title" }, _repository.Loaded);
        }

        [Test]
        public void CanceledTransitionRestoresTheCurrentSceneAfterUnload() =>
            AssertCancellationDuringUnload(token => _controller.LoadAsync(Kind.Game, token));

        [Test]
        public void CanceledUnloadAllRestoresTheCurrentScene() =>
            AssertCancellationDuringUnload(_controller.UnloadAllAsync);

        [UnityTest]
        public IEnumerator RestartClearsCurrentSceneAfterSingleLoad() => AssertSingleLoadRestart(cancelAfterStart: false);

        [UnityTest]
        public IEnumerator CanceledRestartWaitsForSingleLoadAndClearsCurrentScene() => AssertSingleLoadRestart(cancelAfterStart: true);

        [TestCase(false)]
        [TestCase(true)]
        public void RestartThatCannotStartPreservesTheCurrentSceneAndReleasesTheQueue(bool force)
        {
#if UNITY_EDITOR
            using var scenes = new RestartSceneList(true);
#endif
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            var previous = SceneManagerAPI.overrideAPI;
            try
            {
                SceneManagerAPI.overrideAPI = new RestartSceneManagerAPI { RefuseLoad = true };
                Assert.Throws<InvalidOperationException>(() => _controller.RestartAsync(force, default).GetAwaiter().GetResult());
                Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
                CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
                _controller.UnloadAllAsync(default).GetAwaiter().GetResult();
                Assert.That(_repository.Loaded, Is.Empty);
            }
            finally
            {
                SceneManagerAPI.overrideAPI = previous;
            }
        }

        private IEnumerator AssertSingleLoadRestart(bool cancelAfterStart) => UniTask.ToCoroutine(async () =>
        {
#if UNITY_EDITOR
            using var sceneList = new RestartSceneList(includeTestScene: true);
#endif
            await _controller.LoadAsync(Kind.Title, default);
            _repository.OnUnloadAll = () => Assert.Fail("A Single load already unloads the previous scenes.");
            using var cancellation = new CancellationTokenSource();
            var previousApi = SceneManagerAPI.overrideAPI;
            var sceneApi = new RestartSceneManagerAPI();
            SceneManagerAPI.overrideAPI = sceneApi;
            try
            {
                var restart = cancelAfterStart
                    ? _controller.RestartAsync(false, cancellation.Token)
                    : _controller.RestartAsync(false);
                if (cancelAfterStart)
                {
                    cancellation.Cancel();
                }
                Assert.That(sceneApi.LoadRequested, Is.True);
                Assert.That(restart.Status, Is.EqualTo(UniTaskStatus.Pending));
                Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
                Assert.That(await restart.SuppressCancellationThrow(), Is.EqualTo(cancelAfterStart));
                Assert.That(_controller.CurrentScene, Is.Null);
            }
            finally
            {
                SceneManagerAPI.overrideAPI = previousApi;
            }
        });

        private sealed class RestartSceneManagerAPI : SceneManagerAPI
        {
            public bool LoadRequested { get; private set; }
            public bool RefuseLoad { get; set; }

            protected override AsyncOperation LoadSceneAsyncByNameOrIndex(string sceneName, int sceneBuildIndex, LoadSceneParameters parameters, bool mustCompleteNextFrame)
            {
                Assert.That(sceneBuildIndex, Is.Zero);
                Assert.That(parameters.loadSceneMode, Is.EqualTo(LoadSceneMode.Single));
                LoadRequested = true;
                // Supply an asynchronous operation without replacing the scene that hosts the test runner.
                return RefuseLoad ? null! : Resources.UnloadUnusedAssets();
            }
        }

#if UNITY_EDITOR
        [TestCase(false)]
        [TestCase(true)]
        public void RestartWithEmptySceneListFailsBeforeUnloading(bool alreadyCanceled)
        {
            using var sceneList = new RestartSceneList(includeTestScene: false);
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            _repository.OnUnloadAll = () => Assert.Fail("Restart must validate the Scene List before unloading.");

            var token = new CancellationToken(alreadyCanceled);
            var error = Assert.Throws<InvalidOperationException>(() => { _ = _controller.RestartAsync(false, token); });
            Assert.That(error.Message, Does.Contain("build index 0"));
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
        }

        private sealed class RestartSceneList : IDisposable
        {
            private readonly EditorBuildSettingsScene[] _original = EditorBuildSettings.scenes;

            public RestartSceneList(bool includeTestScene) =>
                EditorBuildSettings.scenes = includeTestScene
                    ? new[] { new EditorBuildSettingsScene(SceneManager.GetActiveScene().path, true) }
                    : Array.Empty<EditorBuildSettingsScene>();

            public void Dispose() => EditorBuildSettings.scenes = _original;
        }
#endif

        private void AssertCancellationDuringUnload(Func<CancellationToken, UniTask> start)
        {
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            var unloading = new UniTaskCompletionSource();
            var restoring = new UniTaskCompletionSource();
            _repository.WaitForUnload = unloading.Task;
            using var cancellation = new CancellationTokenSource();
            var transition = start(cancellation.Token);
            _repository.WaitAfterFirstSceneLoad = restoring.Task;

            cancellation.Cancel();
            Assert.That(transition.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = unloading.TrySetResult();
            Assert.That(transition.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = restoring.TrySetResult();
            _ = Assert.Catch<OperationCanceledException>(() => transition.GetAwaiter().GetResult());
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
            CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
        }

        [Test]
        public void CancelingANormalRestartInTheQueueDoesNotInterruptTheActiveTransition()
        {
#if UNITY_EDITOR
            using var scenes = new RestartSceneList(true);
#endif
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            var running = _controller.LoadAsync(Kind.Game, default);
            using var caller = new CancellationTokenSource();
            var restart = _controller.RestartAsync(false, caller.Token);
            Assert.That(restart.Status, Is.EqualTo(UniTaskStatus.Pending));
            caller.Cancel();
            Assert.Catch<OperationCanceledException>(() => restart.GetAwaiter().GetResult());
            Assert.That(running.Status, Is.EqualTo(UniTaskStatus.Pending));
            gate.TrySetResult();
            running.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Game));
            CollectionAssert.AreEquivalent(Repository.Game, _repository.Loaded);
        }

        [UnityTest]
        public IEnumerator ForcedRestartStartsAfterRollbackAndBeforeReentrantLoad() => UniTask.ToCoroutine(async () =>
        {
#if UNITY_EDITOR
            using var scenes = new RestartSceneList(true);
#endif
            var previous = SceneManagerAPI.overrideAPI;
            var api = new RestartSceneManagerAPI();
            SceneManagerAPI.overrideAPI = api;
            try
            {
                var loading = new UniTaskCompletionSource();
                var cleanup = new UniTaskCompletionSource();
                _repository.WaitAfterFirstSceneLoad = loading.Task;
                _repository.WaitForUnload = cleanup.Task;
                UniTask later = default;
                _repository.OnLoadCanceled = () => later = _controller.LoadAsync(Kind.Title, default);
                var active = _controller.LoadAsync(Kind.Game, default);
                var restart = _controller.RestartAsync(true, default);
                loading.TrySetResult();
                Assert.That(api.LoadRequested, Is.False);
                Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
                cleanup.TrySetResult();
                Assert.That(await active.SuppressCancellationThrow(), Is.True);
                Assert.That(api.LoadRequested, Is.True);
                Assert.That(_repository.Loaded, Is.Empty);
                Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
                await restart;
                await later;
                Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
                CollectionAssert.AreEquivalent(Repository.Title, _repository.Loaded);
            }
            finally
            {
                SceneManagerAPI.overrideAPI = previous;
            }
        });

        [Test]
        public void ForcedRestartCancelsEarlierRequestsAndLeavesLaterRequestsQueued()
        {
#if UNITY_EDITOR
            using var sceneList = new RestartSceneList(includeTestScene: true);
#endif
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
            var loading = new UniTaskCompletionSource();
            var unloading = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = loading.Task;
            _repository.WaitForUnload = unloading.Task;
            var running = _controller.LoadAsync(Kind.Game, default);
            using var queuedCancellation = new CancellationTokenSource();
            var queued = _controller.LoadAsync(Kind.Title, queuedCancellation.Token);
            var later = LoadAgainOnCancellationAsync();
            using var restartCancellation = new CancellationTokenSource();
            var restart = _controller.RestartAsync(true, restartCancellation.Token);

            _ = Assert.Catch<OperationCanceledException>(() => queued.GetAwaiter().GetResult());
            Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = loading.TrySetResult();
            Assert.That(running.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(restart.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
            restartCancellation.Cancel();
            _ = Assert.Catch<OperationCanceledException>(() => restart.GetAwaiter().GetResult());
            Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = unloading.TrySetResult();
            _ = Assert.Catch<OperationCanceledException>(() => running.GetAwaiter().GetResult());
            later.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Game));
            CollectionAssert.AreEquivalent(Repository.Game, _repository.Loaded);

            async UniTask LoadAgainOnCancellationAsync()
            {
                var canceled = await _controller.LoadAsync(Kind.Title, default).SuppressCancellationThrow();
                Assert.That(canceled, Is.True);
                queuedCancellation.Cancel();
                await _controller.LoadAsync(Kind.Game, default);
            }
        }

        [Test]
        public void ForcedRestartCancelsQueuedPopupBeforeRepositoryValidation()
        {
#if UNITY_EDITOR
            using var sceneList = new RestartSceneList(includeTestScene: true);
#endif
            var controller = new SceneController<Kind, SceneRepository.DefaultPopupKind>(_repository);
            var gate = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = gate.Task;
            var active = controller.LoadAsync(Kind.Title, default);
            var popup = controller.LoadAsync(SceneRepository.DefaultPopupKind.Empty, default);
            Assert.That(popup.Status, Is.EqualTo(UniTaskStatus.Pending));

            using var caller = new CancellationTokenSource();
            var restart = controller.RestartAsync(true, caller.Token);
            Assert.Catch<OperationCanceledException>(() => popup.GetAwaiter().GetResult());
            caller.Cancel();
            Assert.Catch<OperationCanceledException>(() => restart.GetAwaiter().GetResult());
            gate.TrySetResult();
            Assert.Catch<OperationCanceledException>(() => active.GetAwaiter().GetResult());
        }

        [Test]
        public void ForcedRestartDuringCancellationCancelsTheFirstRestartButNotLaterRequests()
        {
#if UNITY_EDITOR
            using var sceneList = new RestartSceneList(includeTestScene: true);
#endif
            var loading = new UniTaskCompletionSource();
            _repository.WaitAfterFirstSceneLoad = loading.Task;
            using var nestedCancellation = new CancellationTokenSource();
            UniTask between = default, nested = default, later = default;
            _repository.OnLoadCanceled = () =>
            {
                between = _controller.UnloadAllAsync(default);
                nested = _controller.RestartAsync(true, nestedCancellation.Token);
                later = _controller.LoadAsync(Kind.Title, default);
            };
            var running = _controller.LoadAsync(Kind.Game, default);
            var queuedRestart = _controller.RestartAsync(false, default);
            var first = _controller.RestartAsync(true, default);

            _ = Assert.Catch<OperationCanceledException>(() => queuedRestart.GetAwaiter().GetResult());
            _ = Assert.Catch<OperationCanceledException>(() => first.GetAwaiter().GetResult());
            _ = Assert.Catch<OperationCanceledException>(() => between.GetAwaiter().GetResult());
            Assert.That(nested.Status, Is.EqualTo(UniTaskStatus.Pending));
            Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));

            nestedCancellation.Cancel();
            _ = Assert.Catch<OperationCanceledException>(() => nested.GetAwaiter().GetResult());
            Assert.That(later.Status, Is.EqualTo(UniTaskStatus.Pending));
            _ = loading.TrySetResult();
            _ = Assert.Catch<OperationCanceledException>(() => running.GetAwaiter().GetResult());
            later.GetAwaiter().GetResult();
            Assert.That(_controller.CurrentScene, Is.EqualTo(Kind.Title));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ForcedRestartReportsCancellationErrorWithoutWaitingForTheRunningLoad(bool finishDuringCancel)
        {
#if UNITY_EDITOR
            using var sceneList = new RestartSceneList(includeTestScene: true);
#endif
            var loading = new UniTaskCompletionSource();
            var callbackError = new InvalidOperationException();
            _repository.WaitAfterFirstSceneLoad = loading.Task;
            _repository.OnLoadCanceled = () =>
            {
                if (finishDuringCancel)
                {
                    _ = loading.TrySetResult();
                }
                throw callbackError;
            };
            var running = _controller.LoadAsync(Kind.Game, default);
            var restart = _controller.RestartAsync(true, default);

            Assert.That(restart.Status, Is.EqualTo(UniTaskStatus.Faulted));
            var error = Assert.Throws<AggregateException>(() => restart.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { callbackError }, error.Flatten().InnerExceptions);
            _ = loading.TrySetResult();
            _ = Assert.Catch<OperationCanceledException>(() => running.GetAwaiter().GetResult());
            _controller.LoadAsync(Kind.Title, default).GetAwaiter().GetResult();
        }

        private enum Kind
        {
            Title,
            Game
        }

        // Model the repository's additive load and reverse unload order; retain duplicates so a double load fails the test.
        private sealed class Repository : SceneRepository<Kind, SceneRepository.DefaultPopupKind>
        {
            public static readonly string[] Title = { "Base", "Title", "Menu" };
            public static readonly string[] Game = { "Base", "Map", "HUD" };
            public readonly List<string> Loaded = new();
            public string? FailLoad { get; set; }
            public string? FailUnload { get; set; }
            public string? FailCleanup { get; set; }
            public int UnloadAttempts { get; private set; }
            public UniTask WaitAfterFirstSceneLoad { get; set; }
            public UniTask WaitForUnload { get; set; }
            public Action? OnLoadCanceled { get; set; }
            public Action? OnUnloadAll { get; set; }

            private static string[] Scenes(Kind kind) => kind == Kind.Title ? Title : Game;

            public override NativeArray<Scene> GetLoadedScenes(Kind kind, Allocator allocator) => default;

            public override UniTask LoadAsync(Kind next, CancellationToken cancellationToken) =>
                LoadAsync(Array.Empty<string>(), Scenes(next), cancellationToken);

            public override UniTask LoadAsync(Kind current, Kind next, CancellationToken cancellationToken) =>
                LoadAsync(Scenes(current), Scenes(next), cancellationToken);

            private async UniTask LoadAsync(string[] current, string[] next, CancellationToken cancellationToken)
            {
                var wait = WaitAfterFirstSceneLoad;
                WaitAfterFirstSceneLoad = default;
                cancellationToken.ThrowIfCancellationRequested();
                using var registration = OnLoadCanceled is { } callback ? cancellationToken.Register(callback) : default;
                foreach (var scene in next)
                {
                    if (Array.IndexOf(current, scene) >= 0 && Loaded.Contains(scene))
                    {
                        continue;
                    }
                    if (scene == FailLoad)
                    {
                        throw new InvalidOperationException(scene);
                    }
                    Loaded.Add(scene);
                    await wait;
                    wait = default;
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            public override UniTask UnloadAsync(Kind current, CancellationToken cancellationToken)
            {
                OnUnloadAll?.Invoke();
                return UnloadAsync(Scenes(current), Array.Empty<string>(), cancellationToken);
            }

            public override UniTask UnloadAsync(Kind current, Kind next, CancellationToken cancellationToken) =>
                UnloadAsync(Scenes(current), Scenes(next), cancellationToken);

            private async UniTask UnloadAsync(string[] current, string[] next, CancellationToken cancellationToken)
            {
                UnloadAttempts++;
                cancellationToken.ThrowIfCancellationRequested();
                var wait = WaitForUnload;
                WaitForUnload = default;
                await wait;
                for (var i = current.Length - 1; i >= 0; i--)
                {
                    var scene = current[i];
                    if (Array.IndexOf(next, scene) >= 0)
                    {
                        continue;
                    }
                    if (scene == FailUnload || scene == FailCleanup)
                    {
                        throw new InvalidOperationException(scene);
                    }
                    _ = Loaded.Remove(scene);
                }
                cancellationToken.ThrowIfCancellationRequested();
            }

            public override UniTask<IUniTaskAsyncDisposable> LoadAsync(SceneRepository.DefaultPopupKind kind, CancellationToken cancellationToken) =>
                throw new NotSupportedException();
        }
    }
}