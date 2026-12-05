#nullable enable

using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using static Transition.SceneRepository;

namespace Transition
{
    public static class SceneRepository
    {
        public enum LoadExecutionMode : byte
        {
            /// <summary>
            /// Processes one scene at a time. A failure or cancellation is propagated before the next scene starts.
            /// </summary>
            Sequential,

            /// <summary>
            /// Waits for all started scene operations. If any of them fails, their exceptions are reported
            /// in an <see cref="AggregateException"/>, including any cancellations. If cancellation is the
            /// only reason for failure, an <see cref="OperationCanceledException"/> is propagated instead.
            /// </summary>
            Parallel
        }

        public enum DefaultPopupKind : byte
        {
            Empty
        }
    }

    public abstract class SceneRepository<TSceneKind, TPopupKind, TPopupHandle> : ScriptableObject
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum where TPopupHandle : struct
    {
        public readonly struct PopupScope
        {
            private readonly SceneRepository<TSceneKind, TPopupKind, TPopupHandle>? _repository;
            private readonly TPopupHandle _handle;

            public PopupScope(SceneRepository<TSceneKind, TPopupKind, TPopupHandle> repository, TPopupHandle handle)
            {
                _repository = repository;
                _handle = handle;
            }

            public UniTask DisposeAsync() => _repository?.UnloadPopupAsync(_handle) ?? UniTask.CompletedTask;
        }

        public abstract UniTask LoadAsync(
            TSceneKind current,
            TSceneKind next,
            LoadExecutionMode executionMode = LoadExecutionMode.Sequential,
            CancellationToken cancellationToken = default);

        public abstract UniTask UnloadAsync(
            TSceneKind current,
            TSceneKind next,
            LoadExecutionMode executionMode = LoadExecutionMode.Parallel,
            CancellationToken cancellationToken = default);

        public abstract UniTask<PopupScope> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default);

        protected abstract UniTask UnloadPopupAsync(TPopupHandle handle);
    }
}
