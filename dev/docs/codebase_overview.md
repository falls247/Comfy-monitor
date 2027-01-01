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
| `src/ComfyMonitor/Program.cs` | Mutex で二重起動を防ぐ。自動起動の登録形式を直し、`--startup` 付きかどうかを `TrayAppContext` に渡す（表示は手動の起動と同じ。違うのは起動直後の位置の保存だけ） |
| `TrayAppContext.cs` | Timer、トレイアイコンの描画、メニュー、通知、終了処理 |
| `OverlayForm.cs` | 枠なし・最前面のウィンドウ。`Render` でテーマに応じて行と枠を描画し、使用率の背景バー（`BarAnimator` で滑らかに動かす）、画像プレビューのスライド表示、温度の警告色、Ctrl+ホイールでの拡大縮小を扱う。一番上の時刻の行（`ClockText` / `ClockParts` / `ClockColor` でテーマごとの書式と色、`ClockLarge` なら大きな文字の行＝`Row.Big`。高さは数字の実寸＋余白の `_bigRowHeight`）と、設定中の時刻アラームのカウントダウン行（`ClockAlarmText` / `ClockAlarmColor` / `ClockAlarmTargetColor` でタイマー行の下に `HH:MM:SS` を出す）を `_clockTimer` で毎秒描き直す |
| `ComfyClient.cs` | `GET /prompt`、`GET /history?max_items=1`、`GET /view`（画像）を呼ぶ。失敗したら null を返す |
| `Thumbnail.cs` | プレビュー用の縮小画像の生成（`Create`）と、枠に収めるサイズの計算（`Fit`） |
| `CountdownTimer.cs` | タイマーの状態（`CountdownTimer`：経過時刻から残りを計算。完了は 1 回だけ）、長押し（`HoldRepeat`）、ボタンの配置（`TimerLayout`）。UI 非依存 |
| `ClockAlarm.cs` | 時刻アラームの翌日設定・確認要否・発報時刻・残り時間の判定（`ClockAlarmSchedule`）。UI 非依存 |
| `AnalogClock.cs` | 時刻表示形式（`ClockStyle`）と、四角いアナログ時計の針角度・正方形外周交点・2 段年月日・配置・サイバーパンク 12 時マーカー傾きの計算（`AnalogClock`）。UI 非依存 |
| `OverlayForm.AnalogClock.cs` | `OverlayForm` のアナログ時計モード（高さ 6 行分、テーマ別文字盤と右側 2 段年月日）の GDI+ 描画 |
| `ClockAlarmForm.cs` | 時刻の行のダブルクリックで開く枠なしダイアログ。時分秒の上下のボタンで調整し、テーマの色・枠・フォントを本体と合わせる |
| `VisualAlert.cs` | パルス・フラッシュの波形（`AlertWave`）と状態（`VisualAlert`：原因ごとに持ち、フラッシュ優先）。UI 非依存 |
| `OverlayForm.Timer.cs` | `OverlayForm` のタイマー行の描画・ボタン操作と、明滅の描画（`_alertTimer`） |
| `TrayAppContext.Timer.cs` | タイマーの計測（`_countdownTick`）、完了の通知、簡易タイマー・視覚通知のメニュー |
| `TrayAppContext.ClockAlarm.cs` | 1 件の時刻アラームを設定・保存し、`OverlayForm.SetClockAlarm` に反映する。UI Timer で発報し、タイマー完了と同じ音と視覚通知を使う |
| `PreviewPlaylist.cs` | スライドする画像の並びと位置。削除された画像を参照で 1 枚ずつ外せる。`StopAtLast` で一巡後に最後の画像で止める（UI 非依存） |
| `LayeredWindow.cs` | `UpdateLayeredWindow` のラッパー。ピクセルごとのα値でオーバーレイを画面に出す |
| `OverlayWidth.cs` | 横幅の計算。文字数で持つ（`OverlayWidthChars`、0 は既定の 30 文字）。補正（`Normalize` / `Effective`）、ドラッグの移動量から文字数（`Drag`）、右端の枠か（`IsRightEdge`）（UI 非依存） |
| `OverlayMode.cs` | 表示モード（`DisplayMode`：選択項目表示／最小表示）。本体に出す行（`MainRows`。最小表示に時刻を足すかは `CompactRowsFor`）、最小表示中にマウスを乗せて広げるか（`ExpandsOnHover`）と、そのときの上端と向き（`Expand`）、モードを変えて大きさが変わったときの位置（`AnchorResize`）、ダブルクリックの判定（`IsDoubleClick`）、続けて押した回数（`ClickCounter`：ダブル・トリプルクリックの区別）（UI 非依存） |
| `MemoForm.cs` | メモ欄とタブの操作、本文・履歴・保存の管理、入力欄の切り替え |
| `MemoEditorHost.cs` | 同梱ページを WebView2 に読み込み、タブごとに編集・選択を同期する |
| `MemoEditor/` | CodeMirror の Markdown 編集、表示用装飾、表とキー操作。生成済み `editor.html` を exe に埋め込む |
| `MemoTabBar.cs` | タブをテーマ別に独自描画し、標準スクロールバーを使わず横送りする |
| `MemoTabs.cs` | タブの本文・名前・MD 状態と選択を保存。旧 `memo.txt` は残して初回読み込み |
| `MemoMarkdown.cs` | WebView2 を使用できないときの Markdown 装飾・編集。RichTextBox の原文位置で範囲を計算する |
| `MemoLogic.cs` | メモ欄の元に戻す・やり直しの履歴（`MemoHistory`：既定 20 件、続けた入力は 1 件にまとめる）、置く位置（`MemoLayout.Place`）、ドラッグ後の高さ（`DraggedHeight`）、オーバーレイの行に置くボタンの位置（`ButtonRects`）、行の文字がボタンにかかるか（`ButtonsNeedOwnRow`）、細いスクロールバーのつまみ（`ScrollThumb` / `FirstLineAt`）、コピー・カットの対象（`Target`）（UI 非依存） |
| `AppVersion.cs` | 右クリックメニューに出す版（Issue #16）。ビルド時に入れた InformationalVersion を読む |
| `ShowDesktopShortcut.cs` | Win+D のキー入力と表示状態の一時退避。キー入力は Windows に渡す |
| `TopmostKeeper.cs` | オーバーレイをタスクバーの上に重ねて置いたとき、タスクバーの下に隠れたら前へ戻す。前面のウィンドウが変わったとき（WinEvent）と 0.5 秒ごとに重なり順を調べる。隠れたかどうかの判定（`FindCoveringTaskbar`）は UI 非依存。右クリックメニューを開いている間は動かさない |
| `EtaEstimator.cs` | 直近の成功した 1 件の実行時間から、キューの残り時間と終了時刻を推定する（UI 非依存） |
| `CoolDownTracker.cs` | キュー完了後、GPU 温度が `CoolDownTempC` を下回ったら 1 回だけ知らせる。`CoolDownReminder` は、その後キューが空のまま `CoolDownRemindMin` 分過ぎたら 1 回だけ再通知する（どちらも UI 非依存） |
| `NotificationSound.cs` | 通知音の設定値（`SoundQueueDone`・`SoundCoolDown`・`SoundCoolDownRemind`）の解釈（`NotificationSound`、UI 非依存）と、選んだ音でバルーンを出す `BalloonNotifier`（`Shell_NotifyIcon` を P/Invoke） |
| `BarAnimator.cs` | バーの表示値を目標値へ指数的に近づける（UI 非依存） |
| `HistoryParser.cs` | history の `status.messages` のタイムスタンプ差から処理時間を出す |
| `QueueTracker.cs` | キュー数が「>0 → 0」に変わったことを検知し、件数と経過時間をまとめる |
| `NvmlGpuMonitor.cs` | NVML（NVIDIA Management Library）で GPU 使用率、VRAM、温度を取る |
| `OverlayRows.cs` | オーバーレイの行のフラグと、メニューの並び（`OverlayRowSet.MenuItems`）。画像プレビューも `Preview` として行と同じに扱う（`Text` は文字の行だけ）。文字の行が全部オフのときの扱い（`Effective`）と、文字の最後の 1 行をオフにさせない判定（`CanHide`）（UI 非依存） |
| `SystemMonitor.cs` | CPU 使用率（PDH の `% Processor Utility`。取れなければ `GetSystemTimes` の前回との差、`CpuPercent`）、実効クロック（PDH の `Processor Frequency` × `% Processor Performance`、`EffectiveGhz`）、物理メモリの使用量（`GlobalMemoryStatusEx`）を取る。PDH のクエリを持つので `Dispose` する |
| `IoMonitor.cs` | 物理ディスクごとのアクティブな時間・読み書きの速度と、通信量（受信・送信・リンク速度）を PDH のワイルドカードのカウンタで取る。監視するアダプタは既定の通信経路から自動で選ぶ（`NetworkAdapter` で固定可）。`Dispose` する |
| `SettingsWatcher.cs` | settings.json の変更を監視し、外部で編集した内容を UI スレッドで `TrayAppContext.ApplySettings` に渡す |
| `AppLog.cs` | `%APPDATA%\ComfyMonitor\monitor.log` に、キュー数の変化・通知・例外を追記する（1MB で 1 世代だけ回す）。各行に `[PID]` を付ける。どのスレッドから呼んでもよい |
| `LifecycleLog.cs` | 起動（`launch`：版・親プロセス・引数）、未処理の例外、Windows からの終了要求、プロセスの終了を記録する。UI スレッドの例外はダイアログを出さずにログに書いて動き続ける |
| `Format.cs` | 表示用の文字列を整形する（オーバーレイ、ツールチップ、通知で共用） |
| `tests/ComfyMonitor.Tests/` | xUnit のテスト |
| `build.bat` | テスト → `dotnet publish` で `publish\ComfyMonitor.exe` を作る。実行中の exe があれば止まる。ダブルクリックで起動したときだけ最後に `pause` する。`release <版>` で版を固定する |
| `assets/` | README に載せるオーバーレイの画像（作り方は改修レシピ） |

## 4. 処理の流れ
1. `TrayAppContext` のコンストラクタで `_timer`（`PollIntervalMs` ごと）を開始し、1 回目の `PollAsync` をすぐ実行する。
2. `PollAsync` は `ComfyClient.GetQueueRemainingAsync` を呼ぶ。未接続のときは null が返る。
3. 接続できていれば `GetLastRunAsync` → `HistoryParser.Parse` で `_lastRun` を更新する。未接続の間は前の値を表示し続ける。
4. `NvmlGpuMonitor.Read` で GPU の値を、`SystemMonitor.Read` で CPU とメモリの値を、`IoMonitor.Read` でディスクと通信量の値を取る（ディスクは `ShowDisks` に入っているものだけに絞って渡す）。「表示する項目」のチェックは `AppSettings.GetVisibleRows()`（`Show*` と `PreviewEnabled` をまとめたフラグ）で `UpdateView` に渡す。`UpdateView` は全種類の行を `_built` に作り、`RefreshRowSets` が本体の行（`OverlayMode.MainRows`：最小表示なら CPU・MEM だけ）と、マウスを乗せて広げたとき足す行（`_extraRows`：チェックした行のうち CPU・MEM 以外）を選ぶ。オーバーレイでは ETA と GPU の間に置き、ツールチップでは切り詰めに備えて末尾に置く。
5. `EtaEstimator.Update` で ETA（推定終了）を計算し、`CoolDownTracker.Update` で冷却の完了を判定し、その結果を `CoolDownReminder.Update` に渡して再通知を判定する（再通知は `NotifyCoolDownRemind` が `Notify` の後に出す）。通知は `Notify` がまとめて出す。`QueueTracker.Update` が完了を検知したら `ShowBalloonTip` で通知する。
6. `OverlayForm.UpdateView`、`SetTrayIcon`、`_tray.Text` を更新する。`UpdateView` はバーの目標値を `BarAnimator.SetTarget` に渡し、差があれば `_animTimer`（16ms）を動かす。値が収まると `_animTimer` は止まる。
7. プレビューが ON で、`_lastRun.PromptId` が `_previewPromptId` と違えば、`LoadPreviewAsync` を待たずに開始する。`/view` から取った画像を `Thumbnail.Create` で長辺 768px に縮小し、`PreviewItem` にまとめて `OverlayForm.SetPreviewImages` に渡す（所有権も移る）。取れなかった画像（削除済みなど）は飛ばす。`_slideTimer` は `PreviewIntervalSec` ごとに `AdvanceSlideAsync` を呼ぶ。次に出す画像を `ComfyClient.ImageExistsAsync`（`HEAD /view`）で確かめ、404 なら `PreviewPlaylist.Remove` で外して次を確かめる。1 枚だけのときも、存在確認のためにタイマーを回す。「最終画像で停止」（`PreviewStopAtLast` → `PreviewPlaylist.StopAtLast`）が ON なら、最後の画像で `Next` が今の画像自身を返すので、タイマーは止めずに存在確認だけを続ける。

8. タイマーはポーリングと独立。動いている間だけ `_countdownTick`（50ms）が `TickCountdown` → `CountdownTimer.Poll`（完了なら `NotifyTimerDone`）→ `PushTimerView` → `OverlayForm.SetTimerView` / `SetCountdownWarning`。時計は `Environment.TickCount64`（スリープ中も進む）。ボタンは `OverlayForm.TimerButtonPressed` → `OnTimerButton`。
9. 視覚通知は `OverlayForm` が持つ `VisualAlert`。`AlertTimerCompleted` / `AlertExternal`（`PulseFor` から）/ `SetCountdownWarning` で始め、本体の左クリック（`DismissAlert`）で解除する。キューが再開したら `PollAsync` が `ClearExternalAlert` で ComfyUI のパルスだけを消す。通信失敗では解除せず、正のキュー件数を取得した時点で解除する。`_alertTimer` は表示中に `Render` し、非表示中は有限の通知の期限だけを処理する。`DrawAlertTint` が背景とバーの上・文字の下に色を重ねる。フラッシュの期限が来るとタイマー・時刻アラームの繰り返し音も止まる。本体かトレイアイコンの左クリックでも通知音の再生と繰り返しを止められる。
10. 時刻アラームは `OverlayForm` が時刻行上のダブルクリックを `ClockAlarmRequested` として通知し、`ClockAlarmForm` で設定する。日時は `settings.json` の `ClockAlarmAt` に保存し、`OverlayForm.SetClockAlarm` でタイマー行の下（タイマー非表示なら時刻行の下）に `HH:MM:SS` のカウントダウン行を出す（`settings.json` の外部編集は `ApplyClockAlarmSettings` で反映）。`TrayAppContext.ClockAlarm.cs` の `_clockAlarmTick` が発報時刻を見て、カウントダウン行を消し、タイマー完了と同じ通知音・視覚通知を出す。

## 5. スレッド規約
- 処理はすべて UI スレッドで動く（`System.Windows.Forms.Timer` と、await 後に UI のコンテキストへ戻る仕組み）。`ComfyClient` の中だけが `ConfigureAwait(false)` で、呼び出し側は UI のコンテキストに戻る。
- `_polling` フラグで、前の取得が終わる前に次が始まらないようにしている。HTTP のタイムアウトは 5 秒。
- `_polling` 中に来たティックは捨てずに `RefreshLocalView` を呼び、GPU・CPU・メモリ・I/O だけ読み直して、ComfyUI の値は `_shownComfy`（最後の結果）のまま表示する。`QueueTracker` などの追跡・通知は進めない（問い合わせが返ったときだけ）。ComfyUI が `127.0.0.1` で待ち受けていないと接続拒否まで約 2 秒かかり、以前は表示の更新がその間止まって、更新間隔を 0.25 秒にしても約 2 秒ごとにしか動かなかった。
- NVML の呼び出しは同期だが一瞬で終わるので、UI スレッドで呼んでよい。`SystemMonitor` も同じ。
- `TopmostKeeper` の WinEvent（`WINEVENT_OUTOFCONTEXT`）のコールバックは、フックを登録した UI スレッドのメッセージループで届く。コールバックのデリゲートはフィールドに持って、GC に回収させない。
- 時刻・時刻アラームの行は `_clockTimer`（UI スレッドの Timer）で、秒が変わった直後（次の秒の頭 +15ms）に `RebuildClockRow` → `Render` する。ポーリングとは独立。オーバーレイが非表示か、時刻とアラームのどちらも出す可能性が無い（`ClockWanted`）ときは止める。
- アラーム判定は `_clockAlarmTick`（UI スレッドの Timer）で、オーバーレイの表示状態に関係なく行う。予約した時刻は発報後に設定から消し、再起動後も未発報の予約を維持する。
- 画像のデコードと縮小だけは `Task.Run` で行う。`_previewLoading` で同時に 1 本しか走らせない。終了時は `_shutdown` でキャンセルする。読み込みが終わった時点で OFF・終了・履歴削除になっていたら、結果は捨てる。
- `AdvanceSlideAsync` は存在確認を await する。戻ってきたら `PreviewPlaylist.Generation` を比べ、その間に並びが差し替わっていたら何もしない。`_checkingSlide` で同時に 1 本しか走らせない。

## 6. 改修レシピ
| やりたいこと | 触る場所（順に） | 注意・テスト |
|---|---|---|
| テーマを変える | `AppSettings.Theme` / `GetTheme` → `TrayAppContext.SetTheme` / `ApplySettings` → `OverlayForm.SetTheme` と `MemoForm.SetTheme` | Classic・SciFi・Cyberpunk。未指定・未知の値は Classic。太字と余白の変更時はレイアウトを再計算する。バーの色は全テーマ共通。メモ欄は入力欄を作り直さず、背景と枠を本体と共有する |
| 描画を変える | `OverlayForm.DrawRows` / `EnsurePreviewLayer` → `Render` | `Invalidate()` は効かないので、`Render()` を呼ぶ。文字は GDI+ の `DrawString` で描く（`TextRenderer` はα値を壊す） |
| 表示項目を足す | `GpuSnapshot` / `SystemSnapshot` / `LastRunInfo` → 取得するクラス → `OverlayForm.UpdateView` に `Row` を追加（バーを出すなら `_bars.SetTarget` に 0〜1 を渡す）→ `BuildTooltip` | 行の幅は `_widthChars` 文字分（既定 `RowChars` の 30。右端の枠のドラッグで 12〜80）。入らない文字は `DrawRows` が「…」で省略する。ツールチップは 127 文字で切り詰める（優先度の低い行は最後に置く） |
| 表示・非表示を選べる行を足す | `OverlayRows` にフラグ（文字の行なら `Text` にも足す）→ `OverlayRowSet.MenuItems` に項目名（メニューに自動で並ぶ）→ `AppSettings` に `ShowXxx` と `IsRowVisible` / `SetRowVisible` の分岐 → `OverlayForm.UpdateView` で `Add(OverlayRows.Xxx, new Row(...))` | 既定は true にして、更新しても行が消えないようにする（Issue #10 のディスク・通信は既定で非表示とオーナーが決めた）。`RowVisibilityTests` に対応を足す |
| ディスク・通信量の表示を変える | `IoMonitor`（取得）→ `OverlayForm.UpdateView` の末尾（行の文字・バー）→ メニューは `TrayAppContext.RebuildIoItems` | 既定の行の幅（30 文字）に収める。速度は `Format.Rate`（5 文字以内）。`IoMonitorTests` を直す |
| 最小表示の行や、マウスを乗せたときの広げ方を変える | `OverlayMode.CompactRows` / `ExpandsOnHover` / `Expand` / `AnchorResize` → `OverlayForm.SetDisplayMode` / `SetHoverExpand` / `TrackHover` / `Collapse` / `CurrentRows` | `DisplayModeTests` を直す |
| 更新間隔の候補を変える | `TrayAppContext.PollChoicesSec` / `SlideChoicesSec` | 候補にない値も settings.json で指定できる |
| 時刻の書式・色を変える | `OverlayForm.ClockParts` / `ClockText` / `ClockColor` / `ClockDateColor`（サイバーパンクの日付だけ Cyan。通常の行は `DrawTinted` で日付の部分だけ塗り分け、省略するときは 1 色）→ 大きく出す行は `ClockRow` と `DrawRows`（`Big` の行）・`UpdateBigRowHeight` → アナログ時計は `AnalogClock.cs` / `OverlayForm.AnalogClock.cs` | 通常の行は 30 文字（`RowChars`）に収める。大きな文字（`BigFontRatio` 2 倍）は、時分秒と日付を合わせて行の幅に収める。アナログ時計は高さ 6 行分、右側に 2 段年月日。`Clock_MapsToShowClockAndFormatsPerTheme` / `AnalogClockTests` を直す |
| 時刻アラームを変える | `ClockAlarmSchedule` → `Format.AlarmCountdown` → `ClockAlarmForm` → `OverlayForm.HitClockRow` / `ClockAlarmRequested` / `ClockAlarmText` / `SetClockAlarm` → `TrayAppContext.ClockAlarm.cs` → `AppSettings.ClockAlarmAt` | `ClockAlarmTests` で翌日・確認・発報時刻・残り時間・HH:MM:SS 書式・テーマ別スタイル・モード別表示・設定保存を確かめる。発報後は設定と行を消し、タイマー完了と同じ通知音を使う |
| 時刻のホバー表示を変える | `OverlayForm.HitClockRow` → `TrackClockHover` / `StopClockHover` → `PacificStandardTimeText` | 時刻行に 700 ms 乗せると、その時点の太平洋標準時（通年 UTC−8）を表示する。行の外に出るかクリックすると消える。判定は最小表示の展開とは独立する |
| 横幅の範囲・掴める枠を変える | `OverlayWidth`（範囲・`Drag`・`IsRightEdge`）→ `OverlayForm.GripWidth` / `PressRightEdge` / `EndResize` / `DrawResizeGrip` | `OverlayWidthTests` を直す。幅は文字数で保存する（拡大率・DPI が変わっても同じ見た目の幅に） |
| タイマーの動きを変える | `CountdownTimer` → `TrayAppContext.Timer.cs`（`OnTimerButton` / `PushTimerView` / `UpdateTimerSound`）→ `OverlayForm.Timer.cs` | `CountdownTimerTests` を直す。調整中のリセットは最後に開始した設定へ戻し、完了後は `0:00` にする。狭い幅ではボタンを縮小する。残りは経過時刻から計算する |
| 明滅の波形・色を変える | `AlertWave` → `OverlayForm.DrawAlertTint` | `VisualAlertTests` を直す。1 秒に 3 回を超えない |
| 視覚通知の継続時間を変える | `VisualAlert.DurationChoicesSec` → `AppSettings.VisualAlertDurationSec` → `BuildVisualAlertDurationMenu` / `ApplyTimerSettings` | 0 は永続。期限は通知ごとの発報時刻から数え、設定を変えても解除済みの通知は復活させない。残り 3 秒の警告はカウントダウンに連動する |
| 通知にパルスを足す | `AppSettings` → `TrayAppContext.PulseFor` / `BuildVisualAlertMenu` | 元の通知が無効ならパルスも出さない。同時に起きても 1 つ |
| ETA の推定方法を変える（例：直近 N 件の平均にする） | `EtaEstimator.Update` | `EtaEstimatorTests` を直す |
| バーの追従速度を変える | `BarAnimator.TimeConstantFor` | `BarAnimatorTests` を直す |
| プレビューの対象画像を変える | `HistoryParser.ParseImages` | `PreviewTests` を直す |
| 透過度の刻みや範囲を変える | `OverlayForm.NextOpacity` / `ClampOpacity` / `MinOpacity` | `OverlayOpacityTests` を直す |
| 拡大率の刻みや範囲を変える | `OverlayForm.NextScale` / `MinScale` / `MaxScale` / `MaxFocusScale` | `OverlayScaleTests` を直す |
| 設定項目を足す | `AppSettings`（範囲の補正は `Normalize`）→ 使う場所 → 状態を持つもの（タイマー・表示・接続）なら `TrayAppContext.ApplySettings` にも反映処理を足す | 既存の settings.json にキーが無い場合は既定値になる。`CopyFrom` はリフレクションで全項目を写すので、写す処理を足す必要はない |
| 通知の条件を変える | `QueueTracker.Update` | `QueueTrackerTests` を直す |
| 複数 GPU に対応する | `NvmlGpuMonitor` で `nvmlDeviceGetCount` を使い、snapshot を配列にする | 今はオーバーレイが 4 行固定 |
| README の画像を作り直す | 一時的なテストで `OverlayForm` を作り、`UpdateView` に見本の値を渡す → `SettleBars` → `RenderFrame` を暗い背景に重ねて `assets/overlay.png` / `assets/overlay-preview.png` に保存する | 画面を撮ると、半透明の行の後ろにある画面や、生成した画像が写り込む。そのためアプリの描画処理で描く。プレビューの画像は見本のグラデーションにする。一時テストはコミットしない。STA のスレッドで動かす |
| リリースの exe を作る | `build.bat release 1.6.1`（`-p:ReleaseVersion=1.6.1` を渡す）→ GitHub のリリース `v1.6.1` | 版を付けずに作ると、git のタグから決めた版（例 `1.6.0-2-gbb68c6a`、未コミットの変更があれば `-dirty`）になる。リリースの時点ではまだタグが無いので、必ず版を付ける。`AppVersionTests` |
| メモ欄のボタンや履歴を変える | `MemoForm`（ボタン・キー操作）→ `MemoHistory`（履歴の件数・まとめ方）/ `MemoLayout` | `MemoHistoryTests` / `MemoLayoutTests` を直す。履歴はメモリにしか無い（再起動で消える） |
| メモのタブバーを変える | `MemoTabBar`（描画・インライン名前変更・ドラッグ）→ `MemoTabBarLayout`（表示範囲・ヒット判定）→ `MemoForm` | タブの書体と基準サイズは本文とそろえ、倍率とモニターの DPI で求めたピクセルサイズで計測・描画する。半透明でも文字の輪郭が滑らかになるよう `AntiAliasGridFit` を使う。SF と Cyberpunk の選択タブは左上を切り欠く。IME 変換中の Enter は名前の確定に使わない。`MemoTabBarTests` / `MemoFormInteractionTests` を確認する |
| タブの削除・復元やダイアログを変える | `MemoForm.DeleteTab` / `RestoreClosedTab` / `ShowCompanionDialog` → `OverlayForm.CompanionUiOpen` | 内容ありの削除は設定に関係なく確認。閉じたタブの履歴は終了時に消える。前面維持の競合とメニュー操作は `MemoFormInteractionTests` で確認する |
| Markdown の表示・記号・表を変える | `MemoEditor/` の構文解析と装飾 → WebView2 → `MemoForm` | 表示だけを変える操作は原文・履歴・保存に反映しない。互換記法の `[] ` と `[ ] ` は段落内の各行で判定し、完了項目の本文に取り消し線を付ける。表は全行で同じ比率で列幅を割り振り、メモ欄の幅で折り返す。生成済み HTML を更新し、チェック切り替え、原文選択、IME を確認する |
| 代替の Markdown 入力欄を変える | `MemoMarkdown.Parse` → `MemoTextBox.DrawMarkdownMarkers` / `CheckboxBounds` → `MemoForm` の `CheckboxClicked` | RichTextBox は選択中の行を原文で表示し、IME 変換中の書式適用を保留する。`MemoMarkdownTests` / `MemoTextBoxMarkdownTests` を確認する |
| MD ボタンの表示を変える | `MemoForm.PublishButtons` → `OverlayForm.DrawMemoButtons` / `MarkdownLabelFontSize` / `MarkdownActiveColor` | 配列は右端から並ぶため MD はカットの後。文字は矩形に収まるサイズで折り返さず描く。ON はテーマ別の明るい背景で示し、クリックは `ToggleMarkdown` と設定保存に通す |
| リストや書式のキー操作を変える | `MemoEditor/` のキー処理 → `MemoForm` の履歴と保存。RichTextBox は `OnBoxKeyDown` → `MemoMarkdown` | IME 変換中の Enter・Esc は IME に渡す。空のリスト項目は Enter で抜ける。貼り付けや書式変更は続けて入力した文字と別に取り消せることを確認する |
| ComfyUI の API が変わった | `ComfyClient` / `HistoryParser` | 実際の応答を `HistoryParserTests` に追加する |

## 7. テスト対応表
| テスト | 守っている仕様 |
|---|---|
| `ShowDesktopTests` | Win+D の判定、キーリピート抑制、一時退避と手動・自動復帰 |
| `CountdownTimerTests` | 経過時刻からの計算（大きく飛んでも完了は 1 回）、超過の表示、一時停止、時間の繰り上がりと下限、色の区分、長押しの間隔と量、ボタンの配置、表示モードとタイマー行 |
| `ClockAlarmTests` | アラーム日時の保存、過去時刻の翌日設定、23 時から 0 時は確認を省く判定、発報時刻の境界、残り時間の計算、`HH:MM:SS` 書式、3 テーマの書式・色・3 秒以下の警告色、各表示モードでの行の表示有無 |
| `VisualAlertTests` | パルス 1 秒・フラッシュ 0.5 秒の波形、フラッシュ優先、原因別の解除と期限、通知ごとの期限更新、設定の保存互換性 |
| `HistoryParserTests` | 成功・エラーのときの処理時間、空や壊れた JSON は null |
| `QueueTrackerTests` | 途中で一時的にタイムアウトしても通知を取りこぼさない。流し切ったとき 1 回だけ通知する。再接続して 0 のときは通知しない |
| `MemoTabsTests` | 旧メモの移行、元ファイルの保持、複数タブの保存と破損時の読み込み失敗 |
| `MemoTabBarTests` | タブ列と追加ボタンの配置、はみ出し時の送り、拡大時のヒット判定 |
| `MemoFormInteractionTests` | 実際のメモ欄・タブ・メニューと所有ダイアログを使い、インライン名前変更、IME、ドラッグと保存、各削除操作の確認表示と前面表示、編集中のタブ幅変更、未保存本文、キャンセル、復元を検証する |
| `MemoEditorSessionTests` / `MemoEditor/table.test.js` | 古いタブの通知と通知順序、改行の扱い、表の変形とセルの原文位置 |
| `MemoMarkdownTests` | 対応記法・選択行・原文の保持とコピー・カット |
| `OverlayColorTests` | 温度の警告色、サイバーパンクの四隅の透過、SF枠の左右の装飾（内側の二重線・四隅のブラケット・辺中央の太線）の対称性。本体とメモ欄は `ThemePadding` と `FramePath` を共有する。標準以外は高さ調整用パネルを隠し、メモ欄の外側寄りの枠内でドラッグを受ける |
| `PreviewTests` | output 画像を優先し、無ければ temp を使う。縦横比を保って枠に収める。スライドは最後から最初に戻る |
| `EtaEstimatorTests` | 連続実行のときは直前の終了時刻を、空のキューに投入したときは投入した時刻を開始時刻にする。エラーの実行時間は使わない。履歴が無いとき・キューが空のときは null |
| `TempBarTests` | 30°C 以下は 0、80°C 以上は 1 で、その間は比例する。色は青→緑→赤 |
| `NotificationSoundTests` | 通知音の設定値の解釈（空＝Windows 既定、`none`、Media のファイル名、絶対パス、見つからなければ Windows 既定に戻す）とメニューの表示名 |
| `CoolDownReminderTests` | 冷却完了から指定時間後に 1 回だけ再通知する。キューの再投入・未接続で取り消す。0 分はオフ。残り時間（`Remaining`）と、Temp の行の表示（`OverlayForm.CoolingLabel`：`Alert <42°C`／`Cooling <42°C`／`Alert in 2min06sec`） |
| `CoolDownTrackerTests` | 完了後にしきい値を下回ったら 1 回だけ出す（しきい値ちょうどでは出ない）。冷える前に再投入したら取り消す。完了時点で冷えていればすぐ出す。未接続でも待ち続ける |
| `BarAnimatorTests` | τ（時定数）経過で約 63% 進み、目標値に吸着して止まる。時定数は更新間隔の 3 割（80〜1500ms） |
| `OverlayOpacityTests` | Alt+ホイール 1 ノッチで 5% ずつ変え、0.2〜1.0 に収める |
| `SettingsReloadTests` | 範囲の補正、テーマの正規化と再読み込み、書かれていない項目は既定値、壊れた JSON は null、`CopyFrom` が全項目を写す |
| `CoolDownResumeTests` | 起動時の冷却待ちの引き継ぎ（最近終わっていて、まだ熱いときだけ）。`DescribeChanges` の書式 |
| `SinceFinishedTests` | キューが空のときの ETA 欄（Done +経過時間（終了時刻））。時計がずれていてもマイナスにしない |
| `OverlayScaleTests` | Ctrl+ホイール 1 ノッチで 10% ずつ拡大縮小し、0.5〜3.0 倍の範囲に収める（下限は標準の半分） |
| `PreviewPlaylistTests` | 削除された画像を外すとき、表示中の位置を保ち、外した画像を破棄する。最後の 1 枚まで外しても落ちない。`StopAtLast` で最後に留まり、止まっていた画像を外すと新しい末尾に移る（先頭へ戻らない） |
| `SystemMonitorTests` | CPU 使用率は idle の差 ÷（kernel の差 + user の差）で出す。差が 100ms 分に満たないときと逆行のときは null。`Show*` はキーが無ければ true |
| `CpuUtilityTests` | CPU 使用率はタスクマネージャーと同じく 100% で止める。NaN は null |
| `CpuClockTests` | 実効クロックは基本クロック × % Processor Performance（100% 超えあり）。カウンタが取れない（0・NaN）ときは null |
| `RowVisibilityTests`（`SystemMonitorTests` 内） | `Show*` と行の対応（プレビューは `PreviewEnabled`）。文字の行が全部オフなら ComfyUI の行を足す。文字の最後の 1 行はメニューでオフにできない。プレビューはいつでもオフにできる |
| `PacificStandardTime_UsesUtcMinusEightYearRound`（`SystemMonitorTests` 内） | 夏と冬のどちらも UTC−8 で、日付が前日に変わる時刻の書式 |
| `DisplayModeTests` | 既定は選択項目表示、知らない値でも設定ファイル全体を壊れた扱いにしない。最小表示は CPU・MEM だけ。マウスを乗せて広げるとき、画面の下半分なら上へ（下端を動かさない）、上半分なら下へ広げ、本体のあるモニターからはみ出さない。モード切替で下半分なら下端をそろえる。ダブルクリックは時刻と位置で判定する。マウスを乗せて広げるのは最小表示で `HoverExpand` がオンのときだけ（キーが無い設定ファイルではオン） |
| `IoMonitorTests` | ディスク・通信量の行は既定で出さない。ディスクの行は「いつも出せる行」に数えない。設定の配列は中身で比べてログに出す。速度は 5 文字以内。ドライブ文字の無いディスクは `Disk<番号>`。PDH のアダプタ名の置き換え。アクティブな時間は 100 − % Idle Time を 0〜100 に収める。通信のバーは送受信の多いほう ÷ リンク速度 |
| `TopmostKeeperTests` | オーバーレイより上にあって重なっているタスクバー（`Shell_TrayWnd` / `Shell_SecondaryTrayWnd`）を見つける。重ならなければ何もしない。複数あれば一番上のもの。間にオーバーレイに重なる自プロセスの窓（メニューなど）があれば上げない（Issue #20） |
| `OverlayPlacementTests` | 位置の補正は画面全体を基準にする。タスクバーの上の位置は動かさず、画面の外だけ押し戻す。外したモニターや小さいモニターの座標に残った窓は、残った画面の中へ戻す。自動起動の直後に保留した保存位置へは、そのモニターが揃ってから戻す（`HeldLocationToRestore`） |
| `AppVersionTests` | メニューの版の表示（`+` 以降のメタデータは出さない、空なら `?`）。ビルドしたアプリに版が入っている |
| `ClickCounterTests` | 続けた押下を 1〜3 回と数え、4 回目は新しい 1 回目。間が空く・位置がずれると数え直す。ダブルクリックを確定した後の押下は 3 回目にしない |
| `MemoHistoryTests` | 1 秒以内に続けた入力は 1 件にまとめる。カット・全消去は入力とまとめない。20 件を超えたら古いものから捨てる。やり直しは元に戻した順の逆にたどり、また元に戻せる。元に戻した後に入力やボタンの操作をしたら、やり直しは捨てる |
| `MemoTextBoxTests` | 切り取り・貼り付け・削除は入力とまとめない印（`InEditCommand`）が立つ。RichTextBox 自身の元に戻すは使わず `UndoRequested` に回す |
| `MemoTextBoxMarkdownTests` | 実 RichTextBox で非表示の太字記号をまたぐドラッグ、編集直後の古いマーカー位置の破棄、IME 変換中のマーカーの維持と終了後の書式更新を確かめる |
| `MemoLayoutTests` | 高さは倍率 1 の値で持ち、拡大率を掛けて出す。画面の下半分なら上、上半分なら下に、オーバーレイと同じ幅で置く。入らなければ広いほうに縮める。ドラッグはオーバーレイから遠い縁。コピー・カットは選択範囲、無ければ全文。ボタンは行の右端から左へ並べる。行の文字がボタンにかかるときだけボタン用の行を足す。全消去の確認は既定で出す。つまみは見えている行の割合で、全部見えていれば出さない |
| 時刻（`SystemMonitorTests` の `Clock_MapsToShowClockAndFormatsPerTheme`、`DisplayModeTests` の `MainRows_CompactCanIncludeClock`、`AnalogClockTests`） | `ShowClock` と時刻の行の対応。`ClockLarge`・`ClockAnalog`・`ClockInCompact` は既定でオフ。`ClockAnalog` と `ClockLarge` は排他（両方 true ならアナログ優先で補正）。テーマごとの書式（標準 `2026/01/02 03:04:05`、SF `2026-01-02T03:04:05`、サイバーパンク `2026.01.02 // 03:04:05`）がロケールに左右されず 30 文字に収まる。最小表示に時刻を足せる。アナログ時計の針角度・正方形外周交点・2 段日付・狭幅での日付非表示・サイバーパンク 12 時マーカーが外枠の黄色斜線と同じ傾き（`-0.60/0.68`） |
| `OverlayWidthTests` | 幅のキーが無ければ既定（0）、12〜80 に補正。ドラッグは 1 文字単位（四捨五入）で範囲に止まり、文字の幅が測れないときは動かさない。右端の枠は掴める幅の中だけ |
| `StartupRegistrationTests` | Run キーの値（引用符・引数付き、古い形式）から exe のパスを取り出す。登録するコマンドに `--startup` を付ける |

`dotnet test tests/ComfyMonitor.Tests` で実行する。

## 8. 落とし穴
- 右端の枠の操作（`PressRightEdge`）は、窓の移動（`WM_NCLBUTTONDOWN` の `HTCAPTION`）より前に判定し、`ClickCounter` に数えない（数えると枠のダブルクリックで表示モードまで切り替わる）。枠のダブルクリックは自前の `_edgeLastMs` で判定する。掴んでいる間（`_resizing`）は `TrackHover` で広げも戻しもしない（カーソルが窓の外に出ても、最小表示の広げた表示を縮めない）。広げている間に幅を変えても縮めない（縮めると枠がカーソルの下から逃げる）。プレビューは幅と同じ一辺の正方形なので、幅を広げるとプレビューも大きくなる。
- 行の高さは全行同じではない（時刻を大きく出すと `Big` の行ができる）。窓の高さ・プレビューの位置・メモ欄のボタンの位置は、行の数（`rows.Length`）ではなく `RowsHeight` / `RowTop`（ピクセル）で数える。`Big` の行の高さはフォントの行の高さではなく字形の実寸で決める（フォントの高さだと数字の上に余白が出る）。`Big` の行にはメモ欄のボタンを重ねず、ボタン用の行を足す。
- 最小表示の時刻は `ClockInCompact` だけで決まり、「表示する項目」の時刻のチェック（`ShowClock`）とは関係しない（最小表示は固定の行を出すモードなので）。
- `queue_remaining` には**実行中の 1 件も含まれる**。
- 生成中（特に最後の画像保存）は ComfyUI の応答が遅れ、ポーリングが一時的にタイムアウトする。`QueueTracker` は `ResetAfter`（15 秒）未満の途切れでは状態を保つ。以前はタイムアウト 1 回でリセットしていたため、完了通知を取りこぼしていた。HTTP のタイムアウトも 2 秒から 5 秒に延ばした。`EtaEstimator` も、途切れたときに状態を消さない。
- 冷却完了の通知：完了した時点ですでに冷えていれば、完了の通知に 1 行足して 1 回で出す（続けて出すと、後の通知で前の通知が消えるため）。冷える前にキューが >0 に戻ったら取り消す。GPU の値が取れない間は待ち続ける。
- 通知音はクリックで止められるよう、`BalloonNotifier` が `Shell_NotifyIcon(NIM_MODIFY)` に `NIIF_NOSOUND` を付けてバルーンを出し、`NotificationSound` が `PlaySoundW` で WAV または Windows のシステム通知音を再生する。バルーンに使う NotifyIcon の `_window`・`_id` は非公開フィールド。取得や無音バルーンの表示に失敗した場合は通常のバルーンにフォールバックし、その音は Windows が管理する。.NET の版を上げたら通知音を試す。完了と冷却完了を 1 回にまとめて出すときは、完了の音を使う。メニューで WAV を選ぶと、試聴のために 1 回鳴らす。
- 冷却完了の再通知（メニュー「冷却完了の再通知」、`CoolDownRemindMin`、0＝オフ）は冷却完了の通知の時刻から数え、1 回だけ出す。キューが >0 になる・新しく完了する・未接続（queue=null）になると取り消す（ComfyUI を閉じた後、翌日の再接続で古い再通知が出ないように）。冷却待ちと違い再起動では引き継がない。分数を途中で変えたら、冷却完了の時刻から数え直す。再通知を待っている間は、Temp の行の `Alert <42°C` の代わりに `Alert in 2min05sec`（`Format.RemindIn`、秒は切り上げ）を出す。表示はポーリングごとに更新する。
- `AppSettings.Load` は読み込んだ後に保存し直す。版が上がって増えた設定項目も settings.json に書き出される。
- settings.json を外部で編集すると、`SettingsWatcher` が約 0.3 秒待ってから読み直し、`ApplySettings` で反映する。アプリ自身の保存は `AppSettings.LastWrittenJson` と同じ内容なので無視する（無視しないと、保存→再読み込みを繰り返す）。壊れた JSON のときは、今の設定のまま動く。`ApplySettings` は保存しない。Host/Port を変えたら `ComfyClient` を作り直し、古いほうは 15 秒後に破棄する。GpuIndex を変えたら `NvmlGpuMonitor` を作り直す。
- キューが空のとき、ETA 欄には最後のプロンプトが終わってからの経過時間を出す（`Format.SinceFinished`）。終了時刻には history の `EndedAt` を使うので、アプリを再起動しても正しい値になる。
- 冷却待ちの状態はメモリにしか無い。そのため、起動して最初のポーリングで `CoolDownTracker.ResumeAfterRestart` を 1 回だけ呼ぶ。キューが空・最後の生成が 30 分（`CoolDownResumeWindow`）以内に終わっている・まだしきい値以上、のときは冷却待ちから始める。
- 通知する温度は、Temp の行に常に `Alert <40°C` と出す（待っている間は `Cooling <40°C`）。トレイメニューの項目名にも出す。以前は待っている間しか出さなかったので、settings.json を変えても反映されたように見えなかった。
- `ApplySettings` は、変わった項目を `settings reloaded: CoolDownTempC 42 -> 40` の形でログに書く（`DescribeChanges`）。冷却待ちの開始と終了もログに書く。
- アプリが消えたときは、`monitor.log` を同じ `[PID]` の行で追う。
  - `launch` → `start` の後に何も無い：外から強制終了された（`taskkill /F`、親のジョブごと終了など。これは何も書けない）。
  - `exit requested: メニューの「終了」`：ユーザーが終了した。`exit requested: 理由不明 (...)` なら、括弧内が `ExitThread` の呼び出し元。
  - `fatal exception`：ワーカースレッドの未処理例外で落ちた。`ui exception` は UI スレッドの例外で、アプリは動き続ける。
  - `session ending` / `overlay: WM_QUERYENDSESSION`：Windows のサインアウト・シャットダウン・更新。
  - `launch` の後に `start skipped`：二重起動だったので、すぐ終わった。
- エージェントのシェルから `Start-Process` で起動すると、セッションを閉じたときに一緒に止まることがある。動作確認で常駐させるときは `explorer.exe "<exe>"` で起動する（親が explorer になり、切り離される）。
- 通知が来ないときは、まず `monitor.log` に `queue 1 -> 0` と `notify:` が出ているかを見る。出ているのに表示されない場合は、Windows 側（応答不可モード、通知設定）を疑う。
- CPU 使用率は、タスクマネージャーと同じ PDH の `% Processor Utility`（動いていた時間の割合 × クロックの上がり下がり）を、100% で止めて出す。以前の `GetSystemTimes`（`% Processor Time` 相当）は、ターボ中に体感より 10〜20 ポイント低く出ていた（実測：Utility 63〜68% に対して 47〜50%）。`GetSystemTimes` は、PDH が使えないときの代わりとして残している。その累計は約 15.6ms 刻みでしか進まないため、全コア合計で 100ms 分に満たない差は捨てて前回の値を出す（設定の反映で `PollAsync` が続けて走ったときに 0% や 100% に振れないように）。起動直後の 1 回は「CPU : --」になる。メモリは「全体 − 利用可能」で、タスクマネージャーの「使用中」とほぼ同じ。
- 行と画像プレビューはメニューの「表示する項目」で 1 つずつ出し入れできる（以前はプレビューだけ別の項目「プレビューを表示」だった。Issue #10 で統合。settings.json のキーは互換のため `PreviewEnabled` のまま）。文字の行が残り 1 行になると、その項目は無効になり、オフにできない。settings.json で文字の行を全部 false にした場合は、ComfyUI の行を足す（空の窓はつかめず、右クリックもできなくなるため）。Temp の行を消すと、冷却待ちの表示（`Cooling <42°C`）も見えなくなる（通知は出る）。バーの目標値は行を消している間も更新するので、表示に戻したときに古い長さから動き出さない。
- CPU のクロックは、PDH のカウンタを英語名で追加する（`PdhAddEnglishCounterW`）。`PdhAddCounter` だと、日本語の Windows ではカウンタ名も日本語でないと通らない。`% Processor Performance` はターボ中に 100 を超えるので、`PDH_FMT_NOCAP100` を付けて読む（付けないと 100 で頭打ちになり、基本クロックしか出ない）。WMI の `Win32_Processor.CurrentClockSpeed` は基本クロック（3600）のまま動かないので使わない。値は `_Total`（全コアの平均）。
- バーの色は、ETA が青緑、CPU が橙、MEM が桃、GPU が青、VRAM が紫。VRAM・MEM が多いときの警告色も橙系なので、CPU のバーと並ぶと似て見えることがある。
- CPU 温度は未対応。Windows 標準で管理者権限なしに読める ACPI の温度ゾーン（`\Thermal Zone Information(*)\Temperature`）は、このマザーボードでは 301K（27.85°C）の固定値で、負荷をかけても変わらない。本物の値はカーネルドライバと管理者権限が要る（LibreHardwareMonitor などが常駐していれば、その WMI から読む方法はある）。
- VRAM は `nvmlDeviceGetMemoryInfo_v2` で取っている（nvidia-smi と同じく予約領域を除く）。v1 だと約 300MB 多く出る。v2 が使えないときだけ v1 にフォールバックする。
- `/history?max_items=1` は最新の 1 件を返す（ComfyUI の `get_history` は `offset<0` のとき末尾から数える）。WebUI で履歴を消すと Last は「--」になる。
- 処理時間は `execution_start` から `execution_success`/`error`/`interrupted` までで、キューで待った時間は含まない。
- トレイアイコンは `GetHicon` で作ったハンドルを `DestroyIcon` しないと GDI リークになる。値が変わったときだけ作り直している。
- 終了時に `_tray.Visible=false` にしないと、トレイにアイコンの残骸が残る。
- Alt+ホイールで行の部分の透過度（`_opacity`）を変え、`OverlayOpacity` に保存する。Alt を離したときにシステムメニューのキー操作モードに入らないよう、`WndProc` で `SC_KEYMENU` を捨てている。
- モニターを外す・付け替える・解像度や配置を変えると、オーバーレイが消えた画面の座標に取り残されることがある（Windows はツールウィンドウを必ず並べ直すとは限らない）。以前は位置の補正（`KeepOnScreen`）を起動時と拡大縮小・プレビュー切替のときにしか行わず、トレイから表示し直しても見えないままだった（Issue #11）。今は `WM_DISPLAYCHANGE` を受けたら 1 秒（`_displayTimer`）待ってから、表示したとき（`OnVisibleChanged`）と DPI の違うモニターへ移ったとき（`OnDpiChanged`。WinForms が変えた大きさを `ApplyLayout` で戻す）にも `KeepOnScreen` を呼ぶ。補正した位置は保存されるので、元のモニターをつなぎ直しても元の位置には戻らない。画面構成の変化は `overlay: 画面構成が変わった…` とログに書く。
- 位置の補正（`KeepOnScreen`）で収める画面は、窓の左上の位置で決める（`Screen.FromPoint`）。以前の `Screen.FromControl`（窓の大部分が重なる画面）だと、主モニターの下に別のモニターがある構成で、タスクバーの上から下へ伸びた窓（行を増やした、プレビューを出したなど）が下のモニターへ移っていた（Issue #10 の実機確認で見つけた）。DPI の違うモニターをまたぐと `WM_DPICHANGED` が入れ子で何度も来るので、`OnDpiChanged` では位置を直さず `_displayTimer` で 1 秒後に直す。
- ディスク・通信量（Issue #10）：行は既定で出さない（オーナーの決定）。ディスクはメニューの「表示する項目」の末尾に、つながっている物理ディスクを開くたびに並べ直す（`RebuildIoItems`）。保存する名前は PDH のインスタンス名（例「2 C:」）。番号はディスクのつなぎ方で変わることがあり、変わると別のディスクとして扱われる（もう一度チェックし直す）。ディスクと通信量の行は `OverlayRows.Text`（いつも出せる行）に含めない。ディスクを外すと行が消え、窓が空になりうるため。
- ディスクのバーは % Idle Time から出す「アクティブな時間」（タスクマネージャーと同じ）。% Disk Time は 100 を超えるので使わない。速度は 1K = 1024 バイトで、`R`（読み取り）`W`（書き込み）の後ろに毎秒の量を出す。
- 通信量は、既定の通信経路のアダプタ（`GetBestInterface` で 8.8.8.8 への経路を引く。経路表を見るだけで通信はしない）を 10 秒ごとに選び直す。有線がつながっていれば有線、無ければ Wi-Fi になる。`NetworkAdapter` に接続の名前（「Wi-Fi」など）か製品名を書くと固定できる。PDH の Network Interface のインスタンス名は製品名の `( ) # / \` を置き換えたもの（`PdhInstanceName`）。バーは送受信の多いほう × 8 ÷ リンク速度（Current Bandwidth）。Wi-Fi のリンク速度は実際に出る速さより大きいので、バーは短めに出る。
- 表示モード（Issue #10）：選択項目表示（`Selected`、既定）と最小表示（`Compact`：CPU・MEM だけ、プレビューなし）。メニューの「表示モード」かオーバーレイのダブルクリックで切り替え、settings.json の `DisplayMode` に文字列で保存する（enum のまま保存すると、書き間違えたとき設定ファイル全体が読めず既定値で上書きされるため）。切り替えで大きさが変わったら、画面の下半分にあれば下端を、上半分なら上端をそろえる（`AnchorResize`。タスクバーの上に置いた最小表示を広げても位置がずれない）。
- ダブルクリックは自前で判定する（`OverlayMode.IsDoubleClick`）。1 回目の押下でドラッグ（`WM_NCLBUTTONDOWN` によるシステムの移動ループ）に入るため。実機では 2 回目の押下が `Clicks=2` で届くことも確認した。
- トリプルクリックでメモ欄を出し入れする（Issue #15）。ダブルクリックはトリプルクリックの途中でもあるので、2 回目の押下ではすぐに表示モードを変えず、ダブルクリックの時間（`SystemInformation.DoubleClickTime`、既定 500ms）だけ待って 3 回目が来なければ切り替える（`_doubleClickTimer` → `ConfirmDoubleClick`）。そのため表示モードの切り替えは以前より約 0.5 秒遅れる。先に切り替えると窓の大きさが変わり、3 回目が窓の外に落ちる。確定したら `ClickCounter.Reset` で数え直す（直後の押下を 3 回目にしない）。
- メモ欄（`MemoForm`）は別の窓。オーバーレイはレイヤードウィンドウで、子のコントロール（RichTextBox）を描けないため。オーバーレイの `LocationChanged` / `SizeChanged` を受けて付いて動き、オーバーレイを隠すと一緒に隠れる。最小表示でマウスを乗せて広げている間は、カーソルがメモ欄の上にあっても広げたままにする（`SetHoverCompanion`。縮むとメモ欄がカーソルの下から逃げるため）。上か下かは `MemoLayout.Place` で決め、つかむ縁（`_grip`）はオーバーレイから遠い側。高さは settings.json の `MemoHeight`（画面に入らないときは縮めて出すが、保存値は変えない）。タブの内容と設定は `memos.json` に、入力が 1 秒止まったときと終了時に保存する。旧 `memo.txt` は残して最初のタブに読み込む（settings.json に入れると入力のたびに再読み込みが走る）。メモ欄を出していたかは保存しない（起動時は隠したまま）。Ctrl+Z（元に戻す）と Ctrl+Y・Ctrl+Shift+Z（やり直し）は RichTextBox 自身ではなく `MemoHistory` を使う。やり直しのボタンは置かない（ボタンが増えると行の文字にかかりやすく、ボタン用の行が増えるため。キーは「元に戻す」のツールチップで知らせる）。入力欄の右クリックメニューは RichTextBox 標準ではなく自前（`BuildEditMenu`）。標準の「元に戻す」は RichTextBox 自身の履歴を使うので、ボタンでの変更を戻せず、`MemoHistory` のやり直しも消してしまう。同じ理由で `WM_UNDO` / `EM_UNDO` も `MemoTextBox` で受けて `MemoHistory` に回す。`WM_CUT` / `WM_PASTE` / `WM_CLEAR` の間は `InEditCommand` を立て、直前の入力とまとめない。Esc で隠す。入力欄は全面を文字に使う。5 つのボタン（右端から 全消去・元に戻す・コピー・MD・カット）はメモ欄の中ではなく、メモ欄に接するオーバーレイの行（メモ欄が上なら一番上の行、下なら一番下の行）の右端に、オーバーレイが自前で描く（`OverlayForm.SetMemoButtons`。メモ欄を出している間だけ）。押したかは `OnMouseDown` で位置を見て判定し、`WM_MOUSEACTIVATE` に `MA_NOACTIVATE` を返してオーバーレイを前面化しない（メモ欄の入力を続けられるように）。行の文字がボタンにかかるときは、オーバーレイのメモ欄の側に空の行を 1 行足してボタンを置く（`DecideMemoRow`）。バーは行の幅いっぱいなので判定に入れず、ボタンは下地を塗ってバーの上に描く。足した行はメモ欄を閉じるまで外さない（文字の長さが変わるたびに窓が伸び縮みしないように）。メモ欄が上のときは、足した分だけ上へ伸ばして下端を保ち、外したら元の位置に戻して保存し直す。全消去は確認のダイアログを出す（既定は「いいえ」。settings.json の `ConfirmMemoClear` か右クリックメニューの「メモの全消去を確認する」で無効にできる）。メモ欄の透過は、オーバーレイと同じ透過度を窓全体（`Form.Opacity`）にかける。子のコントロールを置く窓はピクセルごとのα値を持てないので、文字も同じだけ透ける。読めなくならないよう 0.5 より薄くはしない（`MemoForm.MinOpacity`）。Ctrl+ホイールの拡大率（`OverlayScale`）はメモ欄にも掛ける（`MemoForm.SetScale`：文字は行と同じ 10pt × 倍率、高さ、つかむ縁の太さ。ボタンは行の高さで描くので自然に合う）。高さ `MemoHeight` は倍率 1 の値で持ち、出すときに倍率を掛ける（`MemoLayout.ScaledHeight` / `BaseHeight`）。拡大中にドラッグしても倍率 1 に直して保存するので、倍率を変えても高さの見え方の割合が変わらない。Windows 標準のスクロールバーは白く浮くので出さず（`ScrollBars.None`）、細いバーを自前で描く。ホイールは `MemoTextBox` が `EM_LINESCROLL` で行送りし、入力やカーソル移動で入力欄が自分でスクロールしたことは `WM_PAINT` の後に先頭の行を比べて知る。
- `RichTextBox` の `SelectionFont` は `EM_SETCHARFORMAT` に twips（pt × 20）を渡し、RichEdit 側がモニターの DPI を掛けて描く。125% モニター（120 DPI）で WinForms が `OnDpiChanged` で拡大済みの `Font.Size` をそのまま渡すと DPI が二重適用される（1.56 倍）。`MemoTextBox.BaseFontSizePoints` に DPI 非依存の基準 pt（`BaseFontSize * _scale`）を渡して書式に使う。チェックボックス記号（`[] ` / `[ ] ` / `- [ ] `）に別フォント・拡大サイズを当てるとベースライン段ズレと過大な横余白が起きるため、本文と同じフォントサイズで描き、`- [ ] ` の先頭箇条書き記号は `SetHidden(true)` で隠す。縦位置は `Font.Height` ではなく RichEdit の実測行送り（`GetVisualLineHeight`）の中央（`0.52f`）に合わせる。
- 版（Issue #16）は右クリックメニューの「終了」の上に出す。csproj の `SetVersionFromGit` が `git describe --tags --match v[0-9]* --dirty` の結果を InformationalVersion にする。git が無い・タグが無いときは csproj の `Version`。`-p:ReleaseVersion=x.y.z` を渡すと git を見ずにその版にする。SDK が付ける `+<コミットのハッシュ>` は `IncludeSourceRevisionInInformationalVersion=false` で止めた。
- 最小表示中にマウスを乗せると、`HoverDelayMs`（既定 500ms）後に本体の窓を広げ、選択項目のうち CPU・MEM 以外（`_extraRows`）とプレビューを足す（最初は別の小窓に出していたが、CPU・MEM が二重に出るのでオーナーの指示で取りやめた）。足す物が無ければ広げない（`CanExpand`）。上へ広げたときは、足す行とプレビューを上に、CPU・MEM を下に置く（`CurrentRows` / `PreviewOnTop`）。CPU・MEM の位置が変わらないので、乗せているマウスの下の表示が変わらない。広げている間の位置は保存せず（`KeepOnScreen` は何もしない）、外れたら `Collapse` で元の位置・大きさに戻す。外れたことは `MouseLeave` ではなく 50ms ごとにカーソル位置と今の（広げた）窓の範囲で調べる（`TrackHover`）。押したら（ドラッグ・ダブルクリック）先に元に戻す。
- マウスを乗せて広げる動きは、メニューの「表示モード」の「最小表示にマウスを乗せると広げる」（`HoverExpand`、既定オン）で止められる。オフの間は `_hoverTimer` を始めない（始める所はどれも `ExpandsOnHover` で確かめる）。広げている最中にオフにしたら、メニューを開いていてもその場で `Collapse` する（`TrackHover` に任せると、メニューを開いている間は戻らない）。オンに戻したときは、すでにカーソルが乗っていると `MouseEnter` が来ないことがあるので `StartHoverIfOver` で始める。
- オーバーレイはタスクバーの上に重ねて置ける（ユーザーはそこに置いて使う）。位置の補正（`KeepOnScreen`、起動時の `InitialLocation`）は作業領域ではなく画面全体（`Screen.Bounds`）を基準にする。作業領域にすると、タスクバーの上に置いても次の起動や拡大で押し出してしまう（一度そう作って取り消した）。
- タスクバーもオーバーレイも TopMost なので、2 つの上下は最後に前へ出た方で決まる。ブラウザなどを操作するとタスクバーが前に出て、オーバーレイがその下に隠れる（通知領域に格納されたように見える。`Visible` は true のまま）。`TopmostKeeper` が、前面のウィンドウが変わったときと 0.5 秒ごとに重なり順を調べ、重なるタスクバーが上にあれば、オーバーレイをタスクバーのすぐ上へ移す。最前面（`HWND_TOPMOST`）へは移さない。タスクバーから開いたカレンダーや通知の画面まで隠してしまうため。スタートメニューと検索はタスクバーとは別のウィンドウで上に来るので、開いている間はオーバーレイが隠れる（ユーザーが許容した）。戻したことは 1 分に 1 回まで `overlay: タスクバーの下に隠れたので前へ戻した（N 回）` とログに書く。
- 右クリックメニュー（トレイとオーバーレイで共用の `ContextMenuStrip`）は TopMost の別窓で、タスクバーとオーバーレイの間に入ることがある。以前はそのまま `TopmostKeeper` がオーバーレイをタスクバーの上へ移し、メニューを飛び越えて覆っていた（メニューがオーバーレイの下に出て選べない。Issue #20）。今はメニューを開いている間（`OverlayForm.MenuOpen`）は重なり順を変えず、さらに自分とタスクバーの間にオーバーレイに重なる自プロセスの窓（メニュー・ツールチップ・メモ欄の編集メニューなど。`ZWindow.Own`）があるときも上げない。閉じた後の 0.5 秒ごとの確認で上げ直す。
- 最小表示でマウスを乗せて広げたまま右クリックすると、カーソルがメニューへ移った時点で `TrackHover` が縮めていた。メニューだけが広げた窓の位置に残り、オーバーレイと離れた場所に出たように見えた（Issue #20）。今はメニューを開いている間は `TrackHover` が広げも戻しもせず、閉じた後の確認で外れていれば戻す。
- Win+D は `ShowDesktopShortcut` の低レベルキーボードフックで検出し、入力はそのまま Windows に渡す。`DesktopVisibility` が表示中の窓を一時退避し、再度 Win+D またはトレイ操作で復帰する。デスクトップのクリックでは隠さず、表示設定を保存しない。フック登録に失敗した場合はログに残す。
- トレイアイコンの左クリック（1 回）でオーバーレイを出し入れする。ダブルクリックにする案は、ユーザーの判断で取り消した。出し入れしたときは `overlay: 表示` / `overlay: 非表示` をログに書く（オーバーレイが消えたとき、自分で隠したのか、タスクバーの下に隠れたのかを見分けるため）。
- オーバーレイには `WS_EX_NOACTIVATE` を付けていない。付けるとクリックしても前面化できず、Ctrl+ホイールを受け取れない。表示したときにフォーカスを奪わないよう `ShowWithoutActivation` を true にしている。
- 温度のバーは、`TempBarMinC`（既定 30°C）を 0%、`TempBarMaxC`（既定 80°C）を 100% として長さを決める（`TempFraction`）。色は表示中の長さに合わせ、`HeatColor` で青→緑→赤と変わる。文字色の警告（橙・赤）は、これとは別に `TempWarnC` で決まる。
- ETA は「直近の成功した 1 件の時間 × 残り件数」から、実行中の 1 件の経過時間を引いて求める。ワークフローや解像度が 1 件ごとに違うキューでは外れる。実行中の 1 件が推定時間を超えたら、その 1 件の残りは 0 とみなす。ETA の行のバーは、実行中の 1 件の推定進み具合を表す。
- history の outputs には、ワークフロー途中の PreviewImage が出す `type=temp` の画像も入る。プレビューは `output` だけを使い、`output` が無いときだけ `temp` を使う。
- オーバーレイは `Form.Opacity` を使わず、レイヤードウィンドウにしている。行は `OverlayOpacity` の半透明、プレビュー枠は不透明。`OnPaint` は空で、すべて `Render()` が 32bit ARGB のビットマップに描いて `LayeredWindow.Update` で出す。行の塗りは `SourceCopy` で行う（重ね塗りでα値が濃くならないように）。プレビュー枠は `_previewLayer` にキャッシュし、画像・枚数・サイズが変わったとき（`_previewDirty`）だけ描き直す。非表示の間は `Render()` が何もしないので、表示した時（`OnVisibleChanged`）に描く。
- 更新間隔とプレビューの切替間隔（「最終画像で停止」を含む）はトレイメニューから変えられ、すぐに反映されて保存される。settings.json を直接編集した場合も、保存するとすぐに反映される。拡大率は settings.json の `OverlayScale` に保存する。
- 自動起動は、HKCU の Run キーに `"<exe>" --startup` を登録する。`--startup` 付きでも、手動の起動と同じく保存済みの `OverlayVisible` に従ってオーバーレイを出す。以前は `--startup` のときに出さなかったため、「Windows 起動時に開始」にしてもサインイン後にトレイに入るだけで画面に出なかった（Issue #30）。サインイン直後はモニターや解像度がまだ揃っていないことがあり、そのまま `KeepOnScreen` が寄せた位置を保存すると、タスクバーの上に置いていた位置が失われる。そこで `--startup` のときは `OverlayForm.HoldSavedLocation` を `Show` の前に呼び、`StartupHoldDuration`（2 分）の間は寄せた位置を保存しない。画面構成が変わって（`OnDisplayChanged`）保存位置が画面内に入れば、そこへ戻す（判定は `HeldLocationToRestore`。画面全体で見るのでタスクバーの上も画面内）。ドラッグ・表示モードの切り替えなどユーザーが位置を決めたら（`CommitLocation`）保留をやめる。自動起動で立ち上げたかと表示した位置は `overlay: 自動起動で表示…` とログに書く。古い版で登録した引数なしの値は、起動時に `RefreshIfEnabled` が書き直す。exe を移動したら登録し直す（メニューの項目をいったんオフにしてからオンにする）。
- プレビュー画像は、ユーザーがすぐ削除することを前提にしている。縮小してメモリに持つのでファイルはロックしない。削除した画像は、遅くとも次の切り替えのとき（`PreviewIntervalSec` 以内）にスライドから外れる。ComfyUI に接続できないときは `ImageExistsAsync` が null を返し、画像は外さない（再起動しただけでプレビューが空にならないように）。

- タイマーの行のボタンは、`OnMouseDown` でメモ欄のボタン・右端の枠・窓の移動より前に判定する。`ClickCounter` に数えず、ドラッグもしない。+ / - は離したとき（ボタンの上で）1、長押しは 0.5 秒ごとに M±5・S±10 で、繰り返した後の離しでは足さない。キャプチャを失ったら取り消すが、離したことによるキャプチャ解除と区別するため、左ボタンが押されたままのときだけ取り消す。
- 通知の解除のクリックは、ダブルクリック・トリプルクリックに数えない（ボタンの上なら、ボタンも効く）。残り 3 秒のパルスは解除すると同じ回は出し直さないが、0 秒のフラッシュは必ず出る。
- タイマーの行があるときは、`TimerMinWidth` で窓の幅を確保する（時間の文字は「-0:00:00」の 8 文字分を固定で取り、超過や時の桁で幅が変わらないように）。保存している `OverlayWidthChars` は変えない。幅が変わる切り替えは `AnchorResize` が、画面の右半分なら右端をそろえる。右端のドラッグは見えている幅から数え、動かさなければ保存値のまま。
- 最小表示で上へ広げるとき、タイマーの行があると `[時刻, タイマー, 足す行, CPU, MEM]` の順にする（タイマーは時刻の直下を保つ）。そのままだとタイマーの行が上へ逃げるので、タイマーの行に乗せている間は上へは広げない（`WouldMoveTimerRow`）。
- タイマーの計測中の状態は保存しない。保存するのは最後に設定した時間（`TimerSeconds`）だけ。
- 開発中の exe は Avast の CyberCapture が最初の起動で 1〜2 分スキャンする。その間はサンドボックスで動き、ログや設定が書かれない。スキャンが終わってから確かめる。

## 9. 調べ方
- API を直接見る：`curl http://127.0.0.1:8188/prompt`、`curl "http://127.0.0.1:8188/history?max_items=1"`
- GPU の値を突き合わせる：`nvidia-smi --query-gpu=utilization.gpu,memory.used,temperature.gpu --format=csv`
- 設定：`%APPDATA%\ComfyMonitor\settings.json`（トレイメニューから開ける。保存するとすぐに反映される。`monitor.log` に `settings reloaded` と記録される）
- 自動起動：`reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ComfyMonitor`
- タブ切替と通常終了は、WebView2 から確定済みの本文を受け取ってから進む。初期化失敗時は RichTextBox に戻る。ブラウザー側からの通知はセッション識別子と連番で照合する。`monitor.log` の `memo editor` で読み込みや応答の失敗を追う。
- エディタのソースを変更したら、`src/ComfyMonitor/MemoEditor` で `npm ci`、`npm run build` を実行して `editor.html` を更新する。`node --test table.test.js` は表の原文処理を検証する。通常の .NET ビルドと配布には生成済み HTML を使う。
- MD モードの IME を確認するときは、Windows の入力方式で「Google 日本語入力」を選ぶ。太字とタスクの間、リンクのラベル、表セルで `nihongo` を入力し、Space で「日本語」に変換して Enter で確定する。候補が編集中の位置に出ること、変換中の Enter が改行やリスト継続を起こさないこと、確定が 1 回の Undo で戻ることを確認する。
- Google 日本語入力で変換中に Esc を押し、メモが開いたまま候補だけが閉じることを確認する。続けて別の文を変換し、タブ切替・MD 切替・通常終了の直前に確定する。戻ったときの原文と選択位置を確認し、未確定の候補が別タブに入らないことを確かめる。半透明表示と 125% DPI でも候補ウィンドウの位置とクリックを確認する。
- 行が一瞬消える・窓の大きさが変わる：`monitor.log` の `diag rows:`（`UpdateView` で行の並びが変わった）と `diag frame:`（`Render` で行数・`ClientSize`・必要な高さ・位置・広げているかが変わった）を時刻で追う。rows が変われば値の側、frame だけならレイアウトの側、どちらも無ければアプリの外。原因が分かるまでの一時的な記録で、特定したら外す。

## 10. 更新ルール
ファイルやクラスの追加・削除・改名、処理の流れやスレッド規約・永続化の変更、改修レシピの手順、テストの追加をしたら、同じコミットでこの文書も直す。実装と食い違っていたら実装を正しいものとする。
