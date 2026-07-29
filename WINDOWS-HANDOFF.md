# Windows Handoff Prompt

Paste everything in the box below into Claude Code on the Windows machine. It is
self-contained: it clones the repo, picks up the branch, gets the build green, runs
the tests, and walks the checkpoints with you.

---

You are finishing a Windows desktop prototype that was authored on macOS and has
**never been compiled or run** — so your job is to make it actually build, pass its
tests, and work end-to-end on this Windows machine, fixing whatever the macOS author
couldn't catch without a compiler.

## 0. Get the code

```powershell
git clone https://github.com/Mukund1243/goldfish.git
cd goldfish
git checkout build/context-layer
```

`PLAN.md` in the repo root is the full specification — **read it end to end before
changing anything.** `README.md` describes the intended behavior. Where this prompt
and PLAN.md overlap, PLAN.md wins on technical detail; this prompt wins on process.

## 1. Orientation (record, don't commit)

1. `git log --oneline -10` — confirm the branch history (cp0…cp6 commits).
2. `dotnet --list-sdks` — need a **.NET 8** SDK. If absent, tell the user to run
   `winget install Microsoft.DotNet.SDK.8` and stop until it's present.
3. Confirm Windows 10 19041+ (`winver`).
4. `[bool]$env:ANTHROPIC_API_KEY` — if false, the app builds and tests pass, but the
   live LLM answer (CP4) can't be verified. Tell the user to
   `setx ANTHROPIC_API_KEY "sk-ant-..."` and reopen the shell. Never print the value.

## 2. What already exists (all 21 components are written)

The full tree is in place per PLAN.md §4: `Native/` (P/Invoke hook, idle, focus,
keys), `Capture/` (channel worker, FlaUI UIA extractor, exclusions), `Storage/`
(schema + repos + hashing), `Retrieval/` (FTS5 retriever, Anthropic LLM), `UI/`
(overlay + memory windows), `App.xaml.cs` (tray, hotkey, summon, insert-back),
`ContextLayer.Tests/` (15 xunit tests). **Nothing has been compiled.** Assume real
API mismatches exist and fix them with minimal diffs — do not re-architect.

### Highest-risk spots the author flagged (check these first when build fails)

1. **H.NotifyIcon.Wpf** — `TaskbarIcon.IconSource`, `TrayLeftMouseUp`,
   `ForceCreate()` property/event names vary across 2.x. Adjust to the installed
   version's API. (`App.xaml.cs`, `BuildTray`.)
2. **FlaUI.UIA3** — value reads use
   `.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault` and
   `.Patterns.Text.PatternOrDefault`. If these don't resolve against FlaUI 4.x, fix
   in `Capture/UiaExtractor.cs`.
3. **Toasts** (`Microsoft.Toolkit.Uwp.Notifications`) need an AppUserModelID for
   unpackaged apps; `ToastContentBuilder().Show()` is wrapped in try/catch so it
   degrades to no-toast instead of crashing. If toasts must appear for the demo,
   register a shortcut-based AUMID; otherwise leave the graceful degradation.

## 3. Build order

1. `dotnet restore` then `dotnet build`. Fix every compile error with the smallest
   change that preserves the plan's design. Fix warnings only if they indicate a real
   bug. Re-run until zero errors.
2. `dotnet test` — the 15 tests cover normalization/hash, FTS query sanitization,
   exclusion matching, and the dedup upsert + FTS trigger against a temp SQLite DB.
   All must pass before you touch runtime behavior. If a test fails, fix the
   implementation, not the test (unless the test is genuinely wrong — say so).
3. `dotnet run --project ContextLayer` — confirm it starts, shows a tray icon, and
   exits cleanly from the tray **Exit** item with no taskbar window.

## 4. Checkpoint verification (PLAN.md §10)

You cannot press hotkeys, switch windows, or see toasts yourself. For every behavioral
checkpoint, **pause and ask the user** to perform the exact steps, listing expected
outcomes — do not mark a checkpoint passed on your own say-so. Automated checks you
*can* do (querying `context.db` after the user browses), you must do.

The DB is at `%LOCALAPPDATA%\ContextLayer\context.db`; the log at
`%LOCALAPPDATA%\ContextLayer\app.log`. Use the SQLite CLI or a throwaway `dotnet`
query for verification.

- **CP1 (capture):** ask the user to browse Edge (launched with
  `--force-renderer-accessibility`) for 2 minutes, then verify yourself: rows exist in
  `snapshots`, revisits bump `sighting_count`, excluded titles are absent, and the log
  shows `skipped-idle` after 2 min untouched. Commit if needed.
- **CP2 (tray + hotkey):** user confirms — tray icon present, no taskbar window,
  Ctrl+Alt+Space fires from inside Notepad, pause toast (or, if toasts are degraded,
  the log line) appears.
- **CP3 (overlay):** user confirms — summon over Notepad, typing works, Esc hides,
  focus returns to Notepad.
- **CP4 (retrieval + LLM):** user asks a question answerable only from pages browsed
  earlier; the answer cites that history; "Show exact prompt" shows the verbatim
  outbound prompt. Verify an `assists` row was written.
- **CP5 (insert-back):** user confirms — Insert lands the answer at the Notepad caret
  and their prior clipboard text is restored afterward.
- **CP6 (privacy):** user walks all five privacy items via the README demo script;
  delete-all empties the Memory window and the DB file shrinks after VACUUM.

If a component fails repeatedly, apply PLAN.md §9's fallback. After 3 distinct
attempts, record it under "Blocked" and move on — don't burn the session on one item.

## 5. Guardrails

- Commit at each green checkpoint with focused messages. Never `push --force`,
  `reset --hard`, `clean -fd`, or rewrite history. Never delete unrelated files.
- Secrets: key from `ANTHROPIC_API_KEY` env var only — never hardcode, commit, or log
  it. `*.db` and `app.log` are already gitignored.
- Every native/COM/HTTP/clipboard boundary must degrade (log + skip + friendly
  message), not crash. No new packages beyond PLAN.md §2/§5 without a one-line
  justification in your report.
- No refactors of working code "for cleanliness." Improvements go in the README
  roadmap, not the build.

## 6. Final report

1. **Status table** — the 21 components: Done / Partial / Blocked, one line each.
2. **Checkpoint log** — which CPs passed, how verified (automated vs user), commit
   hashes.
3. **Deviations** from PLAN.md, with reasons (empty is the goal).
4. **Known issues & demo risks**, with workarounds.
5. **How to run** — the commands from a fresh clone to a working summon.

When done, push the branch and tell the user whether to open a PR.
