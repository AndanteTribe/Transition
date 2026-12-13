#if UNITY_EDITOR && ENABLE_ADDRESSABLE
#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using static Transition.Tests.SceneTestAssets;

namespace Transition.Tests
{
    public sealed partial class AddressableRepositoryTests : RepositoryTransitionTests
    {
        private ResourceLocationMap _catalog = null!;
        private Action<AsyncOperationHandle, Exception>? _previousHandler;

        protected override SceneRepository<SceneKind, PopupKind> CreateRepository() =>
            (AddressableRepository)CreateEmpty(typeof(AddressableRepository));

        [OneTimeSetUp]
        public void InitializeAddressables()
        {
            _previousHandler = ResourceManager.ExceptionHandler;
            if (Addressables.ResourceLocators.Any())
            {
                return;
            }
            // Use the real Editor scene provider even in projects without Addressables settings.
            var settings = ScriptableObject.CreateInstance<AddressableAssetSettings>();
            var path = $"{Folder}/TestSettings.asset";
            AssetDatabase.CreateAsset(settings, path);
            const string key = Addressables.kAddressablesRuntimeDataPath;
            var previous = SessionState.GetString(key, "");
            try
            {
                SessionState.SetString(key, "GUID:" + AssetDatabase.AssetPathToGUID(path));
                var initialization = Addressables.InitializeAsync(false);
                try
                {
                    Assert.That(initialization.WaitForCompletion(), Is.Not.Null);
                }
                finally
                {
                    Addressables.Release(initialization);
                }
            }
            finally
            {
                if (previous.Length == 0)
                {
                    SessionState.EraseString(key);
                }
                else
                {
                    SessionState.SetString(key, previous);
                }
            }
        }

        [OneTimeTearDown]
        public void RestoreHandler() => ResourceManager.ExceptionHandler = _previousHandler;

        [SetUp]
        public void RegisterScenes()
        {
            _catalog = new ResourceLocationMap("Transition test scenes");
            foreach (var name in new[] { "Shared", "Title", "Menu", "Map", "HUD", "Popup" })
            {
                Register(name);
            }
            Addressables.AddResourceLocator(_catalog);
        }

        private void Register(string name, params IResourceLocation[] dependencies)
        {
            var guid = Guid(name).ToString();
            _catalog.Add(guid, new ResourceLocationBase(guid, Path(name), "SceneProvider", typeof(SceneInstance), dependencies));
        }

        private void Remove(string name) => _catalog.Locations.Remove(Guid(name).ToString());

        [TearDown]
        public void UnregisterScenes() => Addressables.RemoveResourceLocator(_catalog);

        private AssetReference SceneReference(SceneKind kind, int index)
        {
            using var serialized = new SerializedObject(Repository);
            var scenes = serialized.FindProperty("_scenes");
            for (var i = 0; i < scenes.arraySize; i++)
            {
                var entry = scenes.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("key").intValue == (int)kind)
                {
                    return (AssetReference)entry.FindPropertyRelative("value").GetArrayElementAtIndex(index)
                        .FindPropertyRelative("_scene").managedReferenceValue;
                }
            }
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        [UnityTest]
        public IEnumerator UnassignedTargetIsRejectedBeforeLoadingAnyOfItsOtherScenes() => UniTask.ToCoroutine(async () =>
        {
            using (var serialized = new SerializedObject(Repository))
            {
                Add(serialized, SceneKind.Unknown, Guid("Title"), default);
                Add(serialized, PopupKind.Dialog, default);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            await Controller.LoadAsync(SceneKind.Other, default);
            var shared = Find("Shared");
            var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Unknown, default));
            Assert.That(error, Is.TypeOf<ArgumentException>());
            Assert.That(((ArgumentException)error).ParamName, Is.EqualTo("next"));
            var popup = Assert.Throws<ArgumentException>(() => { _ = Repository.LoadAsync(PopupKind.Dialog); });
            Assert.That(popup.ParamName, Is.EqualTo("kind"));
            Assert.That(Find("Shared"), Is.EqualTo(shared));
            AssertState(SceneKind.Other, "Shared");
        });

        [UnityTest]
        public IEnumerator ReleaseObserverRegisteredDuringDestructionWaitsForInvalidation() => UniTask.ToCoroutine(async () =>
        {
            var handle = Addressables.ResourceManager.CreateCompletedOperation(default(SceneInstance), null);
            UniTask? duringDestruction = null;
            handle.Destroyed += _ => duringDestruction = handle.WaitForReleaseAsync();
            var beforeRelease = handle.WaitForReleaseAsync();
            Addressables.Release(handle);
            Assert.That(duringDestruction, Is.Not.Null);
            Assert.That(duringDestruction!.Value.Status, Is.EqualTo(UniTaskStatus.Pending));
            await UniTask.WhenAll(beforeRelease, duringDestruction.Value).Timeout(TimeSpan.FromSeconds(5));
            Assert.That(handle.IsValid(), Is.False);
            Assert.That(handle.WaitForReleaseAsync().Status, Is.EqualTo(UniTaskStatus.Succeeded));
        });

        [UnityTest]
        public IEnumerator UnloadWaitsForTheLastHandleBeforeAllowingReload() => UniTask.ToCoroutine(async () =>
        {
            var reference = SceneReference(SceneKind.Other, 0);
            await Controller.LoadAsync(SceneKind.Other, default);
            var handle = reference.OperationHandle;
            // Addressables 5 releases once on sceneUnloaded and once on unload completion.
            Addressables.ResourceManager.Acquire(handle);
            Addressables.ResourceManager.Acquire(handle);
            var unload = Controller.UnloadAllAsync(default);
            var reload = Controller.LoadAsync(SceneKind.Other, default);
            try
            {
                await UniTask.WaitUntil(() => !Find("Shared").IsValid()).Timeout(TimeSpan.FromSeconds(5));
                await UniTask.NextFrame();
                Assert.That(unload.Status, Is.EqualTo(UniTaskStatus.Pending));
                Assert.That(reload.Status, Is.EqualTo(UniTaskStatus.Pending));
            }
            finally
            {
                for (var i = 0; i < 2 && handle.IsValid(); i++)
                {
                    Addressables.Release(handle);
                }
            }
            await unload;
            Assert.That(handle.IsValid(), Is.False);
            await reload;
            AssertState(SceneKind.Other, "Shared");
        });

        [UnityTest]
        public IEnumerator MissingFirstKeyDrainsDeferredLoadsAndReleasesHandlesBeforeRetry() =>
            CheckFailedLoad("Title");

        [UnityTest]
        public IEnumerator MissingMiddleKeyDoesNotPreventTheLastSceneFromRollingBack() =>
            CheckFailedLoad("Shared");

        [UnityTest]
        public IEnumerator MultipleMissingKeysAreReportedTogether() =>
            CheckFailedLoad("Title", "Menu");

        private IEnumerator CheckFailedLoad(params string[] missing) => UniTask.ToCoroutine(async () =>
        {
            foreach (var name in missing)
            {
                Remove(name);
            }
            var handler = ResourceManager.ExceptionHandler;
            ResourceManager.ExceptionHandler = (handle, error) =>
            {
                if (error is not InvalidKeyException)
                {
                    handler?.Invoke(handle, error);
                }
            };
            try
            {
                var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Title, default));
                var errors = error is AggregateException aggregate ? aggregate.InnerExceptions.ToArray() : new[] { error };
                Assert.That(errors, Has.Length.EqualTo(missing.Length));
                Assert.That(errors, Has.All.TypeOf<InvalidKeyException>());
                AssertState(null);
                for (var i = 0; i < 3; i++)
                {
                    Assert.That(SceneReference(SceneKind.Title, i).IsValid(), Is.False);
                }
            }
            finally
            {
                ResourceManager.ExceptionHandler = handler;
            }
            foreach (var name in missing)
            {
                Register(name);
            }
            await Controller.LoadAsync(SceneKind.Title, default);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
        });

        [UnityTest]
        public IEnumerator DelayedFirstDependencyMustNotBlockTheUnityQueue() => UniTask.ToCoroutine(async () =>
        {
            // Load a real asset with Addressables' simulated load delay, using the stock SceneProvider.
            var provider = new DelayedAssetProvider();
            Addressables.ResourceManager.ResourceProviders.Add(provider);
            Remove("Map");
            Register("Map", new ResourceLocationBase("dependency", Path("Map"), provider.ProviderId, typeof(SceneAsset)));
            try
            {
                await Controller.LoadAsync(SceneKind.Other, default);
                var map = SceneReference(SceneKind.Game, 0);
                var hud = SceneReference(SceneKind.Game, 2);
                var transition = Controller.LoadAsync(SceneKind.Game, default);
                var deadline = Time.realtimeSinceStartup + 5;
                while (transition.Status == UniTaskStatus.Pending && Time.realtimeSinceStartup < deadline)
                {
                    await UniTask.NextFrame();
                }
                var blocked = transition.Status == UniTaskStatus.Pending;
                var overtaken = blocked && hud.IsValid() && hud.OperationHandle.IsDone && !map.OperationHandle.IsDone;
                if (overtaken)
                {
                    // Recovery only: do not leave Unity's global queue blocked after a failed test.
                    var deferred = hud.OperationHandle.Convert<SceneInstance>().Result;
                    await deferred.ActivateAsync();
                }
                await transition.Timeout(TimeSpan.FromSeconds(5));
                AssertState(SceneKind.Game, "Map", "Shared", "HUD");
                Assert.That(overtaken, Is.False, "HUD was ready but not activated. Map could finish only after manually activating HUD.");
            }
            finally
            {
                Addressables.ResourceManager.ResourceProviders.Remove(provider);
            }
        });

        private sealed class DelayedAssetProvider : AssetDatabaseProvider
        {
            public override Type SceneDependencyResourceType => typeof(SceneAsset);
        }

        [UnityTest]
        public IEnumerator CancelWhileDependenciesLoadDrainsBothBeforeRetry() => CheckDependencyCleanup("Map", "HUD", cancel: true);

        [UnityTest]
        public IEnumerator FailedDependencyWaitsForOtherPendingLoadsBeforeRetry() => CheckDependencyCleanup("Map", "HUD");

        [UnityTest]
        public IEnumerator FailedPreloadWaitsForTheFirstSceneAndRollsItBackBeforeRetry() => CheckDependencyCleanup("HUD", "Map");

        private IEnumerator CheckDependencyCleanup(string firstToFinish, string lastToFinish, bool cancel = false) => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Other, default);
            var shared = Find("Shared");
            var provider = new PendingBundles();
            // ResourceManager caches providers by ID even after removal from ResourceProviders.
            provider.Initialize(System.Guid.NewGuid().ToString("N"), "");
            var failure = new InvalidOperationException($"{firstToFinish} bundle failed");
            var handler = ResourceManager.ExceptionHandler;
            ResourceManager.ExceptionHandler = (handle, error) =>
            {
                if (error.GetBaseException() != failure)
                {
                    handler?.Invoke(handle, error);
                }
            };
            Addressables.ResourceManager.ResourceProviders.Add(provider);
            try
            {
                foreach (var name in new[] { "Map", "HUD" })
                {
                    Remove(name);
                    Register(name, new ResourceLocationBase(name, name, provider.ProviderId, typeof(IAssetBundleResource)));
                }
                using var source = new CancellationTokenSource();
                var load = Controller.LoadAsync(SceneKind.Game, source.Token);
                CollectionAssert.AreEquivalent(new[] { "Map", "HUD" }, provider.Pending.Keys);
                if (cancel)
                {
                    // Cancel after both bundle requests have started, before either completes.
                    source.Cancel();
                }
                provider.Finish(firstToFinish, cancel ? null : failure);
                await UniTask.NextFrame();
                await UniTask.NextFrame();
                var stillPending = load.Status == UniTaskStatus.Pending;
                provider.Finish(lastToFinish);
                var error = await ObserveFailure(load);
                Assert.That(stillPending, Is.True);
                if (cancel)
                {
                    Assert.That(error, Is.InstanceOf<OperationCanceledException>());
                }
                else
                {
                    Assert.That(error.GetBaseException(), Is.SameAs(failure));
                }
                AssertState(SceneKind.Other, "Shared");
                Assert.That(Find("Shared"), Is.EqualTo(shared));
                Assert.That(provider.Released, Is.EqualTo(cancel ? 2 : 1));

                var retry = Controller.LoadAsync(SceneKind.Game, default);
                provider.Finish("HUD");
                Assert.That(SceneReference(SceneKind.Game, 2).IsValid(), Is.False);
                provider.Finish("Map");
                await retry.Timeout(TimeSpan.FromSeconds(5));
                AssertState(SceneKind.Game, "Map", "Shared", "HUD");
                await Controller.UnloadAllAsync(default);
                Assert.That(provider.Released, Is.EqualTo(cancel ? 4 : 3));
            }
            finally
            {
                foreach (var key in provider.Pending.Keys.ToArray())
                {
                    provider.Finish(key);
                }
                Addressables.ResourceManager.ResourceProviders.Remove(provider);
                ResourceManager.ExceptionHandler = handler;
            }
        });

        // Control bundle completion order while the stock SceneProvider loads the actual Editor scenes.
        private sealed class PendingBundles : ResourceProviderBase, IAssetBundleResource
        {
            public readonly Dictionary<string, ProvideHandle> Pending = new();
            public int Released;

            public override void Provide(ProvideHandle handle) => Pending.Add(handle.Location.InternalId, handle);

            public void Finish(string name, Exception? error = null)
            {
                var handle = Pending[name];
                Pending.Remove(name);
                handle.Complete<IAssetBundleResource>(error == null ? this : null!, error == null, error);
            }

            public override void Release(IResourceLocation location, object asset) => Released++;

            public AssetBundle GetAssetBundle() => null!;
        }
    }
}
#endif