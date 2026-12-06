#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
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
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind> : ContentDirectorySceneRepository<TSceneKind, DefaultPopupKind> where TSceneKind : unmanaged, Enum
    {
        public override UniTask<PopupScope> LoadAsync(DefaultPopupKind _, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<PopupScope>(cancellationToken);
            }
            return UniTask.FromException<PopupScope>(new NotSupportedException("Popup loading requires a repository with an explicit popup kind."));
        }
    }

    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    /// <typeparam name="TPopupKind">Popup key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class ContentDirectorySceneRepository<TSceneKind, TPopupKind> : SceneRepository<TSceneKind, TPopupKind, Scene>
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
#pragma warning disable UAC1016
        [SerializeField]
        private Dictionary<TSceneKind, LoadableSceneId[]> _scenes = null!;

        [SerializeField]
        private Dictionary<TPopupKind, LoadableSceneId> _popups = null!;
#pragma warning restore UAC1016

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
                return UniTask.FromException(new ArgumentException($"Current scene {current} is not registered."));
            }
            if (!_scenes.TryGetValue(next, out var nextScenes))
            {
                return UniTask.FromException(new ArgumentException($"Next scene {next} is not registered."));
            }

            for (var i = 0; i < nextScenes.Length; i++)
            {
                if (ShouldLoadScene(currentScenes, nextScenes[i]))
                {
                    var remainingNextScenes = new ArraySegment<LoadableSceneId>(nextScenes, i, nextScenes.Length - i);
                    return LoadCoreAsync(currentScenes, remainingNextScenes, cancellationToken);
                }
            }

            return UniTask.CompletedTask;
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
                return UniTask.FromException(new ArgumentException($"Current scene {current} is not registered."));
            }
            if (!_scenes.TryGetValue(next, out var nextScenes))
            {
                return UniTask.FromException(new ArgumentException($"Next scene {next} is not registered."));
            }

            for (var i = 0; i < currentScenes.Length; i++)
            {
                if (Array.IndexOf(nextScenes, currentScenes[i]) < 0)
                {
                    var remaining = new ArraySegment<LoadableSceneId>(currentScenes, i, currentScenes.Length - i);
                    return UnloadCoreAsync(remaining, nextScenes, cancellationToken);
                }
            }

            return UniTask.CompletedTask;
        }

        public override UniTask<PopupScope> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<PopupScope>(cancellationToken);
            }
            if (!_popups.TryGetValue(kind, out var id))
            {
                return UniTask.FromException<PopupScope>(new ArgumentException($"Popup {kind} is not registered.", nameof(kind)));
            }
            return LoadPopupAsync(id, this, cancellationToken);

            static async UniTask<PopupScope> LoadPopupAsync(
                LoadableSceneId id,
                ContentDirectorySceneRepository<TSceneKind, TPopupKind> repository,
                CancellationToken cancellationToken)
            {
                var scene = await LoadSingleAsync(id, cancellationToken);
                return new PopupScope(repository, scene);
            }
        }

        protected override UniTask UnloadPopupAsync(Scene handle) => UnloadSingleAsync(handle, CancellationToken.None);

        #region LoadImplementation

        private static bool ShouldLoadScene(LoadableSceneId[] current, LoadableSceneId scene) =>
            Array.IndexOf(current, scene) < 0 || !SceneManager.GetSceneByLoadableSceneId(scene).isLoaded;

        private static UniTask LoadCoreAsync(
            LoadableSceneId[] current,
            ArraySegment<LoadableSceneId> next,
            CancellationToken cancellationToken)
        {
            var tasks = ArrayPool<UniTask>.Shared.Rent(next.Count);
            var taskCount = 0;
            try
            {
                tasks[taskCount] = LoadSingleAsync(next[0], cancellationToken).AsUniTask();
                taskCount++;
                for (var i = 1; i < next.Count; i++)
                {
                    var scene = next[i];
                    if (ShouldLoadScene(current, scene))
                    {
                        tasks[taskCount] = LoadSingleAsync(scene, cancellationToken).AsUniTask();
                        taskCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                return AwaitAllAsync(tasks, taskCount, ex);
            }

            return AwaitAllAsync(tasks, taskCount);
        }

        private static async UniTask<Scene> LoadSingleAsync(LoadableSceneId scene, CancellationToken cancellationToken)
        {
            var operation = SceneManager.LoadSceneAsync(scene, new LoadSceneParameters(LoadSceneMode.Additive));
            if (operation == null)
            {
                throw new InvalidOperationException($"Failed to load scene {scene}.");
            }

            // Capture this additive instance before yielding; the same scene ID can be opened more than once.
            var loadedScene = SceneManager.GetSceneAt(SceneManager.sceneCount - 1);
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
                throw new InvalidOperationException($"Failed to load scene {scene}.");
            }

            return loadedScene;
        }

        #endregion

        #region UnloadImplementation

        private static UniTask UnloadCoreAsync(
            ArraySegment<LoadableSceneId> remaining, LoadableSceneId[] next, CancellationToken cancellationToken)
        {
            var tasks = ArrayPool<UniTask>.Shared.Rent(remaining.Count);
            var taskCount = 0;
            try
            {
                tasks[taskCount] = UnloadSingleAsync(remaining[0], cancellationToken);
                taskCount++;
                foreach (var id in remaining.Slice(1))
                {
                    if (Array.IndexOf(next, id) < 0)
                    {
                        tasks[taskCount] = UnloadSingleAsync(id, cancellationToken);
                        taskCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                return AwaitAllAsync(tasks, taskCount, ex);
            }

            return AwaitAllAsync(tasks, taskCount);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static UniTask UnloadSingleAsync(LoadableSceneId id, CancellationToken cancellationToken) =>
            UnloadSingleAsync(SceneManager.GetSceneByLoadableSceneId(id), cancellationToken);

        private static async UniTask UnloadSingleAsync(Scene scene, CancellationToken cancellationToken)
        {
            if (!scene.isLoaded)
            {
                return;
            }

            var operation = SceneManager.UnloadSceneAsync(scene);
            if (operation == null)
            {
                throw new InvalidOperationException($"Failed to unload scene {scene.name}.");
            }

            // An unload cannot be canceled once started.
            await operation.ToUniTask();
            if (scene.isLoaded)
            {
                throw new InvalidOperationException($"Failed to unload scene {scene.name}.");
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        #endregion

        private static async UniTask AwaitAllAsync(UniTask[] tasks, int taskCount, Exception? startError = null)
        {
            List<Exception>? errors = null;
            try
            {
                for (var i = 0; i < taskCount; i++)
                {
                    try
                    {
                        await tasks[i];
                    }
                    catch (Exception ex)
                    {
                        (errors ??= new List<Exception>()).Add(ex);
                    }
                }
            }
            finally
            {
                Array.Clear(tasks, 0, taskCount);
                ArrayPool<UniTask>.Shared.Return(tasks);
            }

            if (startError != null)
            {
                if (errors == null)
                {
                    ExceptionDispatchInfo.Capture(startError).Throw();
                }
                errors.Add(startError);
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
    }
}
