# IMChg

Windows 用の画像形式の変換ツールです。PNG など、サイズの大きい画像が多いフォルダや、圧縮ファイル（ZIP、7z、RAR）の容量を減らせます。

- **フォルダも圧縮ファイルもまとめて変換**: サブフォルダと、ZIP、7z、RAR の中の画像も対象にできる
- **速い**: 複数の画像を同時に変換する。初期設定では CPU の半分までにし、ほかの作業を妨げない
- **安全**: 変換中は元のファイルに手を加えない（拡張子を揃える設定をオンにした場合の、名前の変更を除く）。終わってから、残すか、削除するか、移動するかを選ぶ
- **無駄な変換をしない**: 小さくならない画像、透過のある画像（JPEG にする場合）、アニメーションは変換しない（設定で変更できる）

**[ダウンロード](https://github.com/radian-jp/IMChg/releases/latest)** ｜ [更新履歴](CHANGELOG.md)

![メイン画面](docs/main.png)

## 使い方

ダウンロードした zip を展開し、`IMChg.exe` を起動します。.NET などの導入は不要です。`IMChg.exe` だけを取り出すと動きません。

1. 変換ルールを確認します。最初は PNG → JPEG（品質 90%）だけが登録されています。
2. 画像ファイル、フォルダ、圧縮ファイルを、ウィンドウにドラッグ＆ドロップします。`IMChg.exe` にドロップしても登録できます。すでに起動している場合は、そのウィンドウの一覧に加わります。
3. 「変換開始」を押します。変換後の名前が重複する場合は、名前を変えて変換するか、すでにあるファイルを更新する（変換したものに置き換える）か、スキップするかを選ぶ画面が表示されます。更新する場合、古いファイルは、変換後の確認画面を閉じたときに、ごみ箱に移します（設定で、完全に削除することもできます）。同じ画像の可能性があるものは、最初からスキップが選ばれています。小さな違いは見分けられないことがあるため、確かめてから変換してください。
4. 終わると、結果がブラウザで表示されます。変換後の画像を確かめて、変換前のファイルをどうするかを選びます。画質などが期待と違う場合は、「変換を取り消す」で変換前の状態に戻せます。

![変換結果](docs/report.png)

この例の画像は見本用に作ったもので、特によく縮みます。実際に減るサイズは、画像の内容と品質によって変わります。

ZIP は、変換中は「元の名前_conv.zip」として作ります。変換前のファイルを「削除する」か「別フォルダに移動」を選ぶと、元の名前に置き換えます。

7z と RAR は、変換後は ZIP になります（`x.7z` → `x.zip`）。同じ名前のファイルがある場合は「x_conv.zip」のような名前にします。

PDF は、変換ルールの入力形式で PDF を選んだ場合だけ、ページごとの画像を入れた ZIP に変換します（`x.pdf` → `x.zip`、中は `001.jpg`、`002.jpg` …）。高い解像度でスキャンした PDF は小さくなりやすく、文字が中心の PDF は、たいてい大きくなるため変換されません。

### 対応形式

| | 形式 |
|---|---|
| 変換前 | JPEG、PNG、WebP、AVIF、TIFF、BMP、GIF、DDS、PDF |
| 変換後 | JPEG、PNG、WebP、AVIF、TIFF、BMP |

### 注意

- Exif（撮影日時、位置情報など）は、変換後のファイルに残りません。1 色 16 ビットの画像は 8 ビットになります
- 設定の「変換後と同じ形式の画像も、拡張子を変換ルールに揃える」をオンにすると、元のファイルの名前を直接変えます（`a.jpeg` → `a.jpg`）。変換後に「削除しない」を選んでも、元の名前には戻りません（戻す場合は「変換を取り消す」を選びます）
- 「変換を取り消す」を選べるのは、変換が終わった直後の画面だけです。閉じた後や、削除か移動をした後は取り消せません
- PDF は、ページ全体を画像として描き直します。文字の検索やコピー、リンク、しおりは残りません。必要な場合は、変換後に元の PDF を削除しないでください
- パスワード付きの PDF と、圧縮ファイルの中の PDF は変換しません
- パスワード付きの圧縮ファイル、分割された圧縮ファイル、圧縮ファイルの中の圧縮ファイルは変換しません

### 使うのをやめるとき

設定画面の「IMChg関連ファイルを全削除して終了」を押してから、`IMChg.exe` のあるフォルダを削除します。次のファイルが削除されます。画像、圧縮ファイル、PDF は削除しません。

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

## リリースの手順

バージョンのタグをプッシュすると、GitHub Actions（[release.yml](.github/workflows/release.yml)）が上の手順で発行し、`IMChg_バージョン.zip` を添付したリリースの下書きを作ります。

1. 使用しているライブラリに、既知の脆弱性がないかを確認します。`rsimage.dll` と `dav1d.dll` は、IMV の手順で確認します。

   ```powershell
   dotnet list src/IMChg package --vulnerable --include-transitive
   ```

2. `src/IMChg/IMChg.csproj` の `Version` を上げます。
3. [CHANGELOG.md](CHANGELOG.md) の「未リリース」を、`## 0.1.0 (2027-01-31)` のように、バージョンと日付に書き換えます。この部分がリリースの説明になります。
4. 画面を変えた場合は、`docs` の画像を撮り直します。
5. 自動テストを実行し、発行した exe の動作を確認して、コミットします。
6. バージョンと同じ名前のタグを付け、コミットと一緒にプッシュします。TortoiseGit では、プッシュ画面で「タグを含める」にチェックを入れます。

   ```powershell
   git tag 0.1.0
   git push origin main 0.1.0
   ```

7. GitHub の [Actions](https://github.com/radian-jp/IMChg/actions) で完了を確認します。
8. [Releases](https://github.com/radian-jp/IMChg/releases) にできた下書きの説明と zip を確認し、公開します。

タグと `Version` が違う場合や、`CHANGELOG.md` にそのバージョンの内容がない場合は、途中で止まります。

Actions の画面で「リリース」を選び、「Run workflow」で手動実行すると、リリースを作らずに zip だけを作れます。できた zip は、実行結果の画面からダウンロードできます。

## ライセンス

[Unlicense](LICENSE)

使用しているサードパーティ製ソフトウェアのライセンスは、[third-party-licenses](src/IMChg/third-party-licenses/README.md) を参照してください。
