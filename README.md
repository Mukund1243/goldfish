# Context Layer

A Windows-native "Goldfish-style" AI memory layer. It runs in the tray, quietly
captures the text of whatever window you're working in, and when you press
**Ctrl+Alt+Space** it answers a question using your *current* window plus your
*past* context — then can paste the answer straight back into the app you came from.

Supported demo apps: **Microsoft Edge** and **Notepad** (the two most
accessibility-friendly apps on Windows). Others that expose a good UIA tree
(e.g. VS Code) often work too — a bonus, not a promise.

---

## What it does

1. **Captures** — a foreground-window hook + 15 s re-read timer feed a single
   background worker that extracts on-screen text via UI Automation and stores it,
   content-addressed and de-duplicated, in local SQLite.
2. **Answers** — the hotkey opens an overlay; your question is matched against
   local history (SQLite FTS5 + recency) and sent with the current window's text to
   the Anthropic Messages API.
3. **Inserts** — one click pastes the answer back at your caret in the previous app.

Everything is local except one thing: the exact prompt you send when you press
Enter — and the overlay shows you that verbatim before it leaves.

---

## Architecture

```
 WinEvent hook ─┐                         UI THREAD (WPF)
 15s re-read ───┼─► Channel<CaptureRequest> ─► CaptureWorker ─► SQLite (WAL)
 summon ────────┘   (bounded, DropOldest)     idle? excluded?   snapshots · events
                                              UIA extract        snapshot_fts · assists
 Overlay ──► Retriever (FTS5 + recency) ──► Llm (Anthropic) ──► answer ──► Insert (Ctrl+V)
```

- **One writer.** Every DB write flows through the single `CaptureWorker`, so
  SQLite's single-writer model is never contended (WAL + `busy_timeout` as insurance).
- **Push, not poll.** `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` gives accurate
  attention transitions for free; the delegate is held in a static field (if it were
  a local the GC would collect it and the hook would silently die after ~a minute).
- **UIA over OCR.** Text comes from the accessibility tree (TextPattern → capped
  tree walk → window-title-only), each call behind a 1.5 s timeout so a hung app can
  never freeze the capturer.

### Why only four tables

`snapshots`, `events`, `snapshot_fts`, `assists`. Everything richer — episodes,
entities, facts, rollups — is a **recomputable derivation of `snapshots`**, so
shipping the raw content-addressed layer first is the design, not a shortcut.
`snapshots` is content-addressed (re-seeing identical text is an `UPDATE` that bumps
`sighting_count`, not a new row); `events` is the append-only attention stream;
`assists` records every summon and its outcome — the seam where a learned re-ranker
plugs in later.

---

## Privacy model

- **See what's collected** — the Memory window lists every snapshot live (5 s
  refresh) and shows the DB path.
- **Capture-time exclusions** — hardcoded app / domain / title lists (password
  managers, banking, InPrivate) are checked *before* extraction, so excluded content
  never touches memory or disk. The lists are shown in the Memory window.
- **Pause** — tray toggle, with a toast.
- **Delete all** — wipes all four tables and `VACUUM`s the file, behind a confirm.
- **See what's sent** — every answer has a "Show exact prompt" expander with the
  verbatim outbound prompt. Nothing else leaves the machine.
- **Local only** — everything lives in `%LOCALAPPDATA%\ContextLayer\context.db`.

---

## Setup

Requires the **.NET 8 SDK** on **Windows 10 19041+**.

```powershell
# 1. API key (new shell picks it up)
setx ANTHROPIC_API_KEY "sk-ant-..."

# 2. build & run
dotnet build
dotnet run --project ContextLayer

# 3. tests (pure logic + SQLite)
dotnet test
```

For a clean demo, launch Edge with an accessibility flag so its tree is populated
immediately:

```powershell
start msedge --force-renderer-accessibility
```

---

## Demo script

1. Show the tray icon — "it's been running in the background."
2. Browse 2–3 pages in Edge with named facts. Open **Memory…** — rows appear live,
   sighting counts climb. *(privacy: see what's collected)*
3. Switch to Notepad, start a sentence, press **Ctrl+Alt+Space**.
4. Ask something answerable only from those pages. The answer cites that history.
5. Click **Show exact prompt** — "this is everything that leaves the machine."
6. Click **Insert** — the answer lands at the Notepad caret. *(the wow moment)*
7. Tray → **Pause capture** — toast fires; Memory stops growing while you browse.
8. **Delete all data** — Memory empties, the DB file shrinks.

---

## Roadmap

Episode segmentation → entity/fact extraction → learned re-ranking trained on
`assists` outcomes (the table is already being populated today). Optional captures
noted in the plan: clipboard-on-summon, start-with-Windows, OCR fallback.

---

## Layout

```
ContextLayer/
  App.xaml(.cs)          startup: DB init, tray, hotkey, hook, worker, summon, insert
  Native/                WinEvents, Idle, Focus, Keys  (P/Invoke)
  Capture/               CaptureWorker, UiaExtractor, Exclusions, CaptureRequest
  Storage/               Db (schema+pragmas), SnapshotRepo, AssistRepo, TextNormalizer
  Retrieval/             Retriever (FTS5+recency), Llm (Anthropic + prompt assembly)
  UI/                    OverlayWindow, MemoryWindow  (code-behind only)
ContextLayer.Tests/      normalization/hash, FTS sanitization, exclusions, upsert+trigger
```
