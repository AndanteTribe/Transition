#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using UniTaskPlus;
using UnityEngine.SceneManagement;

namespace Transition
{
    /// <summary>
    /// Controls scene transitions without popup support.
    /// </summary>
    /// <remarks>Call these methods and cancel their tokens on Unity's main thread.</remarks>
    public sealed class SceneController<TSceneKind> where TSceneKind : unmanaged, Enum
    {
        private readonly SceneController<TSceneKind, SceneRepository.DefaultPopupKind> _controller;

        /// <inheritdoc cref="SceneController{TSceneKind, TPopupKind}.CurrentScene"/>
        public TSceneKind? CurrentScene
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _controller.CurrentScene;
        }

        /// <summary>
        /// Creates a controller that uses the specified scene repository.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="repository"/> is null.</exception>
        public SceneController(SceneRepository<TSceneKind, SceneRepository.DefaultPopupKind> repository) =>
            _controller = new(repository);

        /// <inheritdoc cref="SceneController{TSceneKind, TPopupKind}.LoadAsync(TSceneKind, CancellationToken)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public UniTask LoadAsync(TSceneKind sceneName, CancellationToken cancellationToken = default) =>
            _controller.LoadAsync(sceneName, cancellationToken);

        /// <inheritdoc cref="SceneController{TSceneKind, TPopupKind}.UnloadAllAsync"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public UniTask UnloadAllAsync(CancellationToken cancellationToken = default) =>
            _controller.UnloadAllAsync(cancellationToken);

        /// <inheritdoc cref="SceneController{TSceneKind, TPopupKind}.RestartAsync"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public UniTask RestartAsync(bool forceImmediate, CancellationToken cancellationToken = default) =>
            _controller.RestartAsync(forceImmediate, cancellationToken);
    }

    /// <summary>
    /// Controls scene transitions and popup loads using a scene repository.
    /// </summary>
    /// <remarks>Call these methods and cancel their tokens on Unity's main thread.</remarks>
    public sealed class SceneController<TSceneKind, TPopupKind>
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
        private readonly SceneRepository<TSceneKind, TPopupKind> _repository;
        private readonly UniTaskSemaphore _semaphore = new(1, 1);
        private CancellationTokenSource _forceRestartSource = new();

        /// <summary>
        /// The last completed scene kind, or null when no scene kind is active.
        /// </summary>
        public TSceneKind? CurrentScene { get; private set; }

        /// <summary>
        /// Creates a controller that uses the specified scene repository.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="repository"/> is null.</exception>
        public SceneController(SceneRepository<TSceneKind, TPopupKind> repository) =>
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));

        /// <summary>
        /// Switches to the requested scene group, keeping shared scenes loaded.
        /// </summary>
        public UniTask LoadAsync(TSceneKind sceneName, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            var poolScope = CancellationTokenSourcePool.Rent(cancellationToken, _forceRestartSource.Token, out var source);
            return LoadCoreAsync(this, sceneName, poolScope, source.Token);

            static async UniTask LoadCoreAsync(
                SceneController<TSceneKind, TPopupKind> self,
                TSceneKind target,
                CancellationTokenSourcePool.PoolScope poolScope,
                CancellationToken cancellationToken)
            {
                using var _ = poolScope;
                using var __ = await self._semaphore.WaitScopeAsync(cancellationToken);

                // The repository validates the kinds before starting any Unity operations.
                var load = self.CurrentScene is { } from
                    ? self._repository.LoadAsync(from, target, cancellationToken)
                    : self._repository.LoadAsync(target, cancellationToken);
                try
                {
                    await load;
                }
                catch (Exception loadError)
                {
                    await self._repository.RollbackAsync(self.CurrentScene, target, loadError);
                }
                if (self.CurrentScene is { } current)
                {
                    try
                    {
                        await self._repository.UnloadAsync(current, target, cancellationToken);
                    }
                    catch (Exception unloadError)
                    {
                        await self._repository.RestoreAsync(current, target, unloadError);
                    }
                }
                self.CurrentScene = target;
            }
        }

        /// <summary>
        /// Loads a popup without changing <see cref="CurrentScene"/>.
        /// Dispose the returned scope to close this instance.
        /// </summary>
        public UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind popup, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            var poolScope = CancellationTokenSourcePool.Rent(cancellationToken, _forceRestartSource.Token, out var source);
            return LoadPopupCoreAsync(this, popup, poolScope, source.Token);

            static async UniTask<IUniTaskAsyncDisposable> LoadPopupCoreAsync(
                SceneController<TSceneKind, TPopupKind> self,
                TPopupKind popup,
                CancellationTokenSourcePool.PoolScope poolScope,
                CancellationToken cancellationToken)
            {
                using var _ = poolScope;
                using var __ = await self._semaphore.WaitScopeAsync(cancellationToken);
                return await self._repository.LoadAsync(popup, cancellationToken);
            }
        }

        /// <summary>
        /// Unloads the current scene group and clears <see cref="CurrentScene"/>.
        /// </summary>
        public UniTask UnloadAllAsync(CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            var poolScope = CancellationTokenSourcePool.Rent(cancellationToken, _forceRestartSource.Token, out var source);
            return UnloadAllCoreAsync(this, poolScope, source.Token);

            static async UniTask UnloadAllCoreAsync(
                SceneController<TSceneKind, TPopupKind> self,
                CancellationTokenSourcePool.PoolScope poolScope,
                CancellationToken cancellationToken)
            {
                using var _ = poolScope;
                using var __ = await self._semaphore.WaitScopeAsync(cancellationToken);
                if (self.CurrentScene is { } current)
                {
                    try
                    {
                        await self._repository.UnloadAsync(current, cancellationToken);
                    }
                    catch (Exception unloadError)
                    {
                        await self._repository.RestoreAsync(current, null, unloadError);
                    }
                    self.CurrentScene = null;
                }
            }
        }

        /// <summary>
        /// Loads the scene at build index 0 in Single mode. A forced restart cancels earlier requests first.
        /// </summary>
        public UniTask RestartAsync(bool forceImmediate, CancellationToken cancellationToken = default)
        {
#if UNITY_EDITOR
            if (!Array.Exists(UnityEditor.EditorBuildSettings.scenes, static scene => scene.enabled))
            {
                throw new InvalidOperationException("Restart requires a scene at build index 0. Enable a scene in the active Build Profile's Scene List.");
            }
#endif
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled(cancellationToken);
            }
            CancellationTokenSourcePool.PoolScope poolScope;
            CancellationTokenSource source;
            UniTaskSemaphore.ScopeAwaitable semaphoreScope;
            if (forceImmediate)
            {
                var nextRestartSource = new CancellationTokenSource();
                try
                {
                    poolScope = CancellationTokenSourcePool.Rent(cancellationToken, nextRestartSource.Token, out source);
                }
                catch
                {
                    nextRestartSource.Dispose();
                    throw;
                }

                try
                {
                    // Queue the restart before Cancel() can resume user code and enqueue another transition.
                    semaphoreScope = _semaphore.WaitScopeAsync(source.Token);
                }
                catch (Exception ex)
                {
                    using var _ = poolScope;
                    nextRestartSource.Dispose();
                    return UniTask.FromException(ex);
                }

                using var forceRestartSource = _forceRestartSource;
                _forceRestartSource = nextRestartSource;
                try
                {
                    forceRestartSource.Cancel();
                }
                catch (AggregateException ex)
                {
                    using var _ = poolScope;
                    source.Cancel();
                    try
                    {
                        // Cancel() completes a pending wait synchronously; a wait already granted still owns its slot.
                        using var __ = semaphoreScope.GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException) when (source.IsCancellationRequested)
                    {
                        // The wait was canceled before it acquired the semaphore.
                    }

                    return UniTask.FromException(ex);
                }
            }
            else
            {
                poolScope = CancellationTokenSourcePool.Rent(cancellationToken, _forceRestartSource.Token, out source);
                try
                {
                    semaphoreScope = _semaphore.WaitScopeAsync(source.Token);
                }
                catch (Exception ex)
                {
                    using var _ = poolScope;
                    return UniTask.FromException(ex);
                }
            }

            return RestartCoreAsync(this, poolScope, semaphoreScope, source.Token);

            static async UniTask RestartCoreAsync(
                SceneController<TSceneKind, TPopupKind> self,
                CancellationTokenSourcePool.PoolScope poolScope,
                UniTaskSemaphore.ScopeAwaitable semaphoreScope,
                CancellationToken cancellationToken)
            {
                using var _ = poolScope;
                using var __ = await semaphoreScope;
                // A cancellation callback can cancel this restart after the semaphore has been granted.
                cancellationToken.ThrowIfCancellationRequested();
                var operation = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single)
                                ?? throw new InvalidOperationException("Failed to load the default scene.");
                await operation.ToUniTask();
                self.CurrentScene = null;
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }
}
