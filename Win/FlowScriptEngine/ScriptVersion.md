# FSML の互換性

`Root` の `ScriptVersion` は、PPD 本体や DLL の版とは独立した正の整数です。

```xml
<Root ScriptVersion="2">
  <Sources />
  <Flows />
  <Comments />
  <Scopes />
</Root>
```

- 属性のないファイルは作成時期にかかわらず V1 として読み込みます。保存すると明示的に 1 が入ります。
- 新規作成の既定値は `ScriptVersion.Current` です。既存ファイルは保存しても版が上がりません。
- 属性に空文字列、0、負数などを指定すると読み込みエラーになります。
- 未知の正の版番号も保持します。ノードごとにその番号以下の最新の実装を使います。未登録のノード名は読み込めません。

## ノードを変更するとき

FSML の `FullName` と公開する端子は維持します。変更のないノードは登録作業が不要です。
各ノードには暗黙の V1 があり、`NodeVersion` 属性で変更した版だけを追加します。
例えば V1、V3、V5 があるとき、V4 のスクリプトでは V3 を選びます。

公開クラスが V1 です。修正時は同じクラス内に非公開の派生クラスを追加し、変更する処理だけをオーバーライドします。

```csharp
[NodeVersion(2, typeof(ExampleFlowSourceObject.V2))]
public partial class ExampleFlowSourceObject : ExecutableFlowSourceObject
{
    // 既存の端子と V1 の処理は維持する
    internal sealed class V2 : ExampleFlowSourceObject
    {
        public override void In(FlowEventArgs e)
        {
            // V2 の処理
        }
    }
}
```

- 登録時に実装を版の降順に並べ、読み込み時に対象の型を選びます。ノードの処理内では版を判定しません。
- 実装クラスはエディターの一覧に公開しません。自動生成された AutoFast コードを共有するため、出力プロパティを変更するときは基底のプロパティを virtual にして派生側で override します。
- 共有スコープへのイベント伝播は呼び出し元の InvokeEvent ノードの版に従います。個々の受信ノードは所属するファイルの版で解決されます。
- ノード以外の処理でファイルの版が必要な場合は `FlowSourceManager.ScriptVersion` を使います。共有の静的変数に実行中の版を保存しないでください。

## V1 と V2 の主な差

V1 は、Hashtable.GetValue でキーがなくても Success に進み、Value を読んだ時点で例外が発生する動作を保持します。V2 は Failed に進み、Value は null になります。
ArrayList の操作、スコープの伝播、ビット位置、型判定、短い色指定などにも版による違いがあります。
V1 のファイルを V2 に移行する場合は、特に Success と Failed の接続先を確認してから属性を変更してください。
