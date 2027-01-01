# IMChg

Windows 用の画像形式の変換ツールです。PNG など、サイズの大きい画像が多いフォルダや、圧縮ファイル（ZIP、7z、RAR）の容量を減らせます。

- **フォルダも圧縮ファイルもまとめて変換**: サブフォルダと、ZIP、7z、RAR の中の画像も対象にできる
- **速い**: 複数の画像を同時に変換する。初期設定では CPU の半分までにし、ほかの作業を妨げない
- **安全**: 変換中は元のファイルに手を加えない。終わってから、残すか、削除するか、移動するかを選ぶ
- **無駄な変換をしない**: 小さくならない画像、透過のある画像（JPEG にする場合）、アニメーションは変換しない（設定で変更できる）

![メイン画面](docs/main.png)

## 使い方

1. 変換ルールを確認します。最初は PNG → JPEG（品質 90%）だけが登録されています。
2. 画像ファイル、フォルダ、圧縮ファイルを、ウィンドウにドラッグ＆ドロップします。`IMChg.exe` にドロップしても登録できます。
3. 「変換開始」を押します。変換後の名前が重複する場合は、名前を直す画面が表示されます。
4. 終わると、結果がブラウザで表示されます。変換前のファイルをどうするかを選びます。

![変換結果](docs/report.png)

この例の画像は見本用に作ったもので、特によく縮みます。実際に減るサイズは、画像の内容と品質によって変わります。

ZIP は、変換中は「元の名前_conv.zip」として作ります。変換前のファイルを「削除する」か「別フォルダに移動」を選ぶと、元の名前に置き換えます。

7z と RAR は、変換後は ZIP になります（`x.7z` → `x.zip`）。同じ名前のファイルがある場合は「x_conv.zip」のような名前にします。

### 対応形式

| | 形式 |
|---|---|
| 変換前 | JPEG、PNG、WebP、AVIF、TIFF、BMP、GIF、DDS |
| 変換後 | JPEG、PNG、WebP、AVIF、TIFF、BMP |

### 注意

- Exif（撮影日時、位置情報など）は、変換後のファイルに残りません。1 色 16 ビットの画像は 8 ビットになります
- パスワード付きの圧縮ファイル、分割された圧縮ファイル、圧縮ファイルの中の圧縮ファイルは変換しません

### 使うのをやめるとき

設定画面の「IMChg関連ファイルを全削除して終了」を押してから、`IMChg.exe` のあるフォルダを削除します。次のファイルが削除されます。画像や圧縮ファイルは削除しません。

| 種類 | 場所 |
|---|---|
| 設定 | `ドキュメント\RadianTools\IMChg\IMChg.config.json` |
| 変換結果 | `ドキュメント\RadianTools\IMChg\Reports\IMChg_日時.html` |
| エラーの記録 | `%LOCALAPPDATA%\RadianTools\IMChg\IMChg.log` |

## ビルド

.NET 10 SDK 以降が必要です。

```powershell
dotnet build IMChg.slnx -p:Platform=x64
dotnet test IMChg.slnx
```

配布用の exe（NativeAOT、.NET の導入が不要）を作るには、Visual Studio の「C++ によるデスクトップ開発」も必要です。`publish` フォルダの中身をすべて配布します。

```powershell
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
dotnet publish src/IMChg/IMChg.csproj -c Release -r win-x64 -o publish
```

`rsimage.dll` と `dav1d.dll`（`src/IMChg/native`）は、[IMV](https://github.com/radian-jp/IMV.Avalonia) のものと同じです。更新するときは、IMV の手順で作ったものをコピーします。

スレッド数ごとの速さは、次のコマンドで測れます。

```powershell
dotnet run --project tests/IMChg.Bench -c Release -- 作業フォルダ
```

## ライセンス

[Unlicense](LICENSE)

使用しているサードパーティ製ソフトウェアのライセンスは、[third-party-licenses](src/IMChg/third-party-licenses/README.md) を参照してください。
