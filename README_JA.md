# Transition
[![unity-meta-check](https://github.com/AndanteTribe/Transition/actions/workflows/unity-meta-check.yml/badge.svg)](https://github.com/AndanteTribe/Transition/actions/workflows/unity-meta-check.yml)
[![unity-test](https://github.com/AndanteTribe/Transition/actions/workflows/unity-test.yml/badge.svg)](https://github.com/AndanteTribe/Transition/actions/workflows/unity-test.yml)
[![Releases](https://img.shields.io/github/release/AndanteTribe/Transition.svg)](https://github.com/AndanteTribe/Transition/releases)
[![GitHub license](https://img.shields.io/github/license/AndanteTribe/Transition.svg)](./LICENSE)
[![openupm](https://img.shields.io/npm/v/jp.andantetribe.transition?label=openupm&registry_uri=https://package.openupm.com)](https://openupm.com/packages/jp.andantetribe.transition/)

[English](README.md) | 日本語

## 概要
**Transition** は、Content Directory と Addressables に対応した Unity 向けのシーン遷移ライブラリです。

Inspector でシーンの組み合わせを登録し、`SceneController.LoadAsync` に列挙型の値を1つ指定するだけで、複数のシーンをまとめて切り替えられます。遷移元と遷移先で共有するシーンを残したまま、新たに必要なシーンを加算ロードし、不要になったシーンをアンロードします。

## 要件
- Unity 6000.6 以上
- [UniTask](https://github.com/Cysharp/UniTask) 2.5.11 以上
- [UniTaskPlus](https://github.com/AndanteTribe/UniTaskPlus) 1.3.0 以上
- （オプション）`AddressableSceneRepository` を使用する場合は [Addressables](https://docs.unity3d.com/Manual/com.unity.addressables.html) 5.0.0 以上

## インストール
`Window > Package Manager` から Package Manager ウィンドウを開き、`[+] > Add package from git URL` を選択して以下の URL を入力します。

```
https://github.com/AndanteTribe/Transition.git?path=src/Transition.Unity/Packages/jp.andantetribe.transition
```

## クイックスタート

Assembly Definition を使う場合は、ゲーム側のアセンブリから `Transition` と `UniTask` を参照してください。

### 1. シーンのロード方法を選ぶ

| Repository | 用途と設定 |
| --- | --- |
| `ContentDirectorySceneRepository` | シーンを Player に同梱する場合に使います。Transition が Repository アセットと登録済みのシーンから Content Directory をビルドし、`StreamingAssets` に含めて起動時に自動登録します。 |
| `AddressableSceneRepository` | Addressables でシーンを管理する場合に使います。対象シーンを Addressable に設定し、通常どおり Addressables のコンテンツをビルドします。 |

ランタイム用のアセンブリに `GameSceneRepository.cs` を作成します。Addressables を使う場合は、アセットを作成する前に、継承元を `ContentDirectorySceneRepository` から `AddressableSceneRepository` に変更してください。

```csharp
using Transition;

public enum SceneKind { Title, Game }
public enum PopupKind { Notice }

public sealed class GameSceneRepository
    : ContentDirectorySceneRepository<SceneKind, PopupKind>
{
}
```

`SceneKind` の各値が1つのシーングループに対応します。Unity が辞書をシリアライズできるように、どちらの列挙型も基底型には 32 ビット以下の整数型を使ってください。

`ContentDirectorySceneRepository` の圧縮設定は `Compression` をオーバーライドして変更できます（既定値は `BuildCompression.LZ4`）。同じ圧縮設定の Repository は1つの Content Directory にまとめられます。異なる設定の Repository で共有するシーンや依存アセットは、各ディレクトリに収録されます。

### 2. Inspector でシーンを登録する

1. 起動用の `Bootstrap.unity` と下表の5つのシーンを作成します。Hierarchy で遷移を確認するだけなら空のシーンで構いません。この例では **File > Build Profiles > Scene List** で `Bootstrap` だけを有効にして、ビルドインデックス `0` にします。
2. Project ウィンドウを右クリックし、**Create > Transition > Game Scene Repository** を選択します。トップレベルに定義した具象クラスには作成メニューが自動で追加されます。`[CreateAssetMenu]` を指定した場合は、その設定が優先されます。
3. 作成したアセットを選択します。**Scenes** の **+** でキーを追加し、**Array** を展開して下表の順にシーンアセットをドラッグ＆ドロップします。**Popups** にはキーごとに1つのシーンを割り当てます。

| フィールド | キー | シーンアセット（有効化順） |
| --- | --- | --- |
| Scenes | `Title` | `Title.unity`, `Shared.unity` |
| Scenes | `Game` | `Map.unity`, `Shared.unity`, `HUD.unity` |
| Popups | `Notice` | `Notice.unity` |

Repository の **Set Active Scene** は既定でオンです。グループのロード完了時に、先頭（登録インデックス `0`）のシーンをアクティブにします。上の例では `Game` に遷移すると `Map` のライティング設定が使われます。起動シーンをアクティブのままにしたい場合はオフにしてください。

両グループの `Shared.unity` には**同じアセット**を指定します。参照が未設定またはリンク切れの場合、Scene List で有効なシーンを登録した場合、同じグループ内でシーンが重複した場合は、Inspector に警告が表示されます。ポップアップには、通常シーンや他のポップアップと重複しない専用のシーンを使ってください。

Editor スクリプトからも、`Transition.Editor` 名前空間の `ContentDirectorySceneRepositoryValidator.Validate(repository)` または `AddressableSceneRepositoryValidator.Validate(repository)` で同じ警告を取得できます。

### 3. シーンを切り替える

`GameFlow.cs` を作成して `Bootstrap` 内の GameObject にアタッチします。Content Directory を使う場合は、Inspector で Repository を割り当てずに `GameSceneRepository.Load()` で取得できます。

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

`Load(string name = "")` は、`SceneKind` と `PopupKind` の型の組み合わせが同じ Repository を、Editor では `AssetDatabase` から、Player では登録済みの Content Directory から検索します。該当するアセットがなければ `null` を返します。

- `GameSceneRepository.Load()` と `GameSceneRepository.Load("")` は、最初に見つかった1件を返します。
- `GameSceneRepository.Load("Main")` は、`Main.asset` のようにアセット名が完全一致する最初の1件を返します。大文字と小文字を区別し、パスと拡張子は含めません。

**Addressables を使う場合**は、`GameFlow` に `[SerializeField] private GameSceneRepository _repository = null!;` を追加し、Inspector の **Repository** に先ほどのアセットを割り当ててください。`Start()` では `GameSceneRepository.Load()` の代わりに `_repository` を直接 Controller に渡します。

`Bootstrap` を開いて Play Mode に入ります。Hierarchy に `Shared` と `Title` が表示されたら、`GameFlow` コンポーネントのコンテキストメニューから **Start Game** を選びます。`Shared` はそのまま残り、`Title` が `Map` と `HUD` に切り替わります。続いてポップアップの `Notice` が開き、2秒後に閉じます。

### ポップアップ

`SceneController.LoadAsync` に `PopupKind` を渡すとポップアップが開きます。呼び出しごとに1つのインスタンスを管理する `IUniTaskAsyncDisposable` が返るため、同じポップアップを複数開いて個別に閉じられます。`await using` を使うと、キャンセル時も含めてスコープを抜けるときに `DisposeAsync()` が呼ばれます。ポップアップの開閉で `CurrentScene` は変わりません。

**ポップアップを使わない場合**は、`ContentDirectorySceneRepository<SceneKind>` または `AddressableSceneRepository<SceneKind>` を継承し、`SceneController<SceneKind>` を使います。`PopupKind` の定義とポップアップの処理は不要です。Inspector の **Popups** は非表示になり、`LoadAsync` にはシーンのキーだけを指定できます。

```csharp
var controller = new SceneController<SceneKind>(repository);
await controller.LoadAsync(SceneKind.Title);
```

## ロード済みシーンの取得

`SceneRepository.GetLoadedScenes` は、呼び出し時点でロード済みの `Scene` を登録順に `NativeArray<Scene>` で返します。共有シーンはどの所属グループからも取得できます。未登録のキーや取得件数が 0 の場合は `default`（`IsCreated == false`）を返します。

```csharp
using var scenes = repository.GetLoadedScenes(SceneKind.Title);
```

返された配列は呼び出し側で破棄してください。既定の `Allocator.Temp` では同一フレーム内で使用してください。

## SceneController API

シーン遷移は1つの `SceneController<TSceneKind>` で管理します。ポップアップも使う場合は `SceneController<TSceneKind, TPopupKind>` を使います。Controller は要求を1件ずつ処理します。ポップアップのロードが完了すると、開いたままでも次の要求を開始できます。グループ内では複数シーンのロードを並行して進め、新規シーンを登録順に有効化します。API の呼び出しとキャンセルの発火は、どちらも Unity のメインスレッドで行ってください。

| メンバー | 動作 |
| --- | --- |
| `CurrentScene` | 最後に遷移が完了したグループのキー（`TSceneKind?`）です。初期値は `null` で、Unity のアクティブシーンとは別に管理されます。 |
| `LoadAsync(sceneName, cancellationToken = default)` | 遷移先をロードし、共有シーンを残して遷移元だけで使っていたシーンをアンロードします。 |
| `LoadAsync(popup, cancellationToken = default)` | `TPopupKind` を指定した場合のみ使えます。ポップアップを1つ開き、そのインスタンスを閉じるための `IUniTaskAsyncDisposable` を返します。 |
| `UnloadAllAsync(cancellationToken = default)` | 現在のグループをアンロードし、`CurrentScene` を `null` にします。起動シーンと個別に開いたポップアップは残ります。 |
| `RestartAsync(forceImmediate, cancellationToken = default)` | ビルドインデックス `0` のシーンを `LoadSceneMode.Single` でロードし、`CurrentScene` を `null` にします。シーン名は任意です。 |

**Set Active Scene** は旧グループの復元時にも適用されます。ポップアップの開閉、空グループへの遷移、全アンロードではアクティブシーンの選択を Unity に任せます。

### キャンセルと復旧

- キャンセルトークンは省略できます。指定する場合は、遷移が終わるまで有効なトークンを使ってください。遷移元のオブジェクトの `destroyCancellationToken` を渡すと、アンロードでそのオブジェクトが破棄されたときに遷移がキャンセルされます。
- 遷移に失敗した場合やキャンセルされた場合は、開始済みの Unity 操作の完了を待ちます。ロード中なら新規シーンをロールバックし、アンロードが始まっていれば元のシーン構成の復元を試みます。破棄済みオブジェクトの実行時の状態までは復元できません。
- ロードとロールバックが両方失敗した場合は、両方の例外を含む `AggregateException` が返ります。失敗した要求の自動再試行は行わず、待機中の要求は引き続き処理します。

### 再起動

`forceImmediate: true` を指定すると、先行する要求をキャンセルし、後始末が終わってから再起動します。再起動より後に登録された要求は待機します。

再起動を開始できなければ `CurrentScene` を維持します。Editor では、アクティブな Build Profile の Scene List に有効なシーンがない場合、`RestartAsync` は `InvalidOperationException` を投げます。`Single` ロード開始後にキャンセルされた場合は、ロード完了後に `CurrentScene` を `null` にしてからキャンセルを通知します。

## 応用例：スタックで前のシーンに戻る

`SceneController<SceneKind>` をラップして、戻り先の `SceneKind` だけをスタックに積む例です。`PushAsync` で次のグループに進み、`PopAsync` で直前のグループを再ロードします。履歴は遷移に成功したときだけ更新し、戻り先がなければ `PopAsync` は `false` を返します。

```csharp
var controller = new SceneController<SceneKind>(repository);
var stackController = new StackSceneController(controller);
await stackController.PushAsync(SceneKind.Title);
await stackController.PushAsync(SceneKind.Game);
await stackController.PopAsync(); // Title に戻る
```

履歴を共有するため、シーン遷移には同じ `StackSceneController` を使います。

### StackSceneController の実装例

Controller が直列化するのは `LoadAsync` の中の処理です。`PopAsync` が重なると、両方が同じ戻り先を読み取ってしまうため、この例では履歴の読み取りから更新までを `UniTaskSemaphore` で直列化します。呼び出し元が必ず1件ずつ `await` する場合は、`_gate` と2か所の `WaitScopeAsync` を省略できます。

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

## ライセンス

[MIT](LICENSE)