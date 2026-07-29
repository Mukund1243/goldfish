# Context Layer — One-Day Build Plan (C# / .NET 8 + WPF)

A Windows-native "Goldfish-style" AI memory layer: captures working context in the
background, is summoned by a global hotkey, answers using current + past context,
and can insert the answer back into whatever app you were using.

**Officially supported apps for the demo: Microsoft Edge + Notepad.**
The challenge explicitly allows limiting to 1–2 app types. Edge (Chromium, excellent
accessibility tree) and Notepad (trivial tree) are the two most UIA-friendly apps on
Windows — picking them removes the single biggest risk in the build. Anything else
that happens to work (VS Code usually does) is a bonus, not a promise.

---

## 1. Requirements → components map

| Required feature | Component in this plan |
|---|---|
| Runs in background | Tray app, no taskbar window (§7.6) |
| Summon via global shortcut | `NHotkey.Wpf`, Ctrl+Alt+Space (§7.7) |
| Retrieve active app / selected text | Win32 foreground hook + FlaUI UIA (§7.2–7.4) |
| Captured context is saved | SQLite `snapshots` + `events` (§6) |
| Search historical context | FTS5 query + recency blend (§7.9) |
| AI response from current + past info | Prompt = current snapshot + top-k history (§7.10) |
| Copy / insert into current input field | Clipboard + refocus + Ctrl+V via SendInput (§7.11) |
| Privacy: see what's collected | Live "Memory" list window (§7.12) |
| Privacy: pause/stop capture | Tray toggle + toast (§7.12) |
| Privacy: delete saved data | Delete-all button (DELETE + VACUUM) (§7.12) |
| Privacy: see what's sent externally | "Show exact prompt" expander on every answer (§7.12) |
| Privacy: store locally | Everything in `%LOCALAPPDATA%\ContextLayer\context.db` |

Context-retrieval methods implemented (the spec says "a few is sufficient"):
**active application, window title, browser URL, focused-element text, selected text,
clipboard-on-summon**. Screenshot + OCR are the documented fallback (§9), optional.

---

## 2. Technology decisions (exact)

| Concern | Choice | Why |
|---|---|---|
| Language/runtime | C# / .NET 8, TFM `net8.0-windows10.0.19041.0` | UIA is COM; C# consumes it natively. The 10.0.19041 TFM also unlocks toast notifications and (optional) Windows OCR without extra interop. |
| UI framework | WPF, **code-behind only** | No MVVM, no bindings. One borderless window + two small utility windows. MVVM ceremony is where one-day builds die. |
| Foreground detection | `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` P/Invoke | Push, not poll. Accurate transition timestamps for free. |
| Idle detection | `GetLastInputInfo` P/Invoke | 10 lines. Prevents fake 3-hour sessions. |
| Text extraction | **FlaUI.UIA3** (NuGet) | Wraps UIA3 COM so you never write COM interop by hand. |
| Global hotkey | **NHotkey.Wpf** (NuGet) | `RegisterHotKey` wrapped in one call. |
| Tray icon | **H.NotifyIcon.Wpf** (NuGet) | Modern, maintained, pure-WPF tray with context menu. |
| Notifications | **Microsoft.Toolkit.Uwp.Notifications** (NuGet) | `ToastContentBuilder` works for unpackaged desktop apps on the 19041 TFM. |
| Database | **Microsoft.Data.Sqlite** + **Dapper** (NuGet) | The bundled SQLitePCLRaw `e_sqlite3` includes FTS5 — no custom build needed. Dapper keeps data access to one-liners. |
| Background pipeline | `System.Threading.Channels` | Single-producer/single-consumer queue: hook thread posts, one worker does UIA + DB. Serializes SQLite writes and keeps UIA off the UI thread. |
| LLM | Raw `HttpClient` → Anthropic Messages API (`claude-sonnet-4-6`) | No SDK needed for one endpoint. Provider-agnostic: it's one method, swap freely. Docs: https://docs.claude.com/en/api/overview |
| Sending keys | `SendInput` P/Invoke | For Ctrl+V on insert-back. |

**Explicitly not used:** Electron/Tauri (FFI to COM eats a day), WinUI 3 (young ecosystem,
worse 2am-Stack-Overflow coverage), EF Core (overkill), MVVM (ceremony), vectors/embeddings
(FTS5 + recency is enough for a demo).

---

## 3. Architecture & data flow

```
                       ┌────────────────────────────────────────────┐
                       │                UI THREAD (WPF)             │
                       │  Tray icon · Hotkey · Overlay · Memory win │
                       └──────┬─────────────────────────▲───────────┘
   WinEvent hook              │ summon                  │ results
   (foreground change)        ▼                         │
        │            ┌─────────────────┐      ┌─────────┴─────────┐
        ├───────────►│ Channel<Capture │      │  Retriever        │
   15s re-read timer │ Request> queue  │      │  FTS5 + recency   │
        │            └────────┬────────┘      └─────────▲─────────┘
        │                     ▼                         │
        │            ┌─────────────────┐      ┌─────────┴─────────┐
        │            │ CaptureWorker   │      │   SQLite (WAL)    │
        │            │ idle? excluded? │─────►│ snapshots events  │
        │            │ UIA extract     │upsert│ snapshot_fts      │
        │            │ hash → dedup    │      │ assists           │
        │            └─────────────────┘      └─────────▲─────────┘
        │                                               │
        └── prevHwnd saved on summon ──► InsertBack ────┘
                                         (clipboard + Ctrl+V)      LLM ──► api.anthropic.com
```

Flow on summon: hotkey → save `GetForegroundWindow()` as `prevHwnd` → force one
immediate capture of that window → show overlay → user types question → FTS5 top-k
+ current snapshot → one LLM call → render answer → **Copy** or **Insert** (refocus
`prevHwnd`, paste) → log the whole exchange to `assists`.

---

## 4. Project structure

Single project. Folders, not layers.

```
ContextLayer/
  App.xaml / App.xaml.cs          # startup: DB init, tray, hotkey, hook, worker
  Native/
    WinEvents.cs                  # SetWinEventHook + delegate (static ref!)
    Idle.cs                       # GetLastInputInfo
    Focus.cs                      # GetForegroundWindow, SetForegroundWindow,
                                  # GetWindowThreadProcessId, QueryFullProcessImageName
    Keys.cs                       # SendInput Ctrl+V
  Capture/
    CaptureRequest.cs             # record(IntPtr hwnd, string reason)
    CaptureWorker.cs              # channel consumer: gate → extract → upsert
    UiaExtractor.cs               # FlaUI walk, TextPattern, selection, URL
    Exclusions.cs                 # hardcoded privacy list
  Storage/
    Db.cs                         # connection, schema DDL, PRAGMAs
    SnapshotRepo.cs               # upsert, search, delete-all
    AssistRepo.cs                 # log assists
  Retrieval/
    Retriever.cs                  # FTS query + recency blend
    Llm.cs                        # Anthropic call, prompt assembly
  UI/
    OverlayWindow.xaml(.cs)       # borderless summon window
    MemoryWindow.xaml(.cs)        # "what's being collected" list + delete all
  Assets/tray.ico
```

---

## 5. Setup commands (first 10 minutes)

```powershell
dotnet new wpf -n ContextLayer && cd ContextLayer

dotnet add package FlaUI.UIA3
dotnet add package Microsoft.Data.Sqlite
dotnet add package Dapper
dotnet add package H.NotifyIcon.Wpf
dotnet add package NHotkey.Wpf
dotnet add package Microsoft.Toolkit.Uwp.Notifications
```

Edit `ContextLayer.csproj`:

```xml
<PropertyGroup>
  <OutputType>WinExe</OutputType>
  <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
  <UseWPF>true</UseWPF>
  <Nullable>enable</Nullable>
</PropertyGroup>
```

API key: read from `Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")`. Never
hardcode; the repo will be reviewed.

---

## 6. Database schema (the whole thing)

Four tables. Everything fancier (episodes, entities, facts, chronicles) is derivable
from `snapshots` later — say exactly that in the README; it reads as design intent.

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous  = NORMAL;
PRAGMA busy_timeout = 5000;

-- Content-addressed. Re-seeing identical text = UPDATE, not INSERT.
CREATE TABLE IF NOT EXISTS snapshots (
    id             INTEGER PRIMARY KEY,
    content_hash   TEXT NOT NULL UNIQUE,        -- SHA-256 of normalized content
    content        TEXT,
    app            TEXT NOT NULL,               -- exe name, e.g. msedge.exe
    window_title   TEXT,
    url            TEXT,                        -- browsers only
    captured_at    INTEGER NOT NULL,            -- unix seconds, first sighting
    last_seen_at   INTEGER NOT NULL,
    sighting_count INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS idx_snap_seen ON snapshots(last_seen_at DESC);

-- Attention stream: which window was foreground, when, for how long.
CREATE TABLE IF NOT EXISTS events (
    id          INTEGER PRIMARY KEY,
    snapshot_id INTEGER NOT NULL REFERENCES snapshots(id),
    started_at  INTEGER NOT NULL,
    ended_at    INTEGER
);

-- External-content FTS over snapshots. Insert-only trigger is enough for a
-- prototype that never edits or deletes individual rows (delete-all nukes both).
CREATE VIRTUAL TABLE IF NOT EXISTS snapshot_fts USING fts5(
    content, window_title,
    content='snapshots', content_rowid='id',
    tokenize='porter unicode61'
);
CREATE TRIGGER IF NOT EXISTS snap_ai AFTER INSERT ON snapshots BEGIN
  INSERT INTO snapshot_fts(rowid, content, window_title)
  VALUES (new.id, new.content, new.window_title);
END;

-- The improvement loop. Written on day one, read by nobody — it is the
-- "how retrieval gets better" story in the README.
CREATE TABLE IF NOT EXISTS assists (
    id           INTEGER PRIMARY KEY,
    ts           INTEGER NOT NULL,
    query        TEXT,
    trigger_app  TEXT,
    injected_ids TEXT,                          -- JSON array of snapshot ids
    answer       TEXT,
    outcome      TEXT                           -- 'copied' | 'inserted' | 'dismissed'
);
```

The dedup upsert (SnapshotRepo):

```sql
INSERT INTO snapshots(content_hash, content, app, window_title, url, captured_at, last_seen_at)
VALUES (@Hash, @Content, @App, @Title, @Url, @Now, @Now)
ON CONFLICT(content_hash) DO UPDATE SET
    sighting_count = sighting_count + 1,
    last_seen_at   = excluded.last_seen_at
RETURNING id;
```

DB location: `%LOCALAPPDATA%\ContextLayer\context.db`. All writes flow through the
single CaptureWorker, so SQLite's single-writer model is never contended.

---

## 7. Component implementation (in build order)

### 7.1 The UIA spike — FIRST 45 MINUTES, GO/NO-GO GATE

Before the real app exists, a throwaway console app:

```csharp
using FlaUI.UIA3;

using var automation = new UIA3Automation();
while (true)
{
    Console.ReadLine(); // focus a target app, then press Enter here
    var el = automation.FocusedElement();
    Console.WriteLine($"App: {el?.Properties.ProcessId}, " +
                      $"Name: {el?.Name}, Type: {el?.ControlType}");
    // walk up to a Document/Pane, try TextPattern, print first 500 chars
}
```

Run it against Edge, Notepad, VS Code, Word, Slack. **Whatever returns real text is
your demo set; whatever returns nothing is out.** If an app is empty, that is a
property of the app's accessibility tree, not of C# — Python/Rust/anything hits the
same COM API and gets the same nothing. The fix is choosing different apps, never
switching stacks.

### 7.2 Foreground hook (`Native/WinEvents.cs`)

```csharp
public static class WinEvents
{
    delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod,
        WinEventDelegate proc, uint pid, uint tid, uint flags);

    const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    const uint WINEVENT_OUTOFCONTEXT   = 0x0000;

    // CRITICAL: static field. If the delegate is a local, the GC collects it
    // and the hook silently stops firing after ~a minute. This is the classic
    // bug of this API.
    static WinEventDelegate? _proc;
    public static event Action<IntPtr>? ForegroundChanged;

    public static void Install()
    {
        _proc = (_, _, hwnd, _, _, _, _) => ForegroundChanged?.Invoke(hwnd);
        SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                        IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }
}
```

Call `Install()` from `App.OnStartup` — the WPF main thread already pumps messages,
which out-of-context hooks require. **The callback must do nothing but post to the
channel.** No UIA, no DB, no allocation-heavy work inside it.

Alongside it, a `DispatcherTimer` (15 s): if the foreground window hasn't changed,
post a re-read request for it anyway — that's how a 40-minute writing session gets
captured as its content evolves. Dedup makes the aggressive cadence free.

### 7.3 Idle gate (`Native/Idle.cs`)

```csharp
[StructLayout(LayoutKind.Sequential)]
struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

[DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

public static TimeSpan SinceLastInput()
{
    var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
    GetLastInputInfo(ref lii);
    return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - lii.dwTime));
}
```

Worker rule: `if (Idle.SinceLastInput() > TimeSpan.FromMinutes(2)) skip;`

### 7.4 UIA extraction (`Capture/UiaExtractor.cs`) — the hard 25%

Run on the worker thread, **always wrapped in a timeout** — UIA is cross-process COM
and can block forever against a hung app:

```csharp
public static async Task<Extracted?> ExtractAsync(IntPtr hwnd, int timeoutMs = 1500)
{
    var work = Task.Run(() => Extract(hwnd));
    return await Task.WhenAny(work, Task.Delay(timeoutMs)) == work ? work.Result : null;
}
```

Inside `Extract`, a fallback chain — try each, keep the first that yields text:

1. **TextPattern** on the focused element or nearest Document ancestor →
   `pattern.DocumentRange.GetText(20000)`. Best case: editors, Notepad, Word.
2. **Tree walk**: descendants of the window (depth-capped ~4, count-capped ~300),
   concatenating `Name` for Text/ListItem/Button elements and `Value` for Edits.
   Covers most web pages and dialogs.
3. **Window title only.** Still worth storing — titles are dense signal
   ("draft-proposal-v3.docx - Word").

Also grab:

- **Selected text**: `TextPattern.GetSelection()` → first range → `GetText()`.
- **Browser URL** (Edge): find descendant Edit named "Address and search bar" and
  read its Value. Do this only when `app == "msedge.exe"`.
- **Chrome/Edge quirk**: Chromium renders its a11y tree lazily, on first demand
  from a UIA client. First query after browser launch can be empty — retry once
  after 300 ms. For the demo, launching the browser with
  `--force-renderer-accessibility` removes the issue entirely.

Normalize before hashing: collapse whitespace runs, trim. Then
`SHA256.HashData(Encoding.UTF8.GetBytes(normalized))` → hex string.

### 7.5 CaptureWorker (`Capture/CaptureWorker.cs`)

One `Channel<CaptureRequest>` (bounded, capacity ~32, `DropOldest`). Single consumer:

```
gate:    paused? → skip        idle > 2 min? → skip
         exe/domain/title in Exclusions? → skip (never touches disk)
extract: UiaExtractor.ExtractAsync(hwnd)
persist: hash → upsert snapshot → close previous event, open new one
```

`Exclusions.cs`, hardcoded and shown in the Memory window:

```csharp
static readonly string[] Apps    = { "keepass", "1password", "bitwarden" };
static readonly string[] Domains = { "bank", "netbanking", "paypal" };
static readonly string[] Titles  = { "inprivate", "incognito", "password" };
```

The check runs **before extraction** — excluded content never exists in memory
longer than the check itself, and never reaches disk.

### 7.6 Tray icon (`App.xaml.cs` + H.NotifyIcon)

Context menu: **Summon (Ctrl+Alt+Space) · Pause capture ✓ · Memory… · Delete all
data · Exit**. No taskbar window: main window is never shown; the app lives in the
tray. `ShutdownMode="OnExplicitShutdown"` in App.xaml so closing the overlay doesn't
kill the process.

### 7.7 Global hotkey

```csharp
HotkeyManager.Current.AddOrReplace("Summon",
    Key.Space, ModifierKeys.Control | ModifierKeys.Alt, (_, _) => Summon());
```

`Summon()` — order matters:

```csharp
_prevHwnd = Focus.GetForegroundWindow();     // BEFORE overlay steals focus
_queue.Post(new CaptureRequest(_prevHwnd, "summon"));  // fresh current context
_overlay.ShowCentered();
```

### 7.8 Overlay window (`UI/OverlayWindow`)

```xml
<Window WindowStyle="None" AllowsTransparency="True" Background="#F01E1E1E"
        Topmost="True" ShowInTaskbar="False" Width="560" SizeToContent="Height">
```

TextBox on top, results panel below, three buttons per answer: **Copy · Insert ·
Show exact prompt**. `Esc` and `Deactivated` both hide it. All logic in code-behind.

### 7.9 Retrieval (`Retrieval/Retriever.cs`)

Sanitize the user's query for FTS5 (raw `C#` or `don't` are syntax errors): split on
whitespace, wrap each term in double quotes, AND-join.

```sql
SELECT s.id, s.app, s.window_title, s.url, s.content, s.last_seen_at,
       bm25(snapshot_fts) AS score
FROM snapshot_fts
JOIN snapshots s ON s.id = snapshot_fts.rowid
WHERE snapshot_fts MATCH @q
ORDER BY bm25(snapshot_fts) + ((unixepoch() - s.last_seen_at) / 86400.0) * 0.5
LIMIT 6;
```

(bm25 in SQLite: lower = better, so adding a days-old penalty blends recency in the
same direction.) Also always include the freshest snapshot of `_prevHwnd`'s window
as "current context", separate from search results.

### 7.10 LLM call (`Retrieval/Llm.cs`)

```csharp
var body = new {
    model = "claude-sonnet-4-6",
    max_tokens = 1024,
    system = "You are a context-aware Windows assistant. Answer using the " +
             "CURRENT CONTEXT and HISTORY blocks. Be concise. If the context " +
             "doesn't contain the answer, say so.",
    messages = new[] { new { role = "user", content = prompt } }
};
var req = new HttpRequestMessage(HttpMethod.Post,
    "https://api.anthropic.com/v1/messages");
req.Headers.Add("x-api-key", apiKey);
req.Headers.Add("anthropic-version", "2023-06-01");
req.Content = JsonContent.Create(body);
```

Prompt assembly (this exact string is what "Show exact prompt" displays — that IS
the see-what's-sent-externally feature):

```
## CURRENT CONTEXT
[msedge.com — "Hailo-8 datasheet — Edge AI" — https://…]
<current window text, clipped to ~3000 chars>

## HISTORY (top matches from local memory)
[1] notepad.exe — "notes.txt" — seen 14:32, 6×
<content clipped to ~1200 chars>
[2] …

## QUESTION
<user's question>
```

Clip per-snapshot, cap total ~12k chars. Parse response: concatenate
`content[].text` where `type == "text"`.

### 7.11 Insert-back (`Native/Keys.cs` + overlay)

```csharp
void Insert(string text)
{
    var saved = Clipboard.ContainsText() ? Clipboard.GetText() : null;
    Clipboard.SetText(text);
    Hide();                                   // give focus a path back
    Focus.SetForegroundWindow(_prevHwnd);     // allowed: we ARE the foreground app
    Thread.Sleep(150);                        // let focus settle
    Keys.SendCtrlV();                         // 4 SendInput events: Ctrl↓ V↓ V↑ Ctrl↑
    if (saved != null) { Thread.Sleep(150); Clipboard.SetText(saved); }
    AssistRepo.SetOutcome(_assistId, "inserted");
}
```

Clipboard-paste over UIA `ValuePattern.SetValue` deliberately: SetValue fails on
plenty of controls (rich editors, Electron), paste works essentially everywhere the
caret blinks. Wrap `Clipboard.*` in a 3-try retry loop — the clipboard is a shared
resource and transiently locked surprisingly often.

### 7.12 Privacy features (~1 hour total, all graded)

- **See what's collected — MemoryWindow**: ListView over
  `SELECT app, window_title, length(content), sighting_count, last_seen_at FROM
  snapshots ORDER BY last_seen_at DESC LIMIT 200`, refreshed on a 5 s timer.
  Watching rows appear live is also your best debugging tool.
- **Pause**: bool on CaptureWorker via tray toggle. Toast on change:
  `new ToastContentBuilder().AddText("Capture paused").Show();`
- **Delete**: `DELETE FROM snapshots; DELETE FROM events; DELETE FROM snapshot_fts;
  DELETE FROM assists; VACUUM;` behind a confirmation dialog.
- **What's sent externally**: the "Show exact prompt" expander (§7.10). One
  sentence in the window: "Nothing leaves this machine except this prompt, when
  you press Ask."
- **Local storage**: the default. State the DB path in the Memory window footer.

### 7.13 Logging

`Trace.WriteLine` + a `TextWriterTraceListener` to
`%LOCALAPPDATA%\ContextLayer\app.log`. Log every capture decision (skipped-idle,
skipped-excluded, deduped, inserted) — when extraction misbehaves during the demo
prep you'll diagnose from the log in seconds. Skip Serilog; not worth the minutes.

---

## 8. Essential vs optional

**Essential (the graded workflow):** background tray app · hotkey summon · capture
(app, title, focused text, URL) · dedup persistence · FTS search · LLM answer from
current+history · Copy · **Insert** · all five privacy items.

**Optional, in order of value-per-minute if time remains:**
1. Selected-text capture on summon (§7.4) — explicitly listed in the spec, ~30 min.
2. Clipboard-on-summon as an extra context signal — 10 min.
3. `assists` outcome buttons wiring (copied/inserted/dismissed) — 15 min.
4. Start-with-Windows registry toggle — 15 min.
5. OCR fallback (`Windows.Media.Ocr` + `Graphics.CopyFromScreen`) — ~1 h, cut it
   unless everything else is done and rehearsed.

**Cut list (already cut):** episodes, entities/facts, chronicles, embeddings,
settings UI, MVVM, installer, auto-update.

---

## 9. Failure cases & fallbacks

| Failure | Cause | Handling |
|---|---|---|
| Hook fires for ~1 min then goes silent | Delegate GC'd | Static field for the delegate (§7.2). Know this one cold. |
| App freezes when target app hangs | UIA is sync cross-process COM | All UIA behind `Task` + 1.5 s timeout; never on UI thread; skip on timeout (§7.4) |
| Edge/Chrome text empty | Lazy a11y tree | Retry once after 300 ms; demo browsers launched with `--force-renderer-accessibility` |
| App yields no text at all | Poor accessibility tree | Fallback chain ends at title-only; app not in supported set — spec allows 1–2 apps |
| FTS5 syntax error on query | `#`, `'`, `-` in user text | Quote-wrap every term (§7.9) |
| `SetForegroundWindow` refused | Foreground-lock rules | We hold foreground when calling, so allowed; belt-and-braces: `Hide()` before the call |
| Paste lands nowhere | Focus not settled | 150 ms sleep after refocus; demo fallback is the Copy button |
| Clipboard throws `COMException` | Transiently locked by another app | 3-try retry with 100 ms gaps; restore user's clipboard after |
| Toast doesn't appear | Wrong TFM | Must be `net8.0-windows10.0.19041.0`, not plain `net8.0-windows` |
| `database is locked` | Second writer | Impossible by design: all writes through the single worker; WAL + busy_timeout as insurance |
| Duplicate app instances double-capture | Two processes, one DB | Optional named-`Mutex` single-instance guard in `OnStartup` (5 min) |

---

## 10. Timed schedule (~11 hours)

| Time | Block | Done means |
|---|---|---|
| 0:00–0:45 | **UIA spike** (§7.1) | Know which apps yield text; demo set chosen |
| 0:45–1:15 | Project + NuGets + csproj + DB schema | App runs; `context.db` created with all tables |
| 1:15–3:15 | Capture: hook, timer, idle, exclusions, extractor, worker, upsert | ✅ **CP1**: browse Edge 2 min → rows in DB, revisits bump `sighting_count`, idle stops writes |
| 3:15–4:00 | Tray + hotkey + toasts | ✅ **CP2**: no taskbar window; hotkey fires from inside any app; pause toast shows |
| 4:00–5:30 | Overlay window | ✅ **CP3**: summon over Notepad, type, Esc hides, focus returns |
| 5:30–7:30 | Retrieval + LLM + answer rendering | ✅ **CP4**: ask about a page read 10 min ago → answer cites it |
| 7:30–8:15 | Insert-back + Copy + assist logging | ✅ **CP5**: answer lands in Notepad at the caret; clipboard restored |
| 8:15–9:15 | Privacy: Memory window, delete-all, prompt expander | ✅ **CP6**: all five privacy bullets demonstrable |
| 9:15–10:15 | README + architecture sketch + roadmap section | Repo presentable |
| 10:15–11:00 | **Full demo rehearsal, twice** | Script below runs clean end-to-end |

The checkpoints are commit points. If a block overruns badly, cut from §8's optional
list — never from privacy, never from insert-back (both are explicitly graded).

---

## 11. Demo script & checklist

**Prep:** delete DB for a clean start · `ANTHROPIC_API_KEY` set · Edge launched with
`--force-renderer-accessibility` · Notepad open · notifications not in
focus-assist/do-not-disturb · log file open in a side window.

1. Show the tray icon — "it's been running in the background."
2. Browse 2–3 real pages in Edge (something with named facts). Open MemoryWindow —
   rows appearing live, sighting counts climbing. *Privacy bullet 1.*
3. Switch to Notepad, start a sentence, hit **Ctrl+Alt+Space**.
4. Ask a question answerable only from the pages read in step 2. Answer appears,
   citing that history. *Core workflow.*
5. Click **Show exact prompt** — "this is everything that leaves the machine."
   *Privacy bullet 4.*
6. Click **Insert** — the answer lands in Notepad at the caret. *The wow moment; rehearse this one twice.*
7. Tray → **Pause** — toast fires; MemoryWindow stops growing while you browse.
   *Privacy bullet 2.*
8. Click **Delete all data** — MemoryWindow empties. *Privacy bullet 3.*
9. Close with the README architecture sketch: content-addressed dedup, the
   append-only attention stream, and the `assists` table as the seam where a learned
   ranker plugs in — "everything derived is recomputable from raw."

---

## 12. README skeleton (write it, it's graded implicitly)

- What it does (3 lines) + GIF if time allows
- Architecture diagram (§3) + the four-table schema and *why only four*: every
  richer layer (episodes, entities, rollups) is a recomputable derivation of
  `snapshots`, so shipping the raw layer first is the design, not a shortcut
- Windows-native choices: WinEvent hook over polling, UIA over OCR, tray + toasts +
  global hotkey, single-writer SQLite in WAL mode
- Privacy model: capture-time exclusions, pause, delete, exact-prompt transparency,
  local-only storage
- Roadmap: episode segmentation → entity/fact extraction → learned re-ranking
  trained on `assists` outcomes (the table already being populated today)
```
