# Avatar Checks

Unity で Humanoid Prefab を検査します。Edit Mode ではプレビューシーンで倍率ごとに NDMF を実行します。Play Mode では専用の空シーンで一度ビルドしたアバターを動かし、再生中に倍率を切り替えます。元のシーンや Prefab は保存しません。

## 動作環境

- Unity 2022.3.22f1
- NDMF 1.15.4
- VRChat SDK Avatars 3.10.7
- Gesture Manager（任意）

## VPM での導入

[VCC にリポジトリを追加](https://vpm.ecto0310.jp/add-repo)し、対象プロジェクトで **Avatar Checks**（`jp.ecto0310.avatar-checks`）をインストールします。

VRChat SDK Avatars と NDMF は VPM の依存関係です。NDMF を取得できるリポジトリも有効にしてください。ポーズには SDK の ProxyAnim を使います。Gesture Manager は手動確認用で、自動テストには不要です。

## 使い方

Unity の Tools → Avatar Checks から実行します。

- **Check selected prefab** は Project で選択した Prefab を検査します。設定がなければ等倍で実行し、交差と頭部装飾の判定を省きます。
- **Run project checks** は [設定ファイル](#設定例) の `inputs` を対象にします。実行中は Play Mode への移行やスクリプトの変更を避けてください。
- **Stop after current check** で中止できます。
- **Open latest report** で直近の結果をブラウザに表示します。倍率を選び、画像をクリックして拡大できます。

## Play Mode での衣装追従テスト

[設定ファイル](#設定例) に検査対象と衣装のマテリアル名を指定してください。Edit Mode から次のメニューを選ぶと Play Mode に入り、検査が終わると元に戻ります。

- Tools → Avatar Checks → Play Mode → **Run project checks** で全対象を実行します。
- 同じサブメニューの **Check selected prefab** で Project ウィンドウの選択対象だけを実行します。
- 途中で止めるには Unity の再生を停止します。完走した場合のみ status.txt に Finished が入ります。
- Tools → Avatar Checks → **Open latest report** で画像、倍率ごとの判定、TSV を確認できます。

検査用の PlayableGraph で歩行、走行、しゃがみ、着座の順に姿勢を切り替えます。0.4秒かけてクリップの20%地点まで遷移し、最低0.75秒かつ12フレーム待ってから撮影します。動作中の揺れ方やフレームレートによって値は変動します。

Play Mode の TSV には、静止時から推定身長の2%を超えて移動した衣装頂点の割合を記録します。判定は次のとおりです。

- 静止以外で左太ももが回転しない、衣装頂点が見つからない、または移動した衣装頂点が10%未満の場合は失敗です。
- 歩行と走行では左右の足首のうち低い方が静止時より推定身長の20%を超えて上がった場合も、IK や姿勢の異常として報告します。
- 手首や足首が推定身長の10%以上移動した場合、静止時にその関節から身長の5.5%以内にある衣装頂点を調べます。16頂点以上あり、その8割以上の移動量が関節の移動量の4分の1未満なら追従不足として報告します。
- 衣装の一部だけを検査対象にする場合は判定が合わない場合があります。素体を clothes に含めると、衣装の追従不良を見逃す原因になります。

これらは衣装の置き去りを見つけるための目安です。PhysBone が動いていても布の貫通や形状の崩れは画像で確認してください。VRChat の実機動作や FX メニューの検査は含みません。

## 設定例

プロジェクトの `ProjectSettings/jp.ecto0310.avatar-checks.json` を作成します。Edit Mode と Play Mode で同じ設定を使います。

```json
{
  "inputs": ["Assets/Avatars/Example.prefab"],
  "scales": [1, 0.8, 1.2],
  "skin": "^Body",
  "clothes": "^(Dress|Shirt)",
  "headAttachments": [
    { "prefab": "^Example$", "descendant": "^Hat$", "count": 1 }
  ]
}
```

inputs には Prefab またはフォルダーを指定します。フォルダーは再帰検索します。scales はルートの元のスケールに掛ける倍率です。skin と clothes はビルド後のマテリアル名、prefab と descendant はルートと装飾のオブジェクト名に対する正規表現です。

## Edit Mode の結果の読み方

Logs/AvatarChecks/日時/ に index.html、画像、status.txt、report.tsv を生成します。

- status.txt の OK はスクリプト欠落、NDMF ビルド、Humanoid、頭部装飾の個数・親子関係・回転時の相対位置、スキンメッシュとマテリアルの参照、姿勢変更と撮影の検査が通ったことを示します。警告は Unity と NDMF の Console でも確認してください。
- 静止時と歩行・走行・しゃがみ・着座の各クリップの20%時点を撮影します。倍率ごとに画角を合わせます。
- TSV の数値は描画中の SkinnedMeshRenderer で衣装と交差した素体の三角形数です。対象がない場合は -1 です。意図的な重なりも数え、同一平面の接触や完全な包含は検出できません。合否には使いません。
- PhysBone、実行中の倍率変更、表情メニュー、VRChat クライアントでの挙動は別途確認してください。
