# BVEEX_VehicleSelector(仮称)
[BVEEX](https://bveex.okaoka-depot.com/)を使用した**BVE Trainsim 6 向けシナリオ選択拡張プラグイン**

※BVE Trainsim 5では動作しません。

## このプラグインに関しての注意点

- Claude Codeを用いたVibeコーディングで作成されております。
- このプラグインを使用した際に出る不具合に関して、**路線データ・車両データ制作者にお問い合わせするのは絶対にしないでください。**
  - 不具合が発生した場合、発生した動作環境・路線データ及び車両データの組み合わせをIssueもしくは開発者の[X(旧Twitter)](https://x.com/Mirai_Scarlet/status/2134946861161251085)のリプライにご報告ください。リプライでは取りこぼす危険性が高いためIssue推奨。

## このプラグインによってできること
- デフォルトで非表示になる車両未指定等のシナリオファイルを選択画面に表示・選択を可能にする
  - 各種ステータスは色分け(車両未指定:橙色、車両ファイルなし:赤色、BVE6非対応車両が指定:紫色)される

![alt text](image.png)
- シナリオロード前に読み込み車両の指定を行うことができる
  - 使用する車両データの`Bvets Vehicle x.xx`が記述されているファイルを選択する
  - BVE5用(32bitプラグインのみで構成されるファイル)の車両データもそのまま読み込み可能です
  - 指定車両通りに読み込む場合、シナリオ選択画面の「指定車両でそのまま読み込む」にチェックを入れることで従来通りに読み込み可能です
- 「走行音を編集」ボタンで割当られている走行音を変更可能
  - UIに関しては改善の余地有り、検討中
- **上記変更はPI上でのみ行い、実際のファイルには手を加えません**


## 動作環境

- Windows 11(64bit)
- BVE Trainsim 6(6.0.7554.619)
  - BVE Trainsim 5では使用できません
- BVEEX 2.x (2.1.51225.1 以降を推奨)
- .NET Framework 4.8 以降

## 導入
最新版のBVEEX本体の導入が必須です。導入前に必ず導入してください。

以下の 2 つを `C:\Users\Public\Documents\BveEx\2.0\Extensions\` に同じ配置でコピーします。
- `VehicleSelector.dll`
- `VehicleSelector\AtsHost32.exe` 


## 各種仕様について
[specification.md](https://github.com/MiraiScarlet/BVEEX_VehicleSelector/blob/main/specification.md)を参照

## ビルド
```
dotnet build -c Release
```
BveEX 本体 (`C:\Users\Public\Documents\BveEx\2.0`) の DLL を参照します。場所が違う場合は `-p:BveExDir=...` で指定してください。

## 既知の不具合

- `ATSHost32.exe`がウイルス対策ソフトにウイルスと誤認される可能性があります。不安な方は導入をお控えください。

## バージョン履歴
2026/12/20 v0.1α 暫定公開