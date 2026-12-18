# Measuring People's performance

Tools for plan-05 Phase 0 and plan-09 phase A1. They fill the baseline table at the bottom of
`docs\whatsapp-docs\03-plans\plan-05-performance.md`: cold and warm start, chat open, memory
split, and first sync time per stage. Paths below are relative to the `People` repo folder.

| File | What it is |
|---|---|
| `Get-PerfLines.ps1` | Prints the app's `Perf:` log lines as a table. No admin rights needed |
| `People.wprp` | WPR profile: the app's `People-Perf` ETW events, .NET GC events, CPU sampling, disk and file I/O, hard faults |

## What the app records

Every run writes `Perf:` lines to its normal log (`LocalState\logs\people-YYYYMMDD.log`) and the
same events to the `People-Perf` ETW provider. Times are milliseconds since the process started.
Lines hold numbers and fixed labels only (SEC-LOG-01).

| Line | When |
|---|---|
| `milestone main` | First line of `Program.Main` |
| `milestone services-built` | DI container and logging ready (`App` constructor) |
| `milestone launched` | `OnLaunched` starts |
| `milestone shell-built` | Main window built and navigated to Chats |
| `milestone window-activated` / `started-minimized` | Window shown, or the start with Windows kept it in the tray |
| `milestone first-frame` | The first frame rendered after activation |
| `milestone chatlist-first-render (count N)` | The chat list's first row has a size on screen; N chats in the list |
| `milestone chatlist-idle` | The UI thread got to low-priority work after that: the list is usable |
| `startup summary` | All of the above in one line, plus how long Windows had been up |
| `memory after-chatlist-idle`, `memory 30s-after-chatlist-idle` | Memory split (below), at idle and 30 s later |
| `milestone connected` | First time WhatsApp connected in this run |
| `stage launch-catch-up` | Launch sync bar shown to hidden |
| `stage first-sync`, `stage first-sync-finishing` | After a new sign-in: sync screen shown to chat list, and its finishing steps alone |
| `chat-open <source> N messages in X ms` | Click on a chat to its first messages on screen. Source: `memory`, `database`, `bridge` or `history` |
| `chat-open superseded` | A chat open that another one replaced before it finished |
| `older-page N messages, provider X ms, total Y ms` | One "load older messages" page |
| `memory diagnostics-report` | Taken when you press Copy diagnostics |

Settings > About > Copy diagnostics also lists this run's last 60 perf lines under
"Performance (this run, numbers only)".

## Quick numbers: the log

The script finds the app's log folder itself, so it runs from any folder (give its full path, or
`.\tools\perf\…` from the `People` folder).

```powershell
.\tools\perf\Get-PerfLines.ps1                 # every log file the app still keeps
.\tools\perf\Get-PerfLines.ps1 -LastRuns 1     # only the newest start
.\tools\perf\Get-PerfLines.ps1 -Files 1 -Kind chat-open   # newest file only
```

The app keeps at most 5 log files of 5 MB. A Debug build logs every database command, which
fills them in a few minutes during a sync, so older starts roll away: read the lines right after
each run, and measure with a Release build.

## Cold start and warm start

Use a Release build installed as a package (not run from Visual Studio, which attaches a
debugger and loads extra modules). Close other heavy apps. Do each one 3 times and use the median.

**Cold start** (nothing cached from earlier runs):

1. Restart Windows. Log in and wait 2 minutes for sign-in work to settle.
2. Make sure People isn't running (Task Manager, Details, no `People.exe`). If it starts with
   Windows, turn that off for this test or end it in Task Manager first.
3. Start People from Start.
4. When the chat list shows, wait 40 s (for the 30 s memory line), then run
   `Get-PerfLines.ps1 -LastRuns 1`.

The `startup summary` line says how long Windows had been up when the process started. A cold
start shows a few minutes; a warm start can show hours.

**Warm start:** close People completely (tray icon > Exit, then check Task Manager), wait
10 s, and start it again from Start.

The budget numbers (plan-05): cold start to chat list ≤ 1.0 s, warm ≤ 400 ms. Read them from
`chatlist-idle` (usable) and `chatlist-first-render` (first pixels of the list).

## Chat open

Open 10 different chats, one at a time, waiting about a second between them. Then:

```powershell
.\tools\perf\Get-PerfLines.ps1 -LastRuns 1 -Kind chat-open
```

Note the median and the worst, and how many came from `memory`, `database` or `bridge`. The
budget is ≤ 100 ms (p95 ≤ 150 ms). Open the same 10 again for the "second open" numbers.

## Memory split

The `memory` lines split the process like this:

| Part | Meaning |
|---|---|
| working set | RAM the process uses now, shared DLL pages included (.NET, WinUI and Windows DLLs, which other apps can use too) |
| private working set | The part of it only this process uses. Compare this one with the memory budget and with Task Manager's "Memory (private working set)" column. Missing on Windows versions before 22H2 |
| private | All memory only this process has committed, in RAM or not ("Commit size" in Task Manager) |
| GC heap | Managed objects alive now (C#: view models, messages, EF entities) |
| GC committed | Memory the .NET GC has reserved for its heap, used or not |
| other private | private minus GC committed: the Rust bridge's native heap, XAML and composition, decoded images, the runtime itself |

For more detail on each part:

- **Managed heap:** `dotnet-counters monitor -n People` (install with
  `dotnet tool install -g dotnet-counters`) shows GC heap size and gen sizes live.
  `dotnet-gcdump collect -n People` (install `dotnet-gcdump`) saves a heap snapshot; open it in
  Visual Studio and sort by size to see which types hold the memory. A gcdump holds type names
  and counts, not message text.
- **Native heap and images:** Sysinternals VMMap (`vmmap.exe`, from Microsoft Learn's
  Sysinternals page) on `People.exe`: "Heap" is native heaps (mostly the bridge), "Managed Heap"
  is .NET, "Image" is DLLs, "Mapped File" and "Shareable" include XAML resources.
- A memory dump holds message content. Don't take one for this; if you ever do, read it only on
  this PC and delete it afterwards (pitfalls-and-invariants.md).

## A full trace with WPR

For "where does the start spend its time", record a trace. WPR comes with Windows; open the
trace with Windows Performance Analyzer (WPA, free in the Microsoft Store or the Windows ADK).
Run these in an elevated terminal from the `People` folder:

```powershell
wpr -start tools\perf\People.wprp!People -filemode
# start People and use it (cold start, open some chats)
wpr -stop $env:USERPROFILE\Desktop\people-trace.etl
```

In WPA, the "Generic Events" table filtered to provider `People-Perf` shows the milestones and
chat opens; "CPU Usage (Sampled)" for `People.exe` shows what ran between them.

A trace holds file names and paths from the kernel's file events. Keep it on this PC and delete
it after reading. Never attach it to an issue.

## Record results

Add the numbers to the "Baseline results" table at the bottom of plan-05, with the date, the
build (commit or version), the machine and whether it was cold or warm. Measure the official
WhatsApp Desktop on the same PC and account the same way when you can: that is the bar.
