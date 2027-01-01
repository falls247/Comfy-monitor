## 概要

ComfyUI（既定 `http://127.0.0.1:8188`）のキュー数・直近の処理時間・ETA（推定終了時刻）と、GPU 使用率・VRAM・GPU 温度を、トレイと常に最前面のオーバーレイに表示する Windows 常駐アプリ。直近のプロンプトで生成した画像はスライド表示する。C# .NET 10 WinForms（`net10.0-windows`、`win-x64`）で作っている。ComfyUI 本体（`F:\image\ComfyUI`）には手を入れず、HTTP API を読むだけ。

**改修・調査は** `dev/docs/codebase_overview.md` **から始める。** 冒頭の目次で節を選び、`rg -n "^##" dev/docs/codebase_overview.md` で位置を調べて、その節だけを読む。overview には処理の流れ、スレッドの決まり、改修の手順、テストとの対応、落とし穴をまとめてある。この CLAUDE.md にはその要点だけを書く。

## コマンド

```powershell
dotnet build                                               # ソリューション全体（ComfyMonitor.slnx）
dotnet test tests/ComfyMonitor.Tests                       # 全テスト（xUnit）
dotnet test tests/ComfyMonitor.Tests --filter "FullyQualifiedName~EtaEstimatorTests"   # 1 クラスだけ
dotnet test tests/ComfyMonitor.Tests --filter "FullyQualifiedName~QueueTrackerTests.TransientTimeout_StillFiresOnDrain"  # 1 件だけ
dotnet run --project src/ComfyMonitor                      # デバッグ実行
dotnet run --project src/ComfyMonitor -- --startup         # 自動起動と同じ動き（トレイに格納したまま）
dotnet publish src/ComfyMonitor -c Release -p:PublishSingleFile=true -o publish        # 単一の exe を publish\ に出す
.\build.bat                                                # テスト → publish を一括で行う（notest でテストを飛ばす）
.\build.bat release 1.6.1                                  # リリース用。版を固定する（付けないと git のタグから決めた版になる）
```

- Lint（静的チェック）の仕組みは入れていない。ビルド時の警告ゼロを保つ。
- 開発中は、動作確認やビルドのために起動中の `ComfyMonitor` を終了してよい。
- **二重起動は Mutex で防いでいる。** すでに常駐していると、新しく起動しても何も表示せずに終わる。publish でも、`publish\ComfyMonitor.exe` が実行中だと上書きに失敗する（`UnauthorizedAccessException`）。
- 作業完了時は開発ビルド版を起動し、ユーザーに画面と動作の確認を促す。起動中の別プロセスがある場合は上記の扱いに従い、起動できたことを完了報告に記す。
- エージェントのコマンド実行環境から GUI アプリ（WinExe）を起動するとき、`Start-Process` 単体だと PowerShell が即終了してプロセスごと回収され、オーバーレイ表示前に終了する。`Start-Process -FilePath "<exe>" -WorkingDirectory "<dir>" -Wait` を使い、常駐実行（`IsDaemon: true` 等）でプロセスを維持してから別コマンドで `monitor.log` の `overlay: 起動で表示` と生存を確認する。

## 全体像

`TrayAppContext` がまとめ役。UI スレッドの `System.Windows.Forms.Timer` で `PollAsync` を回し、取得した値を表示に配る。

```
ComfyClient（/prompt, /history?max_items=1, /view, HEAD /view）─┐
NvmlGpuMonitor（nvml.dll を P/Invoke）───────────────────────────┼─▶ TrayAppContext ─▶ OverlayForm / NotifyIcon
HistoryParser・QueueTracker・EtaEstimator・BarAnimator・PreviewPlaylist（純粋ロジック）─┘
```

- テストは、UI と I/O に依存しない純粋ロジック（`HistoryParser`、`QueueTracker`、`EtaEstimator`、`BarAnimator`、`PreviewPlaylist`、`Thumbnail.Fit`、`Format`、`OverlayForm` の静的メソッド、`StartupRegistration` の解析）だけを対象にしている。新しい判定ロジックも、この形に切り出してテストする。テストはすべて `tests/ComfyMonitor.Tests/MonitorLogicTests.cs` にあり、アプリ側は `InternalsVisibleTo` で `internal` を公開している。
- `OverlayForm` **はレイヤードウィンドウ。** 行は半透明、プレビューは不透明にするため、`Form.Opacity` は使っていない。`Render()` が 32bit ARGB のビットマップに描き、`LayeredWindow.Update`（`UpdateLayeredWindow`）で画面に出す。`OnPaint` は空なので、`Invalidate()` は効かない。表示を変えたら `Render()` を呼ぶ。文字は GDI+ の `DrawString` で描く。GDI の `TextRenderer` はα値を壊す。
- 処理はすべて UI スレッドで動く。`ConfigureAwait(false)` を使うのは `ComfyClient` の中だけ。`Task.Run` を使うのは画像のデコードと縮小だけ。再入は `_polling`、`_previewLoading`、`_checkingSlide` のフラグで防いでいる。

## 壊しやすい仕様

- `queue_remaining` には実行中の 1 件も含まれる。生成中は ComfyUI の応答が遅れて、一時的にタイムアウトする。`QueueTracker` は 15 秒（`ResetAfter`）未満の途切れでは状態を保つ。タイムアウト 1 回でリセットすると、完了通知を取りこぼす（実際に起きた不具合）。
- history の outputs には、途中の PreviewImage が出す `type=temp` の画像も入る。プレビューは `output` を優先する。
- プレビュー画像は、ユーザーがすぐ削除することを前提にしている。ファイルはロックしない。切り替える前に `HEAD /view` で存在を確かめ、404 なら外す。応答が無い・通信に失敗した（null）ときは外さない。
- 冷却完了の通知（`CoolDownTracker`）は、完了の通知と同じポーリングで起きたら 1 回にまとめる（続けて出すと、後の通知で前の通知が消える）。
- 位置の補正（`KeepOnScreen`）で収める画面は窓の左上で決める。窓の大部分が重なる画面で決めると、下に別のモニターがある構成で、伸びた窓が下のモニターへ移る。最小表示（`DisplayMode`）でマウスを乗せたときは、本体の窓を広げて足す（別窓は出さない。CPU・MEM は重ねない）。広げる向きは本体のあるモニターの中に収まる側で、広げている間の位置は保存しない。
- オーバーレイのダブルクリックは表示モードの切り替え、トリプルクリックはメモ欄（`MemoForm`）の出し入れ。ダブルクリックは 3 回目が来ないことを待ってから確定する（約 0.5 秒遅れる）。
- 自動起動は、HKCU の Run キーに `"<exe>" --startup` を登録する。`--startup` 付きでも手動の起動と同じくオーバーレイを出す（Issue #30。以前は出さなかった）。サインイン直後はモニターが揃っていないことがあるので、起動後 2 分は画面内へ寄せた位置を保存せず、モニターが揃ったら保存位置へ戻す（`OverlayForm.HoldSavedLocation`）。
- settings.json は `SettingsWatcher` で監視していて、外部で編集すると `ApplySettings` ですぐに反映する。アプリ自身の保存は `AppSettings.LastWrittenJson` と比べて無視する。状態を持つ設定項目（タイマー・表示・接続先）を足したら、`ApplySettings` にも反映処理を足す。
- 設定は `%APPDATA%\ComfyMonitor\settings.json`、ログは `%APPDATA%\ComfyMonitor\monitor.log`。通知の不具合は、まずログの `queue 1 -> 0` と `notify:` を確かめる。

## 文書の更新

ファイルやクラスの追加・削除・改名、処理の流れやスレッドの決まり・永続化の変更、改修の手順の変更、テストの追加をしたら、同じコミットで `dev/docs/codebase_overview.md` も直す。見出しを変えたら、冒頭の目次も直す。

## ユーザーからの特殊指示

「～としてリリース」と指示があったら、次の作業を一括して行う（～は版。例：「0.8.8としてリリース」）。

- 変更のコミット
- PUSH、mainマージ
- ローカルのmainでpullし、リモートと同期
- ビルド済みexeのリリース（GitHub のリリース `v<版>`）。exe は `build.bat release <版>` で作る（右クリックメニューに出る版になる）

