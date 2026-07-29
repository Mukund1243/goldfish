using System.Diagnostics;
using System.Threading.Channels;
using ContextLayer.Native;
using ContextLayer.Storage;
using Microsoft.Data.Sqlite;

namespace ContextLayer.Capture;

/// <summary>The single consumer of the capture channel. Every DB write flows through
/// here, so SQLite's single-writer model is never contended. Runs on a dedicated
/// background thread that owns the UIA automation and the writer connection.</summary>
public sealed class CaptureWorker
{
    static readonly TimeSpan IdleCutoff = TimeSpan.FromMinutes(2);

    readonly Channel<CaptureRequest> _channel = Channel.CreateBounded<CaptureRequest>(
        new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest });

    Thread? _thread;
    long? _openEventId;
    long _openSnapshotId = -1;

    public volatile bool Paused;

    public void Post(CaptureRequest req) => _channel.Writer.TryWrite(req);

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "CaptureWorker" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Stop()
    {
        _channel.Writer.TryComplete();
    }

    void Run()
    {
        using var extractor = new UiaExtractor();
        using var conn = Db.Open();
        var reader = _channel.Reader;

        while (true)
        {
            CaptureRequest req;
            try { req = reader.ReadAsync().AsTask().GetAwaiter().GetResult(); }
            catch (ChannelClosedException) { break; }

            try { Process(req, extractor, conn); }
            catch (Exception ex) { Trace.WriteLine($"[worker] {req.Reason} error: {ex.Message}"); }
        }
    }

    void Process(CaptureRequest req, UiaExtractor extractor, SqliteConnection conn)
    {
        if (Paused) { Trace.WriteLine($"[capture] skipped-paused ({req.Reason})"); return; }
        if (Idle.SinceLastInput() > IdleCutoff)
        {
            Trace.WriteLine($"[capture] skipped-idle ({req.Reason})");
            return;
        }

        var info = Focus.Describe(req.Hwnd);
        if (Exclusions.IsExcluded(info.App, info.Title))
        {
            Trace.WriteLine($"[capture] skipped-excluded {info.App} \"{info.Title}\"");
            return;
        }

        var extracted = extractor.ExtractAsync(req.Hwnd, info.App).GetAwaiter().GetResult();
        if (extracted == null && string.IsNullOrWhiteSpace(info.Title))
        {
            Trace.WriteLine($"[capture] skipped-timeout {info.App}");
            return;
        }

        var url = extracted?.Url;
        if (Exclusions.IsExcluded(info.App, info.Title, url))
        {
            Trace.WriteLine($"[capture] skipped-excluded (url) {info.App}");
            return;
        }

        var content = TextNormalizer.Normalize(extracted?.Content);
        // Title-only snapshots still carry signal; dedup them per app+title.
        var hashBasis = content.Length > 0 ? content : $"{info.App}|{info.Title}";
        var hash = TextNormalizer.Hash(hashBasis);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var id = SnapshotRepo.Upsert(conn, hash, content, info.App, info.Title, url, now);

        if (id != _openSnapshotId)
        {
            _openEventId = SnapshotRepo.RollEvent(conn, _openEventId, id, now);
            _openSnapshotId = id;
        }

        var mode = content.Length > 0 ? "captured" : "captured-title-only";
        Trace.WriteLine($"[capture] {mode} id={id} {info.App} \"{info.Title}\" ({req.Reason})");
    }
}
