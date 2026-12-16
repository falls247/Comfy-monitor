# ComfyMonitor コードベース概要

## 目次
| 節 | 見出し | 説明 |
|---|---|---|
| 1 | 位置づけ | 何のためのアプリか |
| 2 | 全体像 | 層と依存の向き |
| 3 | ファイルマップ | どのファイルに何があるか |
| 4 | 処理の流れ | 1 回のポーリングで何が起きるか |
| 5 | スレッド規約 | UI スレッドで守ること |
| 6 | 改修レシピ | よくある改修の手順 |
| 7 | テスト対応表 | どのテストが何を守っているか |
| 8 | 落とし穴 | 間違えやすい点 |
| 9 | 調べ方 | 動作確認・デバッグ |
| 10 | 更新ルール | この文書をいつ直すか |

## 1. 位置づけ
ローカルで動く ComfyUI（既定は `127.0.0.1:8188`）のキュー数、直近のプロンプトの処理時間、GPU 使用率、VRAM、GPU 温度を、タスクトレイと常に最前面のオーバーレイに表示する Windows 常駐アプリ。C# .NET 10 の WinForms で作っている。ComfyUI 本体には何も手を加えず、HTTP API を読むだけ。

## 2. 全体像
```
Program ─▶ TrayAppContext（まとめ役・UI）
              ├─▶ OverlayForm（表示）── Format
              ├─▶ ComfyClient（HTTP）── HistoryParser
              ├─▶ NvmlGpuMonitor（nvml.dll P/Invoke）
              ├─▶ QueueTracker（完了の検知・純粋ロジック）
              ├─▶ StartupRegistration（HKCU Run）
              └─▶ AppSettings（%APPDATA%\ComfyMonitor\settings.json）
```
依存は上から下への一方向。`HistoryParser`、`QueueTracker`、`Format` は UI と I/O に依存しない。テストはこの 3 つを対象にする。

## 3. ファイルマップ
| ファイル | 役割 |
|---|---|
| `src/ComfyMonitor/Program.cs` | Mutex で二重起動を防ぎ、アプリを起動する |
| `TrayAppContext.cs` | Timer、トレイアイコンの描画、メニュー、通知、終了処理 |
| `OverlayForm.cs` | 枠なし・最前面のウィンドウ。行を自前で描画し（`OnPaint`）、使用率の背景バー、温度の警告色、Ctrl+ホイールでの拡大縮小を扱う |
| `ComfyClient.cs` | `GET /prompt` と `GET /history?max_items=1` を呼ぶ。失敗したら null を返す |
| `HistoryParser.cs` | history の `status.messages` のタイムスタンプ差から処理時間を出す |
| `QueueTracker.cs` | キュー数が「>0 → 0」に変わったことを検知し、件数と経過時間をまとめる |
| `NvmlGpuMonitor.cs` | NVML（NVIDIA Management Library）で GPU 使用率、VRAM、温度を取る |
| `Format.cs` | 表示用の文字列を整形する（オーバーレイ、ツールチップ、通知で共用） |
| `tests/ComfyMonitor.Tests/` | xUnit のテスト |

## 4. 処理の流れ
1. `TrayAppContext` のコンストラクタで `_timer`（`PollIntervalMs` ごと）を開始し、1 回目の `PollAsync` をすぐ実行する。
2. `PollAsync` は `ComfyClient.GetQueueRemainingAsync` を呼ぶ。未接続のときは null が返る。
3. 接続できていれば `GetLastRunAsync` → `HistoryParser.Parse` で `_lastRun` を更新する。未接続の間は前の値を表示し続ける。
4. `NvmlGpuMonitor.Read` で GPU の値を取る。
5. `QueueTracker.Update` が完了を検知したら `ShowBalloonTip` で通知する。
6. `OverlayForm.UpdateView`、`SetTrayIcon`、`_tray.Text` を更新する。

## 5. スレッド規約
- 処理はすべて UI スレッドで動く（`System.Windows.Forms.Timer` と、await 後に UI のコンテキストへ戻る仕組み）。`ComfyClient` の中だけが `ConfigureAwait(false)` で、呼び出し側は UI のコンテキストに戻る。
- `_polling` フラグで、前の取得が終わる前に次が始まらないようにしている。HTTP のタイムアウトは 2 秒。
- NVML の呼び出しは同期だが一瞬で終わるので、UI スレッドで呼んでよい。

## 6. 改修レシピ
| やりたいこと | 触る場所（順に） | 注意・テスト |
|---|---|---|
| 表示項目を足す | `GpuSnapshot` か `LastRunInfo` → 取得するクラス → `OverlayForm.UpdateView` に `Row` を追加（バーを出すなら `Fraction` に 0〜1 を渡す）→ `BuildTooltip` | 行の幅は `RowChars` 文字分で固定。ツールチップは 127 文字で切り詰める |
| 拡大率の刻みや範囲を変える | `OverlayForm.NextScale` / `MinScale` / `MaxScale` | `OverlayScaleTests` を直す |
| 設定項目を足す | `AppSettings`（範囲の補正は `Load`）→ 使う場所 | 既存の settings.json にキーが無い場合は既定値になる |
| 通知の条件を変える | `QueueTracker.Update` | `QueueTrackerTests` を直す |
| 複数 GPU に対応する | `NvmlGpuMonitor` で `nvmlDeviceGetCount` を使い、snapshot を配列にする | 今はオーバーレイが 4 行固定 |
| ComfyUI の API が変わった | `ComfyClient` / `HistoryParser` | 実際の応答を `HistoryParserTests` に追加する |

## 7. テスト対応表
| テスト | 守っている仕様 |
|---|---|
| `HistoryParserTests` | 成功・エラーのときの処理時間、空や壊れた JSON は null |
| `QueueTrackerTests` | 流し切ったとき 1 回だけ通知する。再接続して 0 のときは通知しない |
| `OverlayColorTests` | 温度がしきい値と、しきい値 +5°C を超えたときの色 |
| `OverlayScaleTests` | Ctrl+ホイール 1 ノッチで 10% ずつ拡大縮小し、0.6〜3.0 倍の範囲に収める |

`dotnet test tests/ComfyMonitor.Tests` で実行する。

## 8. 落とし穴
- `queue_remaining` には**実行中の 1 件も含まれる**。
- VRAM は `nvmlDeviceGetMemoryInfo_v2` で取っている（nvidia-smi と同じく予約領域を除く）。v1 だと約 300MB 多く出る。v2 が使えないときだけ v1 にフォールバックする。
- `/history?max_items=1` は最新の 1 件を返す（ComfyUI の `get_history` は `offset<0` のとき末尾から数える）。WebUI で履歴を消すと Last は「--」になる。
- 処理時間は `execution_start` から `execution_success`/`error`/`interrupted` までで、キューで待った時間は含まない。
- トレイアイコンは `GetHicon` で作ったハンドルを `DestroyIcon` しないと GDI リークになる。値が変わったときだけ作り直している。
- 終了時に `_tray.Visible=false` にしないと、トレイにアイコンの残骸が残る。
- オーバーレイには `WS_EX_NOACTIVATE` を付けていない。付けるとクリックしても前面化できず、Ctrl+ホイールを受け取れない。表示したときにフォーカスを奪わないよう `ShowWithoutActivation` を true にしている。
- 温度のバーは 0〜100°C を 100% として描く。拡大率は settings.json の `OverlayScale` に保存する。
- 自動起動はレジストリに exe のパスを登録する。exe を移動したら登録し直す（メニューの項目をいったんオフにしてからオンにする）。

## 9. 調べ方
- API を直接見る：`curl http://127.0.0.1:8188/prompt`、`curl "http://127.0.0.1:8188/history?max_items=1"`
- GPU の値を突き合わせる：`nvidia-smi --query-gpu=utilization.gpu,memory.used,temperature.gpu --format=csv`
- 設定：`%APPDATA%\ComfyMonitor\settings.json`（トレイメニューから開ける。変更は再起動後に反映される）
- 自動起動：`reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ComfyMonitor`

## 10. 更新ルール
ファイルやクラスの追加・削除・改名、処理の流れやスレッド規約・永続化の変更、改修レシピの手順、テストの追加をしたら、同じコミットでこの文書も直す。実装と食い違っていたら実装を正しいものとする。
