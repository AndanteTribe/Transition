#nullable enable

using System;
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
    }

    public abstract class SceneRepository<TSceneKind, TPopupKind> : ScriptableObject
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
        public abstract UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask LoadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default);

        public abstract UniTask UnloadAsync(TSceneKind current, TSceneKind next, CancellationToken cancellationToken = default);

        public abstract UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default);
    }
}