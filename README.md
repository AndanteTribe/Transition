# Transition
[![unity-meta-check](https://github.com/AndanteTribe/Transition/actions/workflows/unity-meta-check.yml/badge.svg)](https://github.com/AndanteTribe/Transition/actions/workflows/unity-meta-check.yml)
[![unity-test](https://github.com/AndanteTribe/Transition/actions/workflows/unity-test.yml/badge.svg)](https://github.com/AndanteTribe/Transition/actions/workflows/unity-test.yml)
[![Releases](https://img.shields.io/github/release/AndanteTribe/Transition.svg)](https://github.com/AndanteTribe/Transition/releases)
[![GitHub license](https://img.shields.io/github/license/AndanteTribe/Transition.svg)](./LICENSE)
[![openupm](https://img.shields.io/npm/v/jp.andantetribe.transition?label=openupm&registry_uri=https://package.openupm.com)](https://openupm.com/packages/jp.andantetribe.transition/)

English | [日本語](README_JA.md)

## Overview
**Transition** is a Unity scene transition library that supports Content Directory and Addressables.

Define groups of scenes in the Inspector and pass a single enum value to `SceneController.LoadAsync`. The controller loads new scenes additively, keeps shared scenes loaded, and unloads scenes that are no longer needed.

## Requirements
- Unity 6000.6 or later
- [UniTask](https://github.com/Cysharp/UniTask) 2.5.11 or later
- [UniTaskPlus](https://github.com/AndanteTribe/UniTaskPlus) 1.3.0 or later
- (Optional) [Addressables](https://docs.unity3d.com/Manual/com.unity.addressables.html) 5.0.0 or later when using `AddressableSceneRepository`

## Installation
Open `Window > Package Manager`, select `[+] > Add package from git URL`, and enter the following URL:

```
https://github.com/AndanteTribe/Transition.git?path=src/Transition.Unity/Packages/jp.andantetribe.transition
```

## Quick Start

If you use an assembly definition, reference `Transition` and `UniTask` from your gameplay assembly.

### 1. Choose how to load scenes

| Repository | Setup |
| --- | --- |
| `ContentDirectorySceneRepository` | For scenes shipped with the Player. Transition builds a Content Directory from the repository assets and their registered scenes, includes it in `StreamingAssets`, and registers it at startup. |
| `AddressableSceneRepository` | For scenes managed by Addressables. Mark the scenes as Addressable and build the Addressables content as usual. |

Create `GameSceneRepository.cs` in a runtime assembly. For Addressables, replace `ContentDirectorySceneRepository` with `AddressableSceneRepository` before creating the asset.

```csharp
using Transition;

public enum SceneKind { Title, Game }
public enum PopupKind { Notice }

public sealed class GameSceneRepository
    : ContentDirectorySceneRepository<SceneKind, PopupKind>
{
}
```

Each `SceneKind` value identifies a whole group. Use an underlying type of 32 bits or less for both enums so Unity can serialize the dictionaries.

Override `Compression` on `ContentDirectorySceneRepository` to change the default (`BuildCompression.LZ4`). Repositories with the same compression setting share a Content Directory. Scenes and dependencies shared across different settings are packaged in each directory.

### 2. Assign scenes in the Inspector

1. Create `Bootstrap.unity` and the five scenes in the table below. Empty scenes are enough to follow the transition in the Hierarchy. In **File > Build Profiles > Scene List**, enable only `Bootstrap` for this example and put it at build index `0`.
2. In the Project window, select **Create > Transition > Game Scene Repository**. Transition adds this menu automatically for concrete, top-level repository classes. If you specify `[CreateAssetMenu]`, Unity uses your menu instead.
3. Select the new asset. Under **Scenes**, click **+**, choose a key, expand **Array**, and drag in the scene assets in the order shown. Under **Popups**, assign one scene per key.

| Field | Key | Scene assets in activation order |
| --- | --- | --- |
| Scenes | `Title` | `Title.unity`, `Shared.unity` |
| Scenes | `Game` | `Map.unity`, `Shared.unity`, `HUD.unity` |
| Popups | `Notice` | `Notice.unity` |

**Set Active Scene** is enabled by default on the repository. Once the group loads, its first registered scene (index `0`) becomes active. In this example, switching to `Game` applies the lighting settings from `Map`. Disable this option to keep the bootstrap scene active.

Assign the **same** `Shared.unity` asset to both groups. The Inspector warns about missing references, enabled Player scenes, and duplicates within a group. Each popup needs its own scene, separate from regular scenes and other popup keys.

Editor scripts can read the same warnings with `ContentDirectorySceneRepositoryValidator.Validate(repository)` or `AddressableSceneRepositoryValidator.Validate(repository)` in the `Transition.Editor` namespace.

### 3. Run the transition

Create `GameFlow.cs` and attach it to a GameObject in `Bootstrap`. With Content Directory, you can call `GameSceneRepository.Load()` without assigning the repository in the Inspector.

```csharp
using Cysharp.Threading.Tasks;
using Transition;
using UnityEngine;

public sealed class GameFlow : MonoBehaviour
{
    private SceneController<SceneKind, PopupKind> _controller = null!;

    private void Start()
    {
        var repository = GameSceneRepository.Load()
            ?? throw new System.InvalidOperationException("Scene repository not found.");
        _controller = new SceneController<SceneKind, PopupKind>(repository);
        _controller.LoadAsync(SceneKind.Title).Forget();
    }

    [ContextMenu("Start Game")]
    private void StartGame() => StartGameAsync().Forget();

    private async UniTask StartGameAsync()
    {
        await _controller.LoadAsync(SceneKind.Game);

        await using var notice = await _controller.LoadAsync(PopupKind.Notice);
        await UniTask.Delay(2000);
    }
}
```

`Load(string name = "")` looks for repositories with the same `SceneKind` and `PopupKind` types. It searches the `AssetDatabase` in the Editor and the registered Content Directory in the Player. It returns `null` if no asset matches.

- `GameSceneRepository.Load()` and `GameSceneRepository.Load("")` return the first repository found.
- `GameSceneRepository.Load("Main")` returns the first repository named `Main`, such as `Main.asset`. The name must match exactly, including case. Omit the path and extension.

**For Addressables**, add `[SerializeField] private GameSceneRepository _repository = null!;` to `GameFlow` and assign the asset to **Repository** in the Inspector. In `Start()`, pass `_repository` directly to the controller instead of calling `GameSceneRepository.Load()`.

Open `Bootstrap` and enter Play Mode. Once `Shared` and `Title` appear in the Hierarchy, select **Start Game** from the `GameFlow` component's context menu. `Map` and `HUD` replace `Title` while `Shared` stays loaded. The `Notice` popup opens and closes after two seconds.

### Popups

Pass a `PopupKind` to `SceneController.LoadAsync` to open a popup. Each call returns an `IUniTaskAsyncDisposable` for one instance, so you can open the same popup twice and close each independently. `await using` calls `DisposeAsync()` when the scope ends, including on cancellation. Popups do not change `CurrentScene`.

**Without popups**, derive from `ContentDirectorySceneRepository<SceneKind>` or `AddressableSceneRepository<SceneKind>` and use `SceneController<SceneKind>`. Omit `PopupKind` and the popup code. The Inspector hides **Popups**, and `LoadAsync` accepts only scene keys.

```csharp
var controller = new SceneController<SceneKind>(repository);
await controller.LoadAsync(SceneKind.Title);
```

## Getting loaded scenes

`SceneRepository.GetLoadedScenes` returns a `NativeArray<Scene>` snapshot of loaded scenes in registration order. Shared scenes appear in each group they belong to. Unknown keys and groups with no loaded scenes return `default` (`IsCreated == false`).

```csharp
using var scenes = repository.GetLoadedScenes(SceneKind.Title);
```

The caller owns the array. With the default `Allocator.Temp`, use and dispose of it within the same frame.

## SceneController API

Use one `SceneController<TSceneKind>` for scene transitions, or `SceneController<TSceneKind, TPopupKind>` if you also use popups. It processes requests one at a time. Once a popup loads, the next request can start while the popup stays open. Within a group, loads can overlap and new scenes activate in registration order. Call the API and trigger cancellation on Unity's main thread.

| Member | Behavior |
| --- | --- |
| `CurrentScene` | The last successfully loaded group key (`TSceneKind?`). Initially `null`. This is independent of Unity's active scene. |
| `LoadAsync(sceneName, cancellationToken = default)` | Loads the target group, keeps shared scenes, then unloads scenes exclusive to the previous group. |
| `LoadAsync(popup, cancellationToken = default)` | Available only with `TPopupKind`. Opens a new popup instance and returns an `IUniTaskAsyncDisposable` that closes it. |
| `UnloadAllAsync(cancellationToken = default)` | Unloads the current group and resets `CurrentScene` to `null`. The bootstrap scene and separately opened popups stay loaded. |
| `RestartAsync(forceImmediate, cancellationToken = default)` | Loads build index `0` in `LoadSceneMode.Single` and resets `CurrentScene` to `null`. The scene can have any name. |

**Set Active Scene** also applies when restoring a previous group. Popups, empty groups, and `UnloadAllAsync` leave active scene selection to Unity.

### Cancellation and recovery

- You can omit the cancellation token. If you pass one, choose a token that outlives the transition: a `destroyCancellationToken` from a scene being unloaded cancels the transition when Unity destroys its owner.
- On failure or cancellation, the controller waits for Unity operations already in progress. It rolls back newly loaded scenes or attempts to restore the previous group if unloading has begun. Reloading a destroyed object does not restore its runtime state.
- If loading and rollback both fail, the caller receives an `AggregateException` containing both errors. The controller does not retry that request. Queued requests can still run.

### Restarting

`forceImmediate: true` cancels earlier controller requests and waits for their cleanup. Requests submitted after the restart stay queued.

If Unity cannot start loading the first scene, `CurrentScene` is preserved. In the Editor, an empty or fully disabled Scene List in the active Build Profile causes `RestartAsync` to throw `InvalidOperationException`. Once the `Single` load starts, cancellation is reported only after the load completes and `CurrentScene` is reset to `null`.

## Example: Back navigation with a stack

This example wraps `SceneController<SceneKind>` and stores only the `SceneKind` keys to return to. `PushAsync` moves to the next group and `PopAsync` reloads the previous one. The history changes only after a successful transition. `PopAsync` returns `false` if there is nowhere to go back to.

```csharp
var controller = new SceneController<SceneKind>(repository);
var stackController = new StackSceneController(controller);
await stackController.PushAsync(SceneKind.Title);
await stackController.PushAsync(SceneKind.Game);
await stackController.PopAsync(); // Back to Title
```

Reuse the same `StackSceneController` across transitions to keep the history.

### StackSceneController implementation

The controller serializes the work inside `LoadAsync`. Two overlapping `PopAsync` calls could read the same destination before either updates the history. This example uses `UniTaskSemaphore` to serialize the whole operation, from reading the history to updating it. If callers always `await` one operation before starting the next, you can omit `_gate` and both `WaitScopeAsync` lines.

```csharp
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Transition;
using UniTaskPlus;

public sealed class StackSceneController
{
    private readonly SceneController<SceneKind> _controller;
    private readonly Stack<SceneKind> _history = new();
    private readonly UniTaskSemaphore _gate = new(1, 1);

    public StackSceneController(SceneController<SceneKind> controller) =>
        _controller = controller;

    public async UniTask PushAsync(SceneKind next, CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.WaitScopeAsync(cancellationToken);
        var previous = _controller.CurrentScene;
        await _controller.LoadAsync(next, cancellationToken);
        if (previous is { } scene)
        {
            _history.Push(scene);
        }
    }

    public async UniTask<bool> PopAsync(CancellationToken cancellationToken = default)
    {
        using var _ = await _gate.WaitScopeAsync(cancellationToken);
        if (!_history.TryPeek(out var previous))
        {
            return false;
        }

        await _controller.LoadAsync(previous, cancellationToken);
        _history.Pop();
        return true;
    }
}
```

## License

[MIT](LICENSE)