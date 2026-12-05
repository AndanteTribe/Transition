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
            Sequential,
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

            internal PopupScope(SceneRepository<TSceneKind, TPopupKind, TPopupHandle> repository, TPopupHandle handle)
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
