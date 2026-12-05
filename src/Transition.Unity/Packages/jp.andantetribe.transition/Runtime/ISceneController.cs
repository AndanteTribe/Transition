#nullable enable

using System;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Transition
{
    public interface ISceneController<TEnum> where TEnum : unmanaged, Enum
    {
        TEnum CurrentScene { get; }

        UniTask LoadAsync(TEnum sceneName, IProgress<float>? progress, CancellationToken cancellationToken);

        UniTask UnloadAllAsync(IProgress<float>? progress, CancellationToken cancellationToken);

        UniTask RestartAsync(IProgress<float>? progress, bool forceImmediate, CancellationToken cancellationToken);
    }
}
