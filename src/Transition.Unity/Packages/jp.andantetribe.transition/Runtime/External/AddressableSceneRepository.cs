#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using static Transition.SceneRepository;

namespace Transition
{
    /// <summary>
    /// A <see cref="SceneRepository{TSceneKind, TPopupKind}"/> that uses Addressables.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class AddressableSceneRepository<TSceneKind> : AddressableSceneRepository<TSceneKind, DefaultPopupKind> where TSceneKind : unmanaged, Enum
    {
        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(DefaultPopupKind _, CancellationToken cancellationToken = default)
        {
            return LoadDefaultPopupAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A <see cref="SceneRepository{TSceneKind, TPopupKind}"/> that uses Addressables.
    /// </summary>
    /// <typeparam name="TSceneKind">Scene key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    /// <typeparam name="TPopupKind">Popup key enum. Unity dictionary serialization requires a 32-bit or smaller underlying type.</typeparam>
    public abstract class AddressableSceneRepository<TSceneKind, TPopupKind> : SceneRepository<TSceneKind, TPopupKind>, ISerializationCallbackReceiver
        where TSceneKind : unmanaged, Enum where TPopupKind : unmanaged, Enum
    {
#pragma warning disable UAC1016
        [SerializeField]
        private Dictionary<TSceneKind, SceneReference[]> _scenes = null!;

        [SerializeField]
        private Dictionary<TPopupKind, SceneReference> _popups = null!;
#pragma warning restore UAC1016

        public override UniTask LoadAsync(TSceneKind next, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Scene loading requires a current scene kind.");
        }

        public override UniTask LoadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Scene loading requires a current scene kind.");
        }

        public override UniTask UnloadAsync(TSceneKind current, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Scene unloading requires a current scene kind.");
        }

        public override UniTask UnloadAsync(
            TSceneKind current,
            TSceneKind next,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Scene unloading requires a current scene kind.");
        }

        public override UniTask<IUniTaskAsyncDisposable> LoadAsync(TPopupKind kind, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Popup loading requires a current scene kind.");
        }

        private sealed class PopupScope : IUniTaskAsyncDisposable
        {
            private static PopupScope? s_head;
            private PopupScope? _next;
            private AsyncOperationHandle<SceneInstance>? _handle;

            public static PopupScope Create(AsyncOperationHandle<SceneInstance> handle)
            {
                var scope = s_head ?? new PopupScope();
                s_head = scope._next;
                scope._next = null;
                scope._handle = handle;
                return scope;
            }

            public UniTask DisposeAsync()
            {
                throw new NotImplementedException();
            }
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
            var scenes = new HashSet<AssetSceneReference>();
            foreach (var group in _scenes.Values)
            {
                foreach (var registration in group.AsSpan())
                {
                    ShareScene(scenes, registration);
                }
            }
            if (typeof(TPopupKind) != typeof(DefaultPopupKind))
            {
                foreach (var registration in _popups.Values)
                {
                    ShareScene(scenes, registration);
                }
            }

            static void ShareScene(HashSet<AssetSceneReference> scenes, SceneReference? registration)
            {
                if (registration is not { IsAssigned: true, Scene: { } scene })
                {
                    return;
                }
                if (scenes.TryGetValue(scene, out var shared))
                {
                    registration.Scene = shared;
                }
                else
                {
                    scenes.Add(scene);
                }
            }
        }

        void ISerializationCallbackReceiver.OnAfterDeserialize() { }
    }
}
#endif
