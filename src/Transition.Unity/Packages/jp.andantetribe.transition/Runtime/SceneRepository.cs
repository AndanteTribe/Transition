#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Transition
{
    public static class SceneRepository
    {
        public enum DefaultPopupKind : byte
        {
            Empty
        }

        public static UniTask<IUniTaskAsyncDisposable> LoadDefaultPopupAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<IUniTaskAsyncDisposable>(cancellationToken);
            }
            throw new NotSupportedException("Popup loading requires a repository with an explicit popup kind.");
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
            if (errors.TrueForAll(static error => error is OperationCanceledException))
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }
    }

    public abstract class SceneRepository<TSceneKind, TPopupKind> : ScriptableObject
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
        public abstract UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask LoadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default);

        public abstract UniTask UnloadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default);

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