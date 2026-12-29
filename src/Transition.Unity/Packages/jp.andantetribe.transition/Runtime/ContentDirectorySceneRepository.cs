#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Collections;
using Unity.Loading;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Transition.SceneRepository;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Transition
{
    internal interface IContentDirectorySceneRepository
    {
        BuildCompression Compression { get; }
    }

    /// <summary>
    /// Loads scene groups from a Content Directory without popup support.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind> : ContentDirectorySceneRepository<TSceneKind, DefaultPopupKind> where TSceneKind : unmanaged, Enum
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
    /// Loads scene groups and popups from a Content Directory.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    /// <typeparam name="TPopupKind">Popup key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind, TPopupKind>
        : SceneRepository<TSceneKind, TPopupKind>, IContentDirectorySceneRepository
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
#pragma warning disable UAC1016
        [SerializeField]
        private Dictionary<TSceneKind, LoadableSceneId[]> _scenes = null!;

        [SerializeField]
        private Dictionary<TPopupKind, LoadableSceneId> _popups = null!;
#pragma warning restore UAC1016

        /// <summary>
        /// Compression used to build this repository's Content Directory. Repositories with the same
        /// setting share a directory. Defaults to <see cref="BuildCompression.LZ4"/>.
        /// </summary>
        public virtual BuildCompression Compression => BuildCompression.LZ4;

        /// <summary>
        /// Returns the first matching repository for these scene and popup kinds, or null if none exists.
        /// </summary>
        /// <param name="name">Case-sensitive asset name without the extension. An empty string matches any name.</param>
        public static ContentDirectorySceneRepository<TSceneKind, TPopupKind>? Load(string name = "")
        {
#if UNITY_EDITOR
            var repositoryType = typeof(ContentDirectorySceneRepository<TSceneKind, TPopupKind>);
            foreach (var guid in ContentDirectorySceneRepositoryInitializer.FindRepositoryGuids())
            {
                if (!repositoryType.IsAssignableFrom(AssetDatabase.GetMainAssetTypeFromGUID(guid)))
                {
                    continue;
                }
                var repository = AssetDatabase.LoadAssetByGUID<ContentDirectorySceneRepository<TSceneKind, TPopupKind>>(guid);
                if (repository != null && (name == "" || repository.name == name))
                {
                    return repository;
                }
            }
            return null;
#else
            return ContentDirectorySceneRepositoryInitializer.FindRootAsset<ContentDirectorySceneRepository<TSceneKind, TPopupKind>>(name);
#endif
        }

        /// <inheritdoc/>
        public override NativeArray<Scene> GetLoadedScenes(TSceneKind kind, Allocator allocator = Allocator.Temp)
        {
            if (!_scenes.TryGetValue(kind, out var ids) || ids is not { Length: > 0 })
            {
                return default;
            }

            var buffer = (Span<Scene>)stackalloc Scene[ids.Length];
            var count = 0;
            foreach (var id in ids.AsSpan())
            {
                var scene = SceneManager.GetSceneByLoadableSceneId(id);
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
            if (!_scenes.TryGetValue(next, out var nextScenes))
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
            while (start < nextScenes.Length && !ShouldLoadScene(nextScenes[start]))
            {
                start++;
            }
            LoadableSceneId? first = _setActiveScene ? nextScenes[0] : null;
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
            if (!_scenes.ContainsKey(current))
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
            if (!_scenes.TryGetValue(current, out var scenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            return scenes.Length == 0 ? UniTask.CompletedTask : UnloadCoreAsync(scenes, Array.Empty<LoadableSceneId>(), cancellationToken);
        }

        /// <summary>
        /// Unloads scenes in the current group that the next group does not use.
        /// </summary>
        public override UniTask UnloadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            if (!_scenes.TryGetValue(current, out var currentScenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (!_scenes.TryGetValue(next, out var nextScenes))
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
            if (!_popups.TryGetValue(kind, out var id))
            {
                throw new ArgumentException($"Popup {kind} is not registered.", nameof(kind));
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            return LoadPopupAsync(id, cancellationToken);

            static async UniTask<IUniTaskAsyncDisposable> LoadPopupAsync(
                LoadableSceneId id,
                CancellationToken cancellationToken)
            {
                var operation = SceneManager.LoadSceneAsync(id, new LoadSceneParameters(LoadSceneMode.Additive));
                var scene = await LoadSingleAsync(operation, cancellationToken);
                return PopupScope.Create(scene);
            }
        }

        #region LoadImplementation

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool ShouldLoadScene(LoadableSceneId scene) =>
            !SceneManager.GetSceneByLoadableSceneId(scene).isLoaded;

        private static async UniTask LoadCoreAsync(
            ReadOnlyMemory<LoadableSceneId> next,
            LoadableSceneId? firstRegistered,
            CancellationToken cancellationToken)
        {
            var parameters = new LoadSceneParameters(LoadSceneMode.Additive);
            if (next.Length <= 1)
            {
                if (next.Length == 1)
                {
                    await LoadSingleAsync(SceneManager.LoadSceneAsync(next.Span[0], parameters), cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (firstRegistered.HasValue)
                {
                    SetActiveScene(SceneManager.GetSceneByLoadableSceneId(firstRegistered.Value));
                }
                return;
            }

            var operations = ArrayPool<AsyncOperation?>.Shared.Rent(next.Length);
            var tasks = ArrayPool<UniTask>.Shared.Rent(next.Length);
            var count = 0;
            var observed = 0;
            try
            {
                var first = SceneManager.LoadSceneAsync(next.Span[0], parameters);
                var firstTask = LoadSingleAsync(first, cancellationToken).AsUniTask();
                operations[count] = first;
                tasks[count++] = firstTask;
                for (var i = 1; i < next.Length; i++)
                {
                    var scene = next.Span[i];
                    if (ShouldLoadScene(scene))
                    {
                        var operation = SceneManager.LoadSceneAsync(scene, parameters);
                        var task = LoadSingleAsync(operation, cancellationToken).AsUniTask();
                        operations[count] = operation;
                        tasks[count++] = task;
                        operation.allowSceneActivation = false;
                    }
                }

                if (count < operations.Length)
                {
                    operations[count] = null;
                }

                // A canceled load waits for its cleanup unload. Open the gates on the Unity thread
                // so that unload isn't queued behind a scene still waiting for activation.
                using var registration = count > 1 && cancellationToken.CanBeCanceled
                    ? cancellationToken.UnsafeRegister(static state => ReleaseActivations((AsyncOperation?[])state!), operations)
                    : default;
                // The first scene activates on load.
                await tasks[observed++];
                while (observed < count)
                {
                    operations[observed]!.allowSceneActivation = true;
                    await tasks[observed++];
                }
            }
            catch (Exception ex)
            {
                ReleaseActivations(new ReadOnlyMemory<AsyncOperation?>(operations, observed, count - observed));
                await AwaitAllAsync(tasks.AsMemory(observed, count - observed), ex);
            }
            finally
            {
                Array.Clear(operations, 0, count);
                ArrayPool<AsyncOperation?>.Shared.Return(operations);
                Array.Clear(tasks, 0, count);
                ArrayPool<UniTask>.Shared.Return(tasks);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (firstRegistered.HasValue)
            {
                SetActiveScene(SceneManager.GetSceneByLoadableSceneId(firstRegistered.Value));
            }

            static void ReleaseActivations(ReadOnlyMemory<AsyncOperation?> pending)
            {
                foreach (var operation in pending.Span)
                {
                    if (operation == null)
                    {
                        break;
                    }

                    operation.allowSceneActivation = true;
                }
            }
        }

        private static UniTask<Scene> LoadSingleAsync([NotNull] AsyncOperation? operation, CancellationToken cancellationToken)
        {
            if (operation == null)
            {
                throw new InvalidOperationException("Unity did not start the scene load.");
            }
            return LoadSingleCoreAsync(operation, cancellationToken);

            static async UniTask<Scene> LoadSingleCoreAsync(AsyncOperation operation, CancellationToken cancellationToken)
            {
                // Capture this additive instance before yielding; the same scene ID can be opened more than once.
                var loadedScene = SceneManager.GetSceneAt(SceneManager.sceneCount - 1);
                var sceneId = loadedScene.loadableSceneId;
                try
                {
                    await operation.ToUniTask(cancellationToken: cancellationToken);
                }
                catch (Exception loadError)
                {
                    try
                    {
                        // Unity scene loads cannot be canceled once started.
                        await operation.ToUniTask();
                        await UnloadSingleAsync(loadedScene, CancellationToken.None);
                    }
                    catch (Exception cleanupError)
                    {
                        throw new AggregateException(loadError, cleanupError);
                    }
                    throw;
                }

                if (!loadedScene.isLoaded)
                {
                    throw new InvalidOperationException($"Failed to load scene {sceneId}.");
                }

                return loadedScene;
            }
        }

        #endregion

        #region UnloadImplementation

        private static UniTask UnloadCoreAsync(
            ReadOnlySpan<LoadableSceneId> remaining, LoadableSceneId[] next, CancellationToken cancellationToken)
        {
            if (remaining.Length == 1)
            {
                return UnloadSingleAsync(remaining[0], cancellationToken);
            }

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
        private static UniTask UnloadSingleAsync(LoadableSceneId id, CancellationToken cancellationToken) =>
            UnloadSingleAsync(SceneManager.GetSceneByLoadableSceneId(id), cancellationToken);

        private static UniTask UnloadSingleAsync(Scene scene, CancellationToken cancellationToken)
        {
            if (!scene.isLoaded)
            {
                return UniTask.CompletedTask;
            }

            AsyncOperation? operation;
            try
            {
                operation = SceneManager.UnloadSceneAsync(scene);
            }
            catch (Exception ex)
            {
                return UniTask.FromException(ex);
            }

            if (operation == null)
            {
                return UniTask.FromException(new InvalidOperationException($"Failed to unload scene {scene.name}."));
            }
            return UnloadSingleCoreAsync(scene, operation, cancellationToken);

            static async UniTask UnloadSingleCoreAsync(Scene scene, AsyncOperation operation, CancellationToken cancellationToken)
            {
                // An unload cannot be canceled once started.
                await operation.ToUniTask();
                if (scene.isLoaded)
                {
                    throw new InvalidOperationException($"Failed to unload scene {scene.name}.");
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        #endregion

        private sealed class PopupScope : IUniTaskAsyncDisposable
        {
            [NoAutoStaticsCleanup] // Pooled scopes no longer hold a scene.
            private static PopupScope? s_head;
            private PopupScope? _next;
            private Scene? _scene;

            public static PopupScope Create(Scene scene)
            {
                var scope = s_head ?? new PopupScope();
                s_head = scope._next;
                scope._next = null;
                scope._scene = scene;
                return scope;
            }

            public UniTask DisposeAsync()
            {
                if (_scene is not { } scene)
                {
                    return default;
                }
                _scene = null;
                _next = s_head;
                s_head = this;
                return UnloadSingleAsync(scene, CancellationToken.None);
            }
        }
    }
}