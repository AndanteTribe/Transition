#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Transition
{
    /// <summary>
    /// Provides shared scene operations and defaults for repositories without popup support.
    /// </summary>
    public static class SceneRepository
    {
        /// <summary>
        /// Placeholder popup kind for repositories without popups.
        /// </summary>
        public enum DefaultPopupKind : byte
        {
            /// <summary>
            /// Represents the absence of a popup.
            /// </summary>
            Empty
        }

        /// <summary>
        /// Throws <see cref="NotSupportedException"/> unless the request is already canceled.
        /// </summary>
        public static UniTask<IUniTaskAsyncDisposable> LoadDefaultPopupAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            throw new NotSupportedException("Popup loading requires a repository with an explicit popup kind.");
        }

        /// <summary>
        /// Makes the first registered scene active once the entire group has loaded.
        /// </summary>
        internal static void SetActiveScene(in Scene scene)
        {
            if (scene != SceneManager.GetActiveScene() && !SceneManager.SetActiveScene(scene))
            {
                throw new InvalidOperationException($"Failed to make scene {scene.name} active.");
            }
        }

        internal static async UniTask AwaitAllAsync(ReadOnlyMemory<UniTask> tasks, Exception? priorError)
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
            if (errors.Count == 1 || errors.TrueForAll(static error => error is OperationCanceledException))
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }
    }

    /// <summary>
    /// Defines how to load and unload scene groups and popups.
    /// </summary>
    public abstract class SceneRepository<TSceneKind, TPopupKind> : ScriptableObject
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
        /// <summary>
        /// Whether to make the first registered scene active after loading a scene group.
        /// </summary>
        [SerializeField, Tooltip("Make the first registered scene active after loading a scene group.")]
        protected bool _setActiveScene = true;

        /// <summary>
        /// Returns a snapshot of loaded scenes in registration order, including shared scenes.
        /// Returns default (IsCreated is false) for unknown groups or when no scenes are loaded.
        /// </summary>
        /// <remarks>Dispose the returned array. With Allocator.Temp, use it within the current frame.</remarks>
        public abstract NativeArray<Scene> GetLoadedScenes(TSceneKind kind, Allocator allocator = Allocator.Temp);

        /// <summary>
        /// Loads any missing scenes in the requested group.
        /// </summary>
        public abstract UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads the next group while keeping the current group loaded.
        /// </summary>
        public abstract UniTask LoadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        /// <summary>
        /// Unloads all scenes in the current group.
        /// </summary>
        public abstract UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default);

        /// <summary>
        /// Unloads scenes in the current group that the next group does not use.
        /// </summary>
        public abstract UniTask UnloadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads a popup and returns a scope that unloads it on disposal.
        /// </summary>
        public abstract UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default);

        /// <summary>
        /// Unloads newly loaded scenes and rethrows the load error.
        /// </summary>
        public async UniTask RollbackAsync(TSceneKind? current, TSceneKind next, Exception loadException)
        {
            try
            {
                var task = current is { } keep
                    ? UnloadAsync(next, keep, CancellationToken.None)
                    : UnloadAsync(next, CancellationToken.None);
                await task;
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(loadException, cleanupError);
            }
            ExceptionDispatchInfo.Capture(loadException).Throw();
        }

        /// <summary>
        /// Restores the previous scene group and rethrows the unload error.
        /// </summary>
        public async UniTask RestoreAsync(TSceneKind current, TSceneKind? next, Exception unloadException)
        {
            Exception? restoreError = null;
            try
            {
                await LoadAsync(current, current, CancellationToken.None);
            }
            catch (Exception ex)
            {
                restoreError = ex;
            }
            try
            {
                if (next is { } discard)
                {
                    await UnloadAsync(discard, current, CancellationToken.None);
                }
            }
            catch (Exception cleanupError)
            {
                var exceptions = restoreError == null ? new[] { unloadException, cleanupError } : new[] { unloadException, restoreError, cleanupError };
                throw new AggregateException(exceptions);
            }
            if (restoreError != null)
            {
                throw new AggregateException(unloadException, restoreError);
            }
            ExceptionDispatchInfo.Capture(unloadException).Throw();
        }
    }
}