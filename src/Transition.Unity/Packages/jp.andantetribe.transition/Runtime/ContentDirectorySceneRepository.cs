#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Loading;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Transition.SceneRepository;

namespace Transition
{
    /// <summary>
    /// A <see cref="SceneRepository{TSceneKind, TPopupKind}"/> that uses a Content Directory.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind> : ContentDirectorySceneRepository<TSceneKind, DefaultPopupKind> where TSceneKind : unmanaged, Enum
    {
        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(DefaultPopupKind _, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            throw new NotSupportedException("Popup loading requires a repository with an explicit popup kind.");
        }
    }

    /// <summary>
    /// A <see cref="SceneRepository{TSceneKind, TPopupKind}"/> that uses a Content Directory.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    /// <typeparam name="TPopupKind">Popup key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind, TPopupKind> : SceneRepository<TSceneKind, TPopupKind>
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
#pragma warning disable UAC1016
        [SerializeField]
        private Dictionary<TSceneKind, LoadableSceneId[]> _scenes = null!;

        [SerializeField]
        private Dictionary<TPopupKind, LoadableSceneId> _popups = null!;
#pragma warning restore UAC1016

        public override UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            if (!_scenes.TryGetValue(next, out var scenes))
            {
                throw new ArgumentException($"Next scene {next} is not registered.", nameof(next));
            }
            return scenes.Length == 0 ? UniTask.CompletedTask : LoadCoreAsync(Array.Empty<LoadableSceneId>(), scenes, cancellationToken);
        }

        public override UniTask LoadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            if (!_scenes.TryGetValue(current, out var currentScenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (!_scenes.TryGetValue(next, out var nextScenes))
            {
                throw new ArgumentException($"Next scene {next} is not registered.", nameof(next));
            }

            for (var i = 0; i < nextScenes.Length; i++)
            {
                if (ShouldLoadScene(currentScenes, nextScenes[i]))
                {
                    var remainingNextScenes = nextScenes.AsMemory(i);
                    return LoadCoreAsync(currentScenes, remainingNextScenes, cancellationToken);
                }
            }

            return UniTask.CompletedTask;
        }

        public override UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            if (!_scenes.TryGetValue(current, out var scenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            return scenes.Length == 0 ? UniTask.CompletedTask : UnloadCoreAsync(scenes, Array.Empty<LoadableSceneId>(), cancellationToken);
        }

        public override UniTask UnloadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            if (!_scenes.TryGetValue(current, out var currentScenes))
            {
                throw new ArgumentException($"Current scene {current} is not registered.", nameof(current));
            }
            if (!_scenes.TryGetValue(next, out var nextScenes))
            {
                throw new ArgumentException($"Next scene {next} is not registered.", nameof(next));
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

        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            if (!_popups.TryGetValue(kind, out var id))
            {
                throw new ArgumentException($"Popup {kind} is not registered.", nameof(kind));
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

        private static bool ShouldLoadScene(LoadableSceneId[] current, LoadableSceneId scene) =>
            Array.IndexOf(current, scene) < 0 || !SceneManager.GetSceneByLoadableSceneId(scene).isLoaded;

        private static async UniTask LoadCoreAsync(
            LoadableSceneId[] current,
            ReadOnlyMemory<LoadableSceneId> next,
            CancellationToken cancellationToken)
        {
            var operations = ArrayPool<AsyncOperation?>.Shared.Rent(next.Length);
            var tasks = ArrayPool<UniTask>.Shared.Rent(next.Length);
            var count = 0;
            var observed = 0;
            try
            {
                var parameters = new LoadSceneParameters(LoadSceneMode.Additive);
                var first = SceneManager.LoadSceneAsync(next.Span[0], parameters);
                var firstTask = LoadSingleAsync(first, cancellationToken).AsUniTask();
                operations[count] = first;
                tasks[count++] = firstTask;
                for (var i = 1; i < next.Length; i++)
                {
                    var scene = next.Span[i];
                    if (ShouldLoadScene(current, next.Span[i]))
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
                using var registration = cancellationToken.CanBeCanceled
                    ? cancellationToken.UnsafeRegister(static state =>
                        ReleaseActivations((AsyncOperation?[])state!), operations)
                    : default;
                while (observed < count)
                {
                    await tasks[observed++];
                    if (observed < count)
                    {
                        operations[observed]!.allowSceneActivation = true;
                    }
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

        private static async UniTask AwaitAllAsync(ReadOnlyMemory<UniTask> tasks, Exception? priorError)
        {
            List<Exception>? errors = null;
            for (var i = 0; i < tasks.Length; i++)
            {
                try
                {
                    await tasks.Span[i];
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            if (priorError != null)
            {
                if (errors == null)
                {
                    ExceptionDispatchInfo.Capture(priorError).Throw();
                }
                errors.Insert(0, priorError);
            }
            if (errors == null)
            {
                return;
            }
            if (errors.TrueForAll(static error => error is OperationCanceledException))
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }

        private sealed class PopupScope : IUniTaskAsyncDisposable
        {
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