# Transition

## シーン遷移の利用前提

- シーン遷移は1つの [SceneController](src/Transition.Unity/Packages/jp.andantetribe.transition/Runtime/SceneController.cs) で管理する。[SceneRepository](src/Transition.Unity/Packages/jp.andantetribe.transition/Runtime/SceneRepository.cs) は Controller 経由で使う。同じ Controller に複数の要求が待機することや、遷移元と遷移先で一部のシーンを共有することはある。
- ポップアップを使わない場合は `SceneController<TSceneKind>` を使う。ポップアップ用の `LoadAsync` は `SceneController<TSceneKind, TPopupKind>` だけが公開し、どちらも通常遷移・全アンロード・再起動の実装を共有する。
- `ContentDirectorySceneRepository` は `Compression`（既定は `BuildCompression.LZ4`）の値ごとに1つの Content Directory にまとめる。Player 起動時に出力された各ディレクトリを登録し、`Load` はそれらのルートアセットを検索する。
- 要求の直列化と `CurrentScene` の管理は Controller が担う。Repository に遷移用のセマフォやロード済みシーンの一覧を持たせない。
- ポップアップの `LoadAsync` も通常遷移と同じキューで処理し、ロード時の後始末は Repository が担う。ロード完了後はキューを解放し、呼び出し元が返された `IUniTaskAsyncDisposable` で個別に閉じる。開閉で `CurrentScene` は変わらず、`UnloadAllAsync` でもポップアップは閉じない。
- 呼び出しとキャンセル発火はどちらも Unity のメインスレッドで行う前提とする。`Cancel()` やセマフォ解放の際には、待機していた処理が同じスレッドで即座に再開し、新しい遷移を要求することがある。
- [CancellationTokenSourcePool](src/Transition.Unity/Packages/jp.andantetribe.transition/Runtime/CancellationTokenSourcePool.cs) は要求ごとに、呼び出し元と Controller の強制再起動用の2つのトークンを登録する。どちらが発火してもその要求をキャンセルし、プールに返す前に両方の登録を解除する。Repository は渡されたトークンをその要求の間だけ使い、キャンセル登録を完了後に持ち越さない。

## キャンセル・復旧・再起動の仕様

| ケース | 期待する挙動 |
| --- | --- |
| `LoadAsync`・`UnloadAllAsync`・`RestartAsync` のトークン取得 | 呼び出し時点でキャンセル済みなら、プールを使わずキャンセル済みの `UniTask` を返す（`RestartAsync` の Editor でのシーン設定検証は先に行う）。`Rent` 自体が失敗した場合は、呼び出し時に同期的に例外を投げる。 |
| 通常遷移・全アンロード中のキャンセル | 発行済みの Unity 操作が終わるのを待ち、失敗した段階に応じてロールバックまたは旧シーン構成の復元を行い、キャンセルを返す。遷移元の `destroyCancellationToken` が自身の破棄で発火した場合も同じ。破棄済みオブジェクトの実行時状態まで復元する保証はない。 |
| ロードとロールバックの両方が失敗 | [SceneRepository](src/Transition.Unity/Packages/jp.andantetribe.transition/Runtime/SceneRepository.cs) が元の例外と後始末の例外を `AggregateException` で返し、その要求の自動復旧を打ち切る。追加の自動再試行は行わない。他の待機要求や後続の要求は通常どおり扱う。 |
| `RestartAsync` | ビルドインデックス `0` を `LoadSceneMode.Single` でロードする。旧シーンは Unity がアンロードするため、Repository での事前アンロードや復元は行わない。開始できなければ `CurrentScene` を維持する。開始後のキャンセルではロード完了を待ち、`CurrentScene` を `null` にしてからキャンセルを通知する。 |
| Editor の再起動先未設定 | アクティブな Build Profile の Scene List に有効なシーンがなければ、`Single` ロード前に例外を返す。Editor の Play Mode ではリストが空でも `sceneCountInBuildSettings` が `1` になり得るため、件数だけでは判定できない。このガードは Editor 限定。 |
| 強制再起動 | `forceImmediate: true` は先行要求をキャンセルする。進行中の後始末を追い越したり、キャンセルコールバックから再起動より後に登録された要求までキャンセルしたりしない。 |

## 変更と検証

非同期メソッドの引数を追加したり型を変更したりするときは、ローカル関数も含めて `CancellationToken` を最後に置く。差分レビューでは、変更したファイルを `CancellationToken\s+\w+\s*,` で検索し、トークンの後ろに引数が続く宣言がないか、呼び出し箇所と併せて確認する。

遷移の動作を調べるときは、Controller の公開 API から呼び出し順をたどる。キャンセルの再現例やテストでは、どの操作の開始前・待機中・完了後に発火させたかを明示する。既存のケースは [SceneControllerTests](src/Transition.Unity/Packages/jp.andantetribe.transition/Tests/Runtime/SceneControllerTests.cs) を参照する。

仕様どおりの動作を変える提案は、不具合修正と区別する。利用前提や仕様を変更した場合は、この文書と該当するテストの期待値も合わせて更新する。
