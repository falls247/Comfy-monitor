using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ComfyMonitor;

// WebView はローカルの埋め込み文書だけを読み込み、状態は常にアプリ側が所有する。
internal sealed class MemoEditorHost : IDisposable
{
    internal const string Address = "https://memo.comfymonitor.invalid/editor.html";
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(10);
    private readonly WebView2 _view = new() { Visible = false, DefaultBackgroundColor = Color.FromArgb(24, 24, 28) };
    private TaskCompletionSource<bool>? _ready;
    private TaskCompletionSource<bool>? _flush;
    private string? _request;
    private readonly MemoEditorSession _sessionState = new();
    private string? _session => _sessionState.Id;
    private bool _failed;
    public Control Control => _view;
    public event Action<string, int, int, double, string>? StateChanged;
    public event Action<string>? Command;
    public event Action<string>? Failed;
    public event Action<Point>? ContextMenu;

    public async Task<bool> InitializeAsync()
    {
        if (_failed) return false;
        try
        {
            _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            string dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComfyMonitor", "MemoWebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDirectory).WaitAsync(StartupTimeout);
            await _view.EnsureCoreWebView2Async(environment).WaitAsync(StartupTimeout);
            var core = _view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.ContextMenuRequested += (_, e) =>
            {
                e.Handled = true;
                try { ContextMenu?.Invoke(e.Location); }
                catch (Exception ex) { Fail($"メニューを開けない: {ex.Message}"); }
            };
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.Request.Uri == Address)
                {
                    var stream = typeof(MemoEditorHost).Assembly.GetManifestResourceStream("ComfyMonitor.MemoEditor.editor.html")!;
                    e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                }
                else e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            };
            core.NavigationStarting += (_, e) => { if (e.Uri != Address) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Fail($"WebView2 プロセスが終了した（{e.ProcessFailedKind}）");
                else
                    AppLog.Write($"memo editor process: {e.ProcessFailedKind}");
            };
            core.WebMessageReceived += OnMessage;
            core.Navigate(Address);
            return await _ready.Task.WaitAsync(StartupTimeout);
        }
        catch (TimeoutException) { Fail("エディターの初期化がタイムアウトした"); return false; }
        catch (Exception ex) { Fail(ex.Message); return false; }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != Address) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string? type = root.GetProperty("type").GetString();
            if (type == "ready") { _ready?.TrySetResult(true); return; }
            string? messageSession = root.GetProperty("session").GetString();
            if (!_sessionState.IsCurrent(messageSession)) return;
            if (type is "state" or "flush")
            {
                long seq = root.GetProperty("seq").GetInt64();
                if (!_sessionState.Accept(seq, type == "flush")) return;
                string text = root.GetProperty("text").GetString() ?? "";
                int anchor = Math.Clamp(root.GetProperty("anchor").GetInt32(), 0, text.Length);
                int head = Math.Clamp(root.GetProperty("head").GetInt32(), 0, text.Length);
                double scroll = Math.Max(0, root.GetProperty("scroll").GetDouble());
                string kind = root.GetProperty("kind").GetString() ?? "sync";
                StateChanged?.Invoke(text, anchor, head, scroll, kind);
                if (type == "flush" && root.GetProperty("request").GetString() == _request) _flush?.TrySetResult(true);
            }
            else if (type == "clipboard")
            {
                string request = root.GetProperty("request").GetString() ?? "";
                string content = root.GetProperty("text").GetString() ?? "";
                bool ok = false;
                if (content.Length > 0)
                {
                    try { Clipboard.SetText(content); ok = true; }
                    catch (Exception ex) { AppLog.Write($"memo: クリップボードに書けなかった（{ex.Message}）"); }
                }
                Post(new { type = "clipboard", session = messageSession, request, ok });
            }
            else if (type == "command") Command?.Invoke(root.GetProperty("command").GetString() ?? "");
            else if (type == "link" && Uri.TryCreate(root.GetProperty("url").GetString(), UriKind.Absolute, out var uri)
                     && uri.Scheme is "http" or "https")
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException)
        { AppLog.Write($"memo editor message: {ex.Message}"); }
        catch (Exception ex) { Fail($"メッセージ処理に失敗: {ex.Message}"); }
    }

    public void Load(string text, int anchor, int head, double scroll)
    {
        _sessionState.Reset();
        Post(new { type = "load", session = _session, text, anchor, head, scroll });
    }
    public void Restore(string text, int anchor, int head, double scroll) => Post(new { type = "restore", session = _session, text, anchor, head, scroll });
    public void Resume() => Post(new { type = "resume", session = _session });
    public void FocusEditor() => Post(new { type = "focus", session = _session });
    public void Edit(string command) => Post(new { type = "edit", session = _session, command });
    public void Theme(Color foreground, Color background, Color accent, double fontSize) => Post(new { type = "theme", foreground = ColorTranslator.ToHtml(foreground), background = ColorTranslator.ToHtml(background), accent = ColorTranslator.ToHtml(accent), fontSize });
    public async Task<bool> FlushAsync()
    {
        if (_failed || _session is null) return false;
        _request = Guid.NewGuid().ToString("N");
        _flush = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(new { type = "flush", session = _session, request = _request });
        bool completed = await Task.WhenAny(_flush.Task, Task.Delay(3000)) == _flush.Task && await _flush.Task;
        if (!completed) Fail("エディターの保存応答がタイムアウトした");
        return completed;
    }
    private void Post(object message)
    {
        if (_failed) return;
        try
        {
            if (_view.CoreWebView2 is null) throw new InvalidOperationException("WebView を使用できない");
            _view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
        }
        catch (Exception ex) { Fail($"エディターとの通信に失敗: {ex.Message}"); }
    }
    public void ReportFailure(string reason) => Fail(reason);
    private void Fail(string reason)
    {
        if (_failed) return;
        _failed = true; _ready?.TrySetResult(false); _flush?.TrySetResult(false);
        try { Failed?.Invoke(reason); }
        catch (Exception ex) { AppLog.Write($"memo editor fallback: {ex.Message}"); }
    }
    public void Dispose() => _view.Dispose();
}

internal sealed class MemoEditorSession
{
    public string? Id { get; private set; }
    private long _sequence = -1;
    public void Reset() { Id = Guid.NewGuid().ToString("N"); _sequence = -1; }
    public bool IsCurrent(string? id) => Id is not null && Id == id;
    public bool Accept(long sequence, bool flush)
    {
        if (sequence < _sequence || (!flush && sequence == _sequence)) return false;
        _sequence = sequence;
        return true;
    }
}
