#if ENABLE_ADDRESSABLE
#nullable enable

using System;
using Cysharp.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace Transition
{
    internal static partial class AsyncOperationHandleExtensions
    {
        // The owner releases the handle. This wait only observes its invalidation.
        public static UniTask WaitForReleaseAsync(this AsyncOperationHandle<SceneInstance> handle)
        {
            if (!handle.IsValid())
            {
                return UniTask.CompletedTask;
            }
            return new UniTask(AsyncOperationHandleReleaseConfiguredSource.Create(handle, out var token), token);
        }

        private sealed partial class AsyncOperationHandleReleaseConfiguredSource : IUniTaskSource, IPlayerLoopItem, ITaskPoolNode<AsyncOperationHandleReleaseConfiguredSource>
        {
            [AutoStaticsCleanup]
            private static TaskPool<AsyncOperationHandleReleaseConfiguredSource> s_pool;

            private AsyncOperationHandleReleaseConfiguredSource _nextNode = null!;
            private readonly Action<AsyncOperationHandle> _destroyedCallback;
            private UniTaskCompletionSourceCore<AsyncUnit> _core;
            private AsyncOperationHandle _handle;

            public ref AsyncOperationHandleReleaseConfiguredSource NextNode => ref _nextNode;

            static AsyncOperationHandleReleaseConfiguredSource() =>
                TaskPool.RegisterSizeGetter(typeof(AsyncOperationHandleReleaseConfiguredSource), static () => s_pool.Size);

            private AsyncOperationHandleReleaseConfiguredSource() => _destroyedCallback = HandleDestroyed;

            public static IUniTaskSource Create(AsyncOperationHandle handle, out short token)
            {
                if (!s_pool.TryPop(out var result))
                {
                    result = new AsyncOperationHandleReleaseConfiguredSource();
                }
                result._handle = handle;
                TaskTracker.TrackActiveTask(result, 3);

                // Another Destroyed callback may have started this wait during destruction.
                if (handle.ReferenceCount == 0)
                {
                    result.HandleDestroyed(handle);
                }
                else
                {
                    handle.Destroyed += result._destroyedCallback;
                }
                token = result._core.Version;
                return result;
            }

            private void HandleDestroyed(AsyncOperationHandle handle)
            {
                // The version changes after Destroyed returns. Failed operations dispatch their
                // callbacks in ResourceManager.Update, after UniTask's Update has already run.
                var timing = handle.Status == AsyncOperationStatus.Failed
                    ? PlayerLoopTiming.LastPostLateUpdate
                    : PlayerLoopTiming.Update;
                PlayerLoopHelper.AddAction(timing, this);
            }

            public bool MoveNext()
            {
                if (_handle.IsValid())
                {
                    return true;
                }
                _core.TrySetResult(AsyncUnit.Default);
                return false;
            }

            public UniTaskStatus GetStatus(short token) => _core.GetStatus(token);

            public UniTaskStatus UnsafeGetStatus() => _core.UnsafeGetStatus();

            public void OnCompleted(Action<object> continuation, object state, short token) =>
                _core.OnCompleted(continuation, state, token);

            public void GetResult(short token)
            {
                try
                {
                    _core.GetResult(token);
                }
                finally
                {
                    TaskTracker.RemoveTracking(this);
                    _core.Reset();
                    _handle = default;
                    s_pool.TryPush(this);
                }
            }
        }
    }
}
#endif