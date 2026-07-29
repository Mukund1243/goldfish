using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ContextLayer.Capture;
using ContextLayer.Native;
using ContextLayer.Retrieval;
using ContextLayer.Storage;
using H.NotifyIcon;
using Microsoft.Toolkit.Uwp.Notifications;
using NHotkey.Wpf;

namespace ContextLayer;

public record AnswerResult(string Answer, string Prompt, long AssistId);

public partial class App : Application
{
    static readonly TimeSpan RereadInterval = TimeSpan.FromSeconds(15);
    const int SettleMs = 150;

    static readonly CaptureWorker _worker = new();
    static UI.OverlayWindow _overlay = null!;
    static UI.MemoryWindow? _memory;
    static TaskbarIcon _tray = null!;
    static MenuItem _pauseItem = null!;
    static readonly DispatcherTimer _reread = new() { Interval = RereadInterval };

    static IntPtr _prevHwnd;
    static IntPtr _currentForeground;

    void App_Startup(object sender, StartupEventArgs e)
    {
        SetupLogging();
        Trace.WriteLine("[app] starting");

        Db.InitSchema();
        _overlay = new UI.OverlayWindow();

        BuildTray();
        RegisterHotkey();

        WinEvents.ForegroundChanged += OnForegroundChanged;
        WinEvents.Install();

        _worker.Start();

        _reread.Tick += (_, _) =>
        {
            if (_currentForeground != IntPtr.Zero)
                _worker.Post(new CaptureRequest(_currentForeground, "reread"));
        };
        _reread.Start();

        // Seed with whatever is currently foreground.
        _currentForeground = Focus.GetForegroundWindow();
        _worker.Post(new CaptureRequest(_currentForeground, "startup"));
    }

    static void SetupLogging()
    {
        try
        {
            var dir = Path.GetDirectoryName(Db.DbPath)!;
            Directory.CreateDirectory(dir);
            var writer = new StreamWriter(Path.Combine(dir, "app.log"), append: true)
            { AutoFlush = true };
            Trace.Listeners.Add(new TextWriterTraceListener(writer));
        }
        catch { /* logging is best-effort */ }
    }

    // ---- capture wiring ----

    static void OnForegroundChanged(IntPtr hwnd)
    {
        _currentForeground = hwnd;
        _worker.Post(new CaptureRequest(hwnd, "foreground"));
    }

    // ---- tray ----

    void BuildTray()
    {
        var menu = new ContextMenu();

        var summon = new MenuItem { Header = "Summon (Ctrl+Alt+Space)" };
        summon.Click += (_, _) => Summon();

        _pauseItem = new MenuItem { Header = "Pause capture", IsCheckable = true };
        _pauseItem.Click += (_, _) => TogglePause();

        var memory = new MenuItem { Header = "Memory…" };
        memory.Click += (_, _) => ShowMemory();

        var delete = new MenuItem { Header = "Delete all data" };
        delete.Click += (_, _) => DeleteAllFromTray();

        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => Shutdown();

        menu.Items.Add(summon);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(memory);
        menu.Items.Add(delete);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);

        _tray = new TaskbarIcon
        {
            ToolTipText = "Context Layer",
            ContextMenu = menu
        };
        try
        {
            _tray.IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Assets/tray.ico"));
        }
        catch (Exception ex) { Trace.WriteLine("[tray] icon load failed: " + ex.Message); }

        _tray.TrayLeftMouseUp += (_, _) => Summon();
        _tray.ForceCreate();
    }

    void RegisterHotkey()
    {
        try
        {
            HotkeyManager.Current.AddOrReplace("Summon", Key.Space,
                ModifierKeys.Control | ModifierKeys.Alt, (_, _) => Summon());
        }
        catch (Exception ex) { Trace.WriteLine("[hotkey] register failed: " + ex.Message); }
    }

    // ---- summon + ask ----

    static void Summon()
    {
        _prevHwnd = Focus.GetForegroundWindow();               // BEFORE overlay steals focus
        _worker.Post(new CaptureRequest(_prevHwnd, "summon")); // fresh current context
        _overlay.ShowCentered();
    }

    public static async Task<AnswerResult> AskAsync(string question)
    {
        var app = _prevHwnd == IntPtr.Zero ? null : Focus.GetExe(_prevHwnd);
        var retrieved = Retriever.Retrieve(question, app);
        var prompt = Llm.BuildPrompt(retrieved, question);

        var answer = await Llm.AskAsync(prompt);

        var idsJson = JsonSerializer.Serialize(Llm.InjectedIds(retrieved));
        var assistId = AssistRepo.Insert(question, app, idsJson, answer,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        Trace.WriteLine($"[assist] id={assistId} app={app} q=\"{question}\"");
        return new AnswerResult(answer, prompt, assistId);
    }

    public static void CopyAnswer(string text, long assistId)
    {
        if (TrySetClipboard(text))
        {
            AssistRepo.SetOutcome(assistId, "copied");
            Trace.WriteLine($"[assist] id={assistId} outcome=copied");
        }
    }

    public static void InsertAnswer(string text, long assistId)
    {
        var saved = TryGetClipboard();
        if (!TrySetClipboard(text))
        {
            Trace.WriteLine($"[assist] id={assistId} insert aborted: clipboard locked");
            return;
        }

        _overlay.Hide();                       // give focus a path back
        Focus.SetForegroundWindow(_prevHwnd);  // allowed: we hold foreground
        Thread.Sleep(SettleMs);
        Keys.SendCtrlV();

        if (saved != null)
        {
            Thread.Sleep(SettleMs);
            TrySetClipboard(saved);
        }

        AssistRepo.SetOutcome(assistId, "inserted");
        Trace.WriteLine($"[assist] id={assistId} outcome=inserted");
    }

    static bool TrySetClipboard(string text)
    {
        for (var i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch { Thread.Sleep(100); }
        }
        return false;
    }

    static string? TryGetClipboard()
    {
        for (var i = 0; i < 3; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch { Thread.Sleep(100); }
        }
        return null;
    }

    // ---- privacy / tray actions ----

    void TogglePause()
    {
        _worker.Paused = _pauseItem.IsChecked;
        var msg = _worker.Paused ? "Capture paused" : "Capture resumed";
        Trace.WriteLine("[app] " + msg);
        Toast(msg);
    }

    void ShowMemory()
    {
        if (_memory == null || !_memory.IsLoaded)
        {
            _memory = new UI.MemoryWindow();
            _memory.Closed += (_, _) => _memory = null;
            _memory.Show();
        }
        else _memory.Activate();
    }

    void DeleteAllFromTray()
    {
        var ok = MessageBox.Show(
            "Permanently delete all captured data? This cannot be undone.",
            "Delete all data", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.Yes) return;
        using (var conn = Db.Open()) SnapshotRepo.DeleteAll(conn);
        NotifyDeleted();
    }

    public static void NotifyDeleted()
    {
        Trace.WriteLine("[app] all data deleted");
        Toast("All captured data deleted");
    }

    static void Toast(string text)
    {
        try { new ToastContentBuilder().AddText(text).Show(); }
        catch (Exception ex) { Trace.WriteLine("[toast] failed: " + ex.Message); }
    }

    void App_Exit(object sender, ExitEventArgs e)
    {
        Trace.WriteLine("[app] exiting");
        try { _worker.Stop(); } catch { }
        try { WinEvents.Uninstall(); } catch { }
        try { _tray?.Dispose(); } catch { }
        Trace.Flush();
    }
}
