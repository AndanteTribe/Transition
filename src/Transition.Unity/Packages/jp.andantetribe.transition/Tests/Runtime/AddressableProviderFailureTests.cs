#if UNITY_EDITOR && ENABLE_ADDRESSABLE
#nullable enable

using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static Transition.Tests.SceneTestAssets;
using SceneHandle = UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<UnityEngine.ResourceManagement.ResourceProviders.SceneInstance>;

namespace Transition.Tests
{
    public sealed partial class AddressableRepositoryTests
    {
        [UnityTest]
        public IEnumerator ExceptionIssuingLastLoadDrainsAndRollsBackEarlierScenes() => UniTask.ToCoroutine(async () =>
        {
            var failure = new InvalidOperationException("Cannot start Menu");
            using (new ProviderOverride { Load = (_, location) => location.InternalId == Path("Menu") ? throw failure : null })
            {
                var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Title, default));
                Assert.That(error, Is.SameAs(failure));
                AssertState(null);
            }
            await Controller.LoadAsync(SceneKind.Title, default);
            AssertState(SceneKind.Title, "Title", "Shared", "Menu");
        });

        [UnityTest]
        public IEnumerator InvalidSceneReturnedByProviderIsReleasedBeforeRetry() => UniTask.ToCoroutine(async () =>
        {
            SceneHandle invalid = default;
            using (new ProviderOverride { Load = (manager, _) => invalid = manager.CreateCompletedOperation(default(SceneInstance), null) })
            {
                var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Other, default));
                Assert.That(error, Is.TypeOf<InvalidOperationException>());
                Assert.That(invalid.IsValid(), Is.False);
                AssertState(null);
            }
            await Controller.LoadAsync(SceneKind.Other, default);
            AssertState(SceneKind.Other, "Shared");
        });

        [UnityTest]
        public IEnumerator PrematureSuccessIsRejectedForInitialScene() => CheckPrematureSuccess(false);

        [UnityTest]
        public IEnumerator PrematureSuccessIsRejectedForPopup() => CheckPrematureSuccess(true);

        private IEnumerator CheckPrematureSuccess(bool popup) => UniTask.ToCoroutine(async () =>
        {
            // Simulate a provider that completes at the activation gate despite activateOnLoad: true.
            using var provider = new ProviderOverride();
            SceneHandle handle = default;
            SceneInstance? deferred = null;
            provider.Load = (manager, location) =>
            {
                handle = provider.Original.ProvideScene(manager, location, LoadSceneMode.Additive, false, 100);
                handle.Completed += operation => deferred = operation.Result;
                return handle;
            };
            try
            {
                var load = popup ? Controller.LoadAsync(PopupKind.Menu, default).AsUniTask() : Controller.LoadAsync(SceneKind.Other, default);
                var error = await ObserveFailure(load);
                Assert.That(error, Is.TypeOf<InvalidOperationException>());
                Assert.That(error.Message, Does.Contain("Failed to load scene"));
                Assert.That(handle.IsValid(), Is.False);
                Assert.That(Controller.CurrentScene, Is.Null);
            }
            finally
            {
                if (deferred is { } instance && instance.Scene.IsValid() && !instance.Scene.isLoaded)
                {
                    // The test provider owns the deliberately delayed activation.
                    await instance.ActivateAsync().ToUniTask();
                    await SceneManager.UnloadSceneAsync(instance.Scene).ToUniTask();
                }
            }
        });

        [UnityTest]
        public IEnumerator AllUnloadFailuresAreReportedInReverseOrderAndCanBeRetried() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title, default);
            var failure = new InvalidOperationException("Cannot start Menu unload");
            using (new ProviderOverride
            {
                Unload = (manager, handle) => handle.Result.Scene.name switch
                {
                    "Menu" => throw failure,
                    "Shared" => default(SceneHandle),
                    "Title" => manager.CreateCompletedOperation(handle.Result, null),
                    _ => null
                }
            })
            {
                var error = await ObserveFailure(Controller.UnloadAllAsync(default));
                Assert.That(error, Is.TypeOf<AggregateException>());
                var errors = ((AggregateException)error).InnerExceptions;
                Assert.That(errors, Has.Count.EqualTo(3));
                Assert.That(errors[0], Is.SameAs(failure));
                Assert.That(errors[1].Message, Does.Contain("Shared"));
                Assert.That(errors[2].Message, Does.Contain("Title"));
                AssertState(SceneKind.Title, "Title", "Shared", "Menu");
            }
            await Controller.UnloadAllAsync(default);
            AssertState(null);
        });

        [UnityTest]
        public IEnumerator FailedUnloadHandleIsReleasedAndTheOldGroupIsRestored() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title, default);
            var failure = new InvalidOperationException("Menu unload failed");
            SceneHandle failed = default;
            using (new ProviderOverride(failure)
            {
                Unload = (manager, handle) => handle.Result.Scene.name == "Menu"
                    ? failed = manager.CreateCompletedOperationWithException(handle.Result, failure)
                    : null
            })
            {
                var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Game, default));
                Assert.That(error, Is.SameAs(failure));
                Assert.That(failed.IsValid(), Is.False);
                AssertState(SceneKind.Title, "Title", "Shared", "Menu");
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Title")));
            }
            await Controller.LoadAsync(SceneKind.Game, default);
            AssertState(SceneKind.Game, "Map", "Shared", "HUD");
        });

        [UnityTest]
        public IEnumerator RestoredGroupIsActiveEvenIfTargetCleanupFails() => UniTask.ToCoroutine(async () =>
        {
            await Controller.LoadAsync(SceneKind.Title);
            var unloadError = new InvalidOperationException("Menu unload failed");
            var cleanupError = new InvalidOperationException("Map cleanup failed");
            using (new ProviderOverride
            {
                Unload = (_, handle) => handle.Result.Scene.name switch
                {
                    "Menu" => throw unloadError,
                    "Map" => throw cleanupError,
                    _ => null
                }
            })
            {
                var error = await ObserveFailure(Controller.LoadAsync(SceneKind.Game));
                Assert.That(error, Is.TypeOf<AggregateException>());
                CollectionAssert.AreEqual(new[] { unloadError, cleanupError }, ((AggregateException)error).InnerExceptions);
                AssertState(SceneKind.Title, "Title", "Shared", "Menu", "Map");
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(Find("Title")));
            }
            // Reuse the Map handle left by the failed cleanup so teardown can release it.
            await Controller.LoadAsync(SceneKind.Game);
        });

        [UnityTest]
        public IEnumerator CanceledPopupReportsBothCancellationAndCleanupFailure() => UniTask.ToCoroutine(async () =>
        {
            using var caller = new CancellationTokenSource();
            var failure = new InvalidOperationException("Popup cleanup failed");
            SceneHandle popup = default;
            using (new ProviderOverride
            {
                Unload = (_, handle) =>
                {
                    popup = handle;
                    throw failure;
                }
            })
            {
                var load = Controller.LoadAsync(PopupKind.Menu, caller.Token);
                caller.Cancel();
                var error = await ObserveFailure(load.AsUniTask());
                Assert.That(error, Is.TypeOf<AggregateException>());
                var errors = ((AggregateException)error).InnerExceptions;
                Assert.That(errors, Has.Count.EqualTo(2));
                Assert.That(errors[0], Is.InstanceOf<OperationCanceledException>());
                Assert.That(errors[1], Is.SameAs(failure));
            }
            var unload = Addressables.UnloadSceneAsync(popup, autoReleaseHandle: false);
            try
            {
                await unload.Task;
                Assert.That(unload.Status, Is.EqualTo(AsyncOperationStatus.Succeeded));
            }
            finally
            {
                Addressables.Release(unload);
            }
            AssertState(null);
        });

        // Only intercept the selected provider call. All other loads, activation, rollback and restoration
        // use the project's original provider. Addressables has no public setter after initialization.
        private sealed class ProviderOverride : ISceneProvider, IDisposable
        {
            private readonly object _instance = typeof(Addressables).GetProperty("Instance",
                BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
            private readonly FieldInfo _field;
            private readonly ISceneProvider _original;
            private readonly Action<AsyncOperationHandle, Exception>? _handler = ResourceManager.ExceptionHandler;
            public ISceneProvider Original => _original;

            public Func<ResourceManager, IResourceLocation, SceneHandle?>? Load;
            public Func<ResourceManager, SceneHandle, SceneHandle?>? Unload;

            public ProviderOverride(Exception? expected = null)
            {
                _field = _instance.GetType().GetField("SceneProvider")!;
                _original = (ISceneProvider)_field.GetValue(_instance);
                _field.SetValue(_instance, this);
                ResourceManager.ExceptionHandler = (handle, error) =>
                {
                    if (error != expected)
                    {
                        _handler?.Invoke(handle, error);
                    }
                };
            }

            public void Dispose()
            {
                _field.SetValue(_instance, _original);
                ResourceManager.ExceptionHandler = _handler;
            }

            public SceneHandle ProvideScene(ResourceManager manager, IResourceLocation location, LoadSceneMode mode, bool activate, int priority) =>
                _original.ProvideScene(manager, location, mode, activate, priority);

            public SceneHandle ProvideScene(ResourceManager manager, IResourceLocation location, LoadSceneParameters parameters, bool activate, int priority) =>
                _original.ProvideScene(manager, location, parameters, activate, priority);

            public SceneHandle ProvideScene(ResourceManager manager, IResourceLocation location, LoadSceneParameters parameters, SceneReleaseMode mode, bool activate, int priority) =>
                Load?.Invoke(manager, location) ?? _original.ProvideScene(manager, location, parameters, mode, activate, priority);

            public SceneHandle ReleaseScene(ResourceManager manager, SceneHandle handle) =>
                _original.ReleaseScene(manager, handle);

            public SceneHandle ReleaseScene(ResourceManager manager, SceneHandle handle, UnloadSceneOptions options) =>
                Unload?.Invoke(manager, handle) ?? _original.ReleaseScene(manager, handle, options);
        }
    }
}
#endif