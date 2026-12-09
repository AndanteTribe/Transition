#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UniTaskPlus;
using UnityEngine.SceneManagement;

namespace Transition
{
    /// <summary>
    /// Controls scene transitions using a scene repository.
    /// </summary>
    /// <remarks>Call these methods and cancel their tokens on Unity's main thread.</remarks>
    public sealed class SceneController<TSceneKind, TPopupKind>
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
        private readonly SceneRepository<TSceneKind, TPopupKind> _repository;
        private readonly UniTaskSemaphore _semaphore = new(1, 1);
        private readonly List<CancellationTokenSource> _activeSources = new();

        /// <summary>
        /// The last completed scene kind, or null when no scene kind is active.
        /// </summary>
        public TSceneKind? CurrentScene { get; private set; }

        /// <summary>
        /// Initializes a new instance of <see cref="SceneController{TSceneKind, TPopupKind}"/>.
        /// </summary>
        /// <param name="repository"></param>
        /// <exception cref="ArgumentNullException"></exception>
        public SceneController(SceneRepository<TSceneKind, TPopupKind> repository) =>
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));

        public async UniTask LoadAsync(TSceneKind sceneName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var _ = CancellationTokenSourcePool.Rent(cancellationToken, out var source);
            _activeSources.Add(source);
            try
            {
                var token = source.Token;
                using var __ = await _semaphore.WaitScopeAsync(token);

                // The repository validates the kinds before starting any Unity operations.
                var load = CurrentScene is { } from
                    ? _repository.LoadAsync(from, sceneName, token)
                    : _repository.LoadAsync(sceneName, token);
                try
                {
                    await load;
                }
                catch (Exception loadError)
                {
                    await _repository.RollbackAsync(CurrentScene, sceneName, loadError);
                }
                if (CurrentScene is { } current)
                {
                    try
                    {
                        await _repository.UnloadAsync(current, sceneName, token);
                    }
                    catch (Exception unloadError)
                    {
                        await _repository.RestoreAsync(current, sceneName, unloadError);
                    }
                }
                CurrentScene = sceneName;
            }
            finally
            {
                _activeSources.Remove(source);
            }
        }

        public async UniTask UnloadAllAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var _ = CancellationTokenSourcePool.Rent(cancellationToken, out var source);
            _activeSources.Add(source);
            try
            {
                var token = source.Token;
                using var __ = await _semaphore.WaitScopeAsync(token);
                if (CurrentScene is { } current)
                {
                    try
                    {
                        await _repository.UnloadAsync(current, token);
                    }
                    catch (Exception unloadError)
                    {
                        await _repository.RestoreAsync(current, null, unloadError);
                    }
                    CurrentScene = null;
                }
            }
            finally
            {
                _activeSources.Remove(source);
            }
        }

        /// <summary>Reloads System in Single mode. A forced restart cancels earlier requests first.</summary>
        public async UniTask RestartAsync(bool forceImmediate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var _ = CancellationTokenSourcePool.Rent(cancellationToken, out var source);
            _activeSources.Add(source);
            try
            {
                var token = source.Token;
                // Queue the restart before Cancel() can resume user code and enqueue another transition.
                var wait = _semaphore.WaitScopeAsync(token);
                List<Exception>? errors = null;
                if (forceImmediate)
                {
                    for (var i = _activeSources.Count - 2; i >= 0; i--)
                    {
                        // Cancel() can change the list. Only cancel the request immediately before this restart.
                        if (i + 1 >= _activeSources.Count || _activeSources[i + 1] != source)
                        {
                            continue;
                        }
                        var earlier = _activeSources[i];
                        _activeSources.RemoveAt(i);
                        try
                        {
                            earlier.Cancel();
                        }
                        catch (Exception ex)
                        {
                            (errors ??= new()).Add(ex);
                        }
                    }
                }
                if (errors != null)
                {
                    source.Cancel();
                    try
                    {
                        // An earlier request may already have released the semaphore to this restart.
                        using var __ = await wait;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        // The wait was canceled before it acquired the semaphore.
                    }
                    throw new AggregateException(errors);
                }

                using var ___ = await wait;
                // A cancellation callback can cancel this restart after the semaphore has been granted.
                token.ThrowIfCancellationRequested();
                if (CurrentScene is { } current)
                {
                    try
                    {
                        await _repository.UnloadAsync(current, token);
                    }
                    catch (Exception unloadError)
                    {
                        await _repository.RestoreAsync(current, null, unloadError);
                    }
                    CurrentScene = null;
                }
                var operation = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single)
                                ?? throw new InvalidOperationException("Failed to load the default scene.");
                await operation.ToUniTask();
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                _activeSources.Remove(source);
            }
        }
    }
}