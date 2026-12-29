#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Pool;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using static Transition.SceneRepository;

namespace Transition
{
    /// <summary>
    /// Loads scene groups through Addressables without popup support.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class AddressableSceneRepository<TSceneKind> : AddressableSceneRepository<TSceneKind, DefaultPopupKind> where TSceneKind : unmanaged, Enum
    {
        /// <summary>
        /// Rejects popup requests because this repository has no popup kind.
        /// </summary>
        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(DefaultPopupKind _, CancellationToken cancellationToken = default)
        {
            return LoadDefaultPopupAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Loads scene groups and popups through Addressables.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    /// <typeparam name="TPopupKind">Popup key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class AddressableSceneRepository<TSceneKind, TPopupKind> : SceneRepository<TSceneKind, TPopupKind>, ISerializationCallbackReceiver
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
#pragma warning disable UAC1016
        [SerializeField]
        private Dictionary<TSceneKind, SceneReference[]>? _scenes;

        [SerializeField]
        private Dictionary<TPopupKind, SceneReference>? _popups;
#pragma warning restore UAC1016

        /// <inheritdoc/>
        public override NativeArray<Scene> GetLoadedScenes(TSceneKind kind, Allocator allocator = Allocator.Temp)
        {
            if (_scenes?.TryGetValue(kind, out var scenes) is not true || scenes is not { Length: > 0 })
            {
                return default;
            }

            var buffer = (Span<Scene>)stackalloc Scene[scenes.Length];
            var count = 0;
            foreach (var reference in scenes.AsSpan())
            {
                if (reference is not { Scene: { } asset })
                {
                    continue;
                }
                var operation = asset.OperationHandle;
                if (!operation.IsValid() || !operation.IsDone || operation.Status != AsyncOperationStatus.Succeeded)
                {
                    continue;
                }
                var scene = operation.Convert<SceneInstance>().Result.Scene;
                if (scene.IsValid() && scene.isLoaded)
                {
                    buffer[count++] = scene;
                }
            }

            if (count == 0)
            {
                return default;
            }

            var result = new NativeArray<Scene>(count, allocator, NativeArrayOptions.UninitializedMemory);
            buffer[..count].CopyTo(result.AsSpan());
            return result;
        }

        /// <summary>
        /// Loads any missing scenes in the requested group.
        /// </summary>
        public override UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default)
        {
            if (!TryGetScenes(next, out var nextScenes))
            {
                throw new ArgumentException($"Next scene {next} is not registered.", nameof(next));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }

            if (nextScenes.Length == 0)
            {
                return UniTask.CompletedTask;
            }

            var start = 0;
            while (start < nextScenes.Length && !ShouldLoadScene(nextScenes[start].Scene!))
            {
                start++;
            }
            AssetSceneReference? first = _setActiveScene ? nextScenes[0].Scene : null;
            return LoadCoreAsync(nextScenes.AsMemory(start), first, cancellationToken);
        }

        /// <summary>
        /// Validates the current group and loads any missing scenes in the next group.
        /// </summary>
        public override UniTask LoadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetScenes(current, out _))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            return LoadAsync(next, cancellationToken);
        }

        /// <summary>
        /// Unloads all scenes in the current group.
        /// </summary>
        public override UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default)
        {
            if (!TryGetScenes(current, out var scenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            return scenes.Length == 0 ? UniTask.CompletedTask : UnloadCoreAsync(scenes, Array.Empty<SceneReference>(), cancellationToken);
        }

        /// <summary>
        /// Unloads scenes in the current group that the next group does not use.
        /// </summary>
        public override UniTask UnloadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetScenes(current, out var currentScenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (!TryGetScenes(next, out var nextScenes))
            {
                throw new ArgumentException($"Next scene {next} is not registered.", nameof(next));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }

            for (var i = 0; i < currentScenes.Length; i++)
            {
                if (Array.IndexOf(nextScenes, currentScenes[i]) < 0)
                {
                    var remaining = currentScenes.AsSpan(i);
                    return UnloadCoreAsync(remaining, nextScenes, cancellationToken);
                }
            }

            return UniTask.CompletedTask;
        }

        /// <summary>
        /// Loads a popup and returns a scope that unloads it on disposal.
        /// </summary>
        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default)
        {
            if (_popups?.TryGetValue(kind, out var reference) is not true
                || reference is not { IsAssigned: true, Scene: { } id })
            {
                throw new ArgumentException($"Popup {kind} is not registered.", nameof(kind));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            return LoadPopupAsync(id, cancellationToken);

            static async UniTask<IUniTaskAsyncDisposable> LoadPopupAsync(
                AssetSceneReference id,
                CancellationToken cancellationToken)
            {
                // Each popup owns its handle, even when several instances share the same reference.
                var operation = Addressables.LoadSceneAsync(id, LoadSceneMode.Additive);
                var instance = await LoadSingleAsync(operation, cancellationToken);
                if (!instance.Scene.isLoaded)
                {
                    var loadError = new InvalidOperationException($"Failed to load scene {operation.DebugName}.");
                    try
                    {
                        Addressables.Release(operation);
                        await operation.WaitForReleaseAsync();
                    }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException(loadError, cleanupError);
                    }
                    throw loadError;
                }
                return PopupScope.Create(operation);
            }
        }

        private bool TryGetScenes(TSceneKind kind, out SceneReference[] scenes)
        {
            if (_scenes?.TryGetValue(kind, out scenes) is not true || scenes == null)
            {
                scenes = Array.Empty<SceneReference>();
                return false;
            }
            return Array.TrueForAll(scenes, static reference => reference is { IsAssigned: true });
        }

        #region LoadImplementation

        // The shared reference rejects another load until its handle is released, even before activation.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool ShouldLoadScene(AssetSceneReference scene) => !scene.IsValid();

        private static async UniTask LoadCoreAsync(
            ReadOnlyMemory<SceneReference> next,
            AssetSceneReference? firstRegistered,
            CancellationToken cancellationToken)
        {
            if (next.IsEmpty)
            {
                if (firstRegistered != null)
                {
                    SetActiveScene(firstRegistered.OperationHandle.Convert<SceneInstance>().Result.Scene);
                }
                return;
            }

            var operations = ArrayPool<AsyncOperationHandle<SceneInstance>>.Shared.Rent(next.Length);
            var count = 0;
            var observed = 0;
            List<Exception>? errors = null;
            try
            {
                var first = next.Span[0].Scene!.LoadSceneAsync(LoadSceneMode.Additive);
                operations[count++] = first;
                using var _ = ListPool<AssetSceneReference>.Get(out var scenes);
                for (var i = 1; i < next.Length; i++)
                {
                    var scene = next.Span[i].Scene!;
                    if (ShouldLoadScene(scene))
                    {
                        scenes.Add(scene);
                    }
                }
                using var __ = ListPool<AsyncOperationHandle>.Get(out var dependencies);
                var preloadTask = PreloadDependenciesAsync(scenes, dependencies, cancellationToken);

                // The first scene activates on load.
                try
                {
                    var operation = operations[observed++];
                    var instance = await LoadSingleAsync(operation, CancellationToken.None);
                    if (!instance.Scene.isLoaded)
                    {
                        var error = new InvalidOperationException($"Failed to load scene {operation.DebugName}.");
                        (errors ??= new List<Exception>()).Add(error);
                        Addressables.Release(operation);
                        await operation.WaitForReleaseAsync();
                    }
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }

                try
                {
                    await preloadTask;
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        foreach (var scene in scenes)
                        {
                            var operation = scene.LoadSceneAsync(LoadSceneMode.Additive, activateOnLoad: false);
                            operations[count++] = operation;
                        }
                    }
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
                finally
                {
                    foreach (var dependency in dependencies)
                    {
                        Addressables.Release(dependency);
                    }
                }

                // Even after a failure, deferred scenes must activate before rollback can unload them.
                while (observed < count)
                {
                    try
                    {
                        var operation = operations[observed++];
                        var instance = await LoadSingleAsync(operation, CancellationToken.None);
                        await instance.ActivateAsync().ToUniTask();
                        if (!instance.Scene.isLoaded)
                        {
                            var error = new InvalidOperationException($"Failed to load scene {operation.DebugName}.");
                            (errors ??= new List<Exception>()).Add(error);
                            Addressables.Release(operation);
                            await operation.WaitForReleaseAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        (errors ??= new List<Exception>()).Add(ex);
                    }
                }
            }
            finally
            {
                Array.Clear(operations, 0, count);
                ArrayPool<AsyncOperationHandle<SceneInstance>>.Shared.Return(operations);
            }

            if (errors != null)
            {
                if (errors.Count == 1 || errors.TrueForAll(static error => error is OperationCanceledException))
                {
                    ExceptionDispatchInfo.Capture(errors[0]).Throw();
                }
                throw new AggregateException(errors);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (firstRegistered != null)
            {
                SetActiveScene(firstRegistered.OperationHandle.Convert<SceneInstance>().Result.Scene);
            }
        }

        // A later scene reaching its activation gate first would block earlier loads on Unity's queue.
        private static async UniTask PreloadDependenciesAsync(
            IReadOnlyCollection<AssetSceneReference> scenes,
            IList<AsyncOperationHandle> dependencies,
            CancellationToken cancellationToken)
        {
            if (scenes.Count == 0)
            {
                return;
            }

            List<Exception>? errors = null;
            var locations = Addressables.LoadResourceLocationsAsync(scenes, Addressables.MergeMode.Union, typeof(SceneInstance));
            try
            {
                var result = await locations.ToUniTask();
                cancellationToken.ThrowIfCancellationRequested();
                var manager = Addressables.ResourceManager;
                for (var i = 0; i < result.Count; i++)
                {
                    var location = result[i];
                    if (!location.HasDependencies)
                    {
                        continue;
                    }

                    // Use SceneProvider's dependency type so the scene acquires the cached operations.
                    var resources = location.Dependencies;
                    var provider = manager.GetResourceProvider(null, resources[0]) as ResourceProviderBase;
                    var type = provider?.SceneDependencyResourceType;
#if UNITY_EDITOR
                    if (type == typeof(UnityEditor.SceneAsset))
                    {
                        dependencies.Add(manager.CreateGroupOperation<UnityEditor.SceneAsset>(resources));
                        continue;
                    }
#endif
                    dependencies.Add(type == typeof(UnityEngine.Object)
                        ? manager.CreateGroupOperation<UnityEngine.Object>(resources)
                        : manager.CreateGroupOperation<IAssetBundleResource>(resources));
                }
            }
            catch (Exception ex) when (dependencies.Count > 0)
            {
                errors = new List<Exception> { ex };
            }
            finally
            {
                Addressables.Release(locations);
            }

            for (var i = 0; i < dependencies.Count; i++)
            {
                try
                {
                    await dependencies[i].ToUniTask();
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }
            if (errors != null)
            {
                if (errors.Count == 1)
                {
                    ExceptionDispatchInfo.Capture(errors[0]).Throw();
                }
                throw new AggregateException(errors);
            }
        }

        private static async UniTask<SceneInstance> LoadSingleAsync(AsyncOperationHandle<SceneInstance> handle, CancellationToken cancellationToken)
        {
            try
            {
                // UniTask 2.5.11 otherwise pools a canceled source while its Completed callback is still attached.
                var instance = await handle.ToUniTask(cancelImmediately: true, cancellationToken: cancellationToken);
                if (!instance.Scene.IsValid())
                {
                    throw new InvalidOperationException($"Failed to load scene {handle.DebugName}.");
                }
                return instance;
            }
            catch (Exception loadError) when (handle.IsValid())
            {
                try
                {
                    try
                    {
                        // Cancellation stops the wait, not the issued load.
                        if (cancellationToken.IsCancellationRequested)
                        {
                            await handle.ToUniTask();
                        }
                    }
                    finally
                    {
                        if (handle.Status == AsyncOperationStatus.Failed || !handle.Result.Scene.IsValid())
                        {
                            Addressables.Release(handle);
                            await handle.WaitForReleaseAsync();
                        }
                        else
                        {
                            // Deferred scenes remain with the caller for activation before rollback.
                            await UnloadSingleAsync(handle, CancellationToken.None);
                        }
                    }
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException(loadError, cleanupError);
                }
                throw;
            }
        }

        #endregion

        #region UnloadImplementation

        private static UniTask UnloadCoreAsync(
            ReadOnlySpan<SceneReference> remaining, SceneReference[] next, CancellationToken cancellationToken)
        {
            var tasks = ArrayPool<UniTask>.Shared.Rent(remaining.Length);
            var taskCount = 0;
            try
            {
                for (var i = remaining.Length - 1; i > 0; i--)
                {
                    var id = remaining[i];
                    if (Array.IndexOf(next, id) < 0)
                    {
                        tasks[taskCount] = UnloadSingleAsync(id, cancellationToken);
                        taskCount++;
                    }
                }
                tasks[taskCount] = UnloadSingleAsync(remaining[0], cancellationToken);
                taskCount++;
            }
            catch (Exception ex)
            {
                return AwaitUnloadsAsync(tasks, taskCount, ex);
            }

            return AwaitUnloadsAsync(tasks, taskCount);

            static async UniTask AwaitUnloadsAsync(UniTask[] tasks, int taskCount, Exception? startError = null)
            {
                try
                {
                    await AwaitAllAsync(tasks.AsMemory(0, taskCount), startError);
                }
                finally
                {
                    Array.Clear(tasks, 0, taskCount);
                    ArrayPool<UniTask>.Shared.Return(tasks);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static UniTask UnloadSingleAsync(SceneReference reference, CancellationToken cancellationToken) =>
            UnloadSingleAsync(reference.Scene!.OperationHandle, cancellationToken);

        private static UniTask UnloadSingleAsync(AsyncOperationHandle operation, CancellationToken cancellationToken)
        {
            if (!operation.IsValid() || operation.Status != AsyncOperationStatus.Succeeded)
            {
                return UniTask.CompletedTask;
            }

            var handle = operation.Convert<SceneInstance>();
            var scene = handle.Result.Scene;
            if (!scene.isLoaded)
            {
                return UniTask.CompletedTask;
            }

            AsyncOperationHandle<SceneInstance> unload;
            try
            {
                unload = Addressables.UnloadSceneAsync(handle, autoReleaseHandle: false);
            }
            catch (Exception ex)
            {
                return UniTask.FromException(ex);
            }

            if (!unload.IsValid())
            {
                return UniTask.FromException(new InvalidOperationException($"Failed to unload scene {scene.name}."));
            }
            return UnloadSingleCoreAsync(scene, handle, unload, cancellationToken);

            static async UniTask UnloadSingleCoreAsync(
                Scene scene,
                AsyncOperationHandle<SceneInstance> handle,
                AsyncOperationHandle<SceneInstance> unload,
                CancellationToken cancellationToken)
            {
                try
                {
                    // An unload cannot be canceled once started.
                    await unload.ToUniTask();
                }
                catch (Exception unloadError)
                {
                    try
                    {
                        Addressables.Release(unload);
                        await unload.WaitForReleaseAsync();
                    }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException(unloadError, cleanupError);
                    }
                    throw;
                }
                Addressables.Release(unload);
                if (scene.isLoaded)
                {
                    throw new InvalidOperationException($"Failed to unload scene {scene.name}.");
                }

                // The provider releases the load handle. Other references can still prevent a reload.
                await handle.WaitForReleaseAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        #endregion

        private sealed class PopupScope : IUniTaskAsyncDisposable
        {
            [NoAutoStaticsCleanup] // Pooled scopes no longer hold a handle.
            private static PopupScope? s_head;
            private PopupScope? _next;
            private AsyncOperationHandle<SceneInstance>? _handle;

            public static PopupScope Create(AsyncOperationHandle<SceneInstance> handle)
            {
                var scope = s_head ?? new PopupScope();
                s_head = scope._next;
                scope._next = null;
                scope._handle = handle;
                return scope;
            }

            public UniTask DisposeAsync()
            {
                if (_handle is not { } handle)
                {
                    return default;
                }
                _handle = null;
                _next = s_head;
                s_head = this;
                return UnloadSingleAsync(handle, CancellationToken.None);
            }
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
            var scenes = new HashSet<AssetSceneReference>();
            if (_scenes != null)
            {
                foreach (var group in _scenes.Values)
                {
                    foreach (var registration in group.AsSpan())
                    {
                        ShareScene(scenes, registration);
                    }
                }
            }
            if (typeof(TPopupKind) != typeof(DefaultPopupKind) && _popups != null)
            {
                foreach (var registration in _popups.Values)
                {
                    ShareScene(scenes, registration);
                }
            }

            static void ShareScene(HashSet<AssetSceneReference> scenes, SceneReference? registration)
            {
                if (registration is not { IsAssigned: true, Scene: { } scene })
                {
                    return;
                }
                if (scenes.TryGetValue(scene, out var shared))
                {
                    registration.Scene = shared;
                }
                else
                {
                    scenes.Add(scene);
                }
            }
        }

        void ISerializationCallbackReceiver.OnAfterDeserialize() { }
    }
}
#endif