# Synced Build, Part 1 (records, sync endpoint, profiles, mode switch) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build steps 1-2 of SYNCED-BUILD.md: a record store with `POST /share/sync` (newest wins, outbox), then Local/Synced profiles behind a mode switch, with the primary label, a sync indicator and an offline banner. Steps 3-6 are outlined at the end.

**Architecture:** Each device keeps a JSON record store (`<data>\sync\records.json`). The primary is the hub: each device sends its outbox and the last version it pulled, and gets back every newer record. The primary numbers records in the order it stores them, so paging is a plain "since". A profile is a saved copy of the non-device-only settings plus the worker set, captured and applied with the existing preset code (`LauncherLogic.CapturePreset` / `ApplyPresetRoles`). Switching mode saves the outgoing profile, overlays the incoming one onto `settings.json`, and relaunches the app.

**Tech Stack:** WPF .NET 8 (C#), System.Text.Json, the existing share listener (`ImageShare.Server`), the in-app `--self-test`.

**Spec:** `SYNCED-BUILD.md` (repo root). Read it with this plan; where they disagree, the spec wins.

## Global Constraints

- Tailscale only; the sync uses the existing share listener (ImagePort 8782) and share key. No new ports or listeners.
- Newest change wins per record. A local edit is stamped `max(now, previous.Changed + 1 ms)`, so it beats the version it replaces even when another PC's clock runs ahead (memory.py's guard).
- The sync protocol carries `"protocol": 1`. The old `/share/*` endpoints stay untouched in this part.
- Data safety: smokes and self-tests use their own scratch folders, never the real data. Every file this part writes is written atomically (temp file, then `File.Move(…, overwrite: true)`). A damaged or unreadable sync or profile file never wipes local data: it is renamed aside (`<name>.damaged-<yyyyMMddHHmmss>`) and kept.
- Device-only (never in a profile or record): API keys, paths and folders, window layout, hardware, conversations, and connection details (ShareHost, the share key, Tailscale identity).
- Mode values: `"local"`, `"synced"`, `"remote"`. A PC is the primary when `ShareModels` is on.
- UI copy, verbatim from the spec: "★ Primary"; "HOME-PC (primary) is offline" (with the primary's real name); **Switch to Local**; "Synced · just now", "Syncing…", "Primary offline · 3 changes waiting", "Local mode · not syncing"; first switch to Local asks "Your synced setup is kept; Local uses this device's own".
- Claude's sandbox: launch, quit or edit the real app data only through WMI-created processes. Self-tests and smokes never need the real data.
- Commit to master with `git commit -F <file> -- <paths>` (the checkout is shared with the web-app session; commit only your own paths). Publish only when the owner says so.

## Review Focus

1. **A PC whose clock runs ahead.** Its edits must not win forever: once another device has seen that record, its next edit wins. Test (j) in Task 1.
2. **An edit made while a sync is in flight.** The edit stays in the outbox and goes out on the next sync. Test (f) in Task 1.
3. **App killed mid-write, or a damaged file.** The store or profile is set aside, kept on disk, and rebuilt or refused; nothing local is lost. Test (h) in Task 1; `ProfileDamaged` in Task 3.
4. **The primary still runs the old app (no `/share/sync`, answers 404).** The device shows "The primary's app needs an update to sync" and the old syncs keep working. `SyncLine` test in Task 5; the 404 mapping in Task 2.
5. **A mode switch while a reply or run is working, or with no primary connected.** The switch is refused with a reason and nothing changes. `SwitchRefusal` tests in Task 3.

## Files

| File | Responsibility |
|---|---|
| `launcher/AgentOrchestrator/SyncStore.cs` (new) | Records, merge, outbox, exchange (both sides), persistence, `SelfTest` (the two-store smoke) |
| `launcher/AgentOrchestrator/MainWindow.Sync.cs` (new) | `/share/sync` handler on the primary; `SyncNowAsync` on devices; sync state for the indicator |
| `launcher/AgentOrchestrator/Profiles.cs` (new) | Device-only list, strip/overlay, profile files, switch rules, `SelfTest` |
| `launcher/AgentOrchestrator/MainWindow.Modes.cs` (new) | Mode switch UI, swap and relaunch, indicator, panel, offline banner |
| `ImageShare.cs` | `SyncPath`, `SyncProtocol`, `Check`, body cap, `SyncAsync` client, self-test lines |
| `MainWindow.Share.cs` | Route `SyncPath` to `ServeSync` |
| `MainWindow.Tailnet.cs` | `SyncNowAsync()` on each tick |
| `MainWindow.FeedSync.cs` | `FeedsConnected` false in Local mode |
| `Models.cs` | `AppSettings.SyncMode` |
| `MainWindow.xaml` | Header row: mode switch (in place of `NavSwitch`), primary line, indicator, banner; share toggle relabelled |
| `App.xaml.cs` | `SyncStore.SelfTest()`, `Profiles.SelfTest()`; `--after <pid>` wait |

**Build and test** (used by every task; "self-test" below means both commands):
- `dotnet build "launcher/AgentOrchestrator/AgentOrchestrator.csproj"`: 0 errors. If a stray `*_wpftmp.csproj` breaks the build, delete it and build again.
- `"launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.exe" --self-test`: exit code 0. A failed assert prints its message and exits non-zero.

---

## Step 1: Records and the sync endpoint

### Task 1: SyncStore (records, merge, outbox, exchange, persistence)

**Files:** Create `launcher/AgentOrchestrator/SyncStore.cs`; modify `App.xaml.cs` (add `SyncStore.SelfTest();` after `ImageShare.SelfTest();`).

**Interfaces (produces):**
```csharp
internal sealed record SyncRecord(string Kind, string Id, long Version, DateTime Changed, string Device, bool Deleted, JsonElement? Payload);
internal sealed record SyncRequest(int Protocol, string Device, long Since, List<SyncRecord> Changes);
internal sealed record SyncReply(int Protocol, string Primary, long Version, bool More, List<SyncRecord> Changes);
internal sealed class SyncStore
{
    public const int Protocol = 1, PageSize = 500;
    public static SyncStore Open(string folder);          // <folder>\records.json; missing = empty; damaged = set aside, empty, Damaged = true
    public bool Damaged { get; }
    public string PrimaryName { get; }                    // the primary's device name, from the last reply ("" = none yet)
    public long Pulled { get; }                           // the newest primary Version this device has
    public IReadOnlyCollection<SyncRecord> Records { get; }
    public int Waiting { get; }                           // outbox count
    public SyncRecord? Get(string kind, string id);
    public SyncRecord Put(string kind, string id, JsonElement? payload, string device, DateTime now); // null payload = delete (tombstone)
    public bool Merge(SyncRecord theirs);                 // newest wins; true = taken
    public SyncReply Exchange(SyncRequest request, string primary);    // the primary's side; Version per taken record
    public SyncRequest Request(string device);            // the device's side: up to PageSize outbox records, Since = Pulled
    public IReadOnlyList<SyncRecord> Apply(SyncReply reply, SyncRequest sent); // records changed here (for step 3's appliers)
    public void Save();                                   // atomic
    public static void SelfTest();
}
```
Rules the tests pin:
- **Winner:** larger `Changed`. On a tie, the larger `Device` by `string.CompareOrdinal`. Equal record: not taken.
- **Put:** `Changed = max(now, existing.Changed + 1 ms)`. The record joins the outbox (a set of `kind|id`). `Deleted = payload is null`; a tombstone keeps `Payload = null`.
- **Exchange (primary):** merge each change; every taken record gets `Version = ++nextVersion`. The primary's own `Put` also assigns a version. The reply holds the records with `Version > request.Since`, ordered by Version, at most `PageSize`; `More` is true when more remain, and `Version` is the last version returned (`Since` when none). A request with `Protocol > SyncStore.Protocol` throws `ImageShare.HttpError(426, "This PC's app is older than <device>'s: update it to sync")`.
- **Apply (device):** merge the reply's records. Set `Pulled = reply.Version` and `PrimaryName = reply.Primary`. Remove from the outbox each sent record whose stored `Changed` still equals the sent `Changed`; one edited since stays. Returns the records taken.
- **File:** `{"schema":1,"primary":"","pulled":0,"next":0,"outbox":["kind|id"],"records":[…]}`, camelCase (JsonSerializerDefaults.Web).

- [ ] **Step 1: Write the failing self-test** `SyncStore.SelfTest()`. It uses three stores (primary `P`, devices `A` and `B`) in fresh temp folders, deleted at the end. Its `Sync(device, name)` helper sends `device.Request(name)` to `P.Exchange` through a `JsonSerializer` round trip (this tests the wire format), applies the reply, and repeats while `More`. Asserts:
  - (a) `A.Put("setting","Theme",J("\"Gold\""),"A",t0)`, then Sync(A), then Sync(B): `B.Get("setting","Theme").Payload` is `"Gold"`, and `A.Waiting == 0`.
  - (b) A edits `Theme` and B edits `Emoji`, both offline; sync both, then sync A again: all three stores hold both values.
  - (c) A and B edit `Theme` at t1 and t1 + 5 s; sync both, then A again: all three hold B's value. On an exact tie, device "B" wins over "A".
  - (d) `A.Put(…, null, …)` deletes; after syncs, `B.Get(...)!.Deleted` is true and `Payload` is null.
  - (e) Offline: with `A.Put` and no sync, `A.Save()`, then `SyncStore.Open(A's folder).Waiting == 1`. A sync after that delivers it to B.
  - (f) In flight: build `var req = A.Request("A")`, then `A.Put` the same id again, then `A.Apply(P.Exchange(req,"P"), req)`: `A.Waiting == 1` and the next sync sends the newer value.
  - (g) Paging: P holds 1,200 records; a fresh device's Sync makes 3 exchanges (count them) and ends with all 1,200.
  - (h) Damage: write `"{not json"` to `records.json`, then `Open`: `Damaged`, no records, and a `records.json.damaged-*` file with the bad text still exists.
  - (i) `P.Exchange(new(2,"A",0,[]),"P")` throws `HttpError` with Status 426.
  - (j) Skew: A's clock is 1 h ahead when it puts `Theme`; after syncs, B puts `Theme` with the real `now`: B's `Changed` is A's + 1 ms, and after syncs every store holds B's value.
- [ ] **Step 2: Build and run the self-test.** Expected: the build fails (SyncStore does not exist yet).
- [ ] **Step 3: Implement `SyncStore.cs`** per Interfaces and Rules. Records live in a `Dictionary<(string Kind, string Id), SyncRecord>`.
- [ ] **Step 4: Build and run the self-test.** Expected: exit 0.
- [ ] **Step 5: Show the guard test fails without the guard:** set aside the `+ 1 ms` in `Put`; (j) must fail. Restore, rebuild, and run the self-test (exit 0).
- [ ] **Step 6: Commit** `SyncStore.cs` and `App.xaml.cs` with "Synced build 1: the record store (newest wins, outbox, paging)".

### Task 2: `POST /share/sync` on the primary, and the device's sync loop

**Files:** Modify `ImageShare.cs`, `MainWindow.Share.cs`, and `MainWindow.Tailnet.cs`; create `MainWindow.Sync.cs`.

**Interfaces:**
- Consumes: Task 1's `SyncStore`, `SyncRequest` and `SyncReply`.
- Produces:
  - `ImageShare.SyncPath = "/share/sync"`.
  - `ImageShare.SyncAsync(HttpClient http, string baseUrl, string key, string json, CancellationToken ct) : Task<string>`, built like the other `SendAsync` clients.
  - In `MainWindow.Sync.cs`:
    - `private SyncStore _sync` (opened at start from `Path.Combine(AppSettings.DataRoot, "sync")`).
    - `private ImageShare.Response ServeSync(ImageShare.Request request)`.
    - `private async Task SyncNowAsync()`.
    - `internal void RecordChange(string kind, string id, JsonElement? payload)` (Put with `Environment.MachineName`, Save, then `SyncNowAsync` after a 2 s debounce).
    - State for Task 5: `_syncing` (bool), `_syncOffline` (bool), `_syncNeedsUpdate` (bool: the primary answered 404), `_syncedAt` (DateTime?), `_syncLastChanges` (`IReadOnlyList<SyncRecord>`), `event Action? SyncStateChanged`.

- [ ] **Step 1: Write the failing self-test lines** in `ImageShare.SelfTest()`, next to the `/share/memory` ones:
  ```csharp
  Assert(Check(R("POST", SyncPath, null), "key")?.Status == 401 && Check(R("POST", SyncPath, "Bearer key"), "key") is null &&
      Check(R("GET", SyncPath, "Bearer key"), "key")?.Status == 405, "/share/sync: POST with the key, 401 without");
  ```
- [ ] **Step 2: Build and run the self-test.** Expected: the build fails (`SyncPath` is not defined).
- [ ] **Step 3: Implement.**
  - `ImageShare`: add `SyncPath`, add `SyncPath => "POST"` to `Check`, add `SyncPath` to the `MaxSkillBody` condition in `ServeAsync`, and add `SyncAsync`.
  - `ServeImageShareAsync`: route `SyncPath` with `return await Dispatcher.InvokeAsync(() => ServeSync(request));`.
  - `ServeSync`: answers 409 "This PC is not the primary" unless `_settings.ShareModels`; 400 on a body that is not a `SyncRequest`. Otherwise it calls `_sync.Exchange(req, Environment.MachineName)`, then `_sync.Save()`, and returns 200 with the reply.
  - `SyncNowAsync` (devices only):
    - It runs only when `FeedsConnected` holds; one sync at a time (a `SemaphoreSlim`).
    - It loops Request, then `SyncAsync` to `ModelShare.ChatUrl`'s host on ImagePort (the same base URL the feeds sync uses), then Apply, while `More`, then Save.
    - Results: an `HttpRequestException` or timeout sets `_syncOffline`; a 404 sets `_syncNeedsUpdate`; success clears both, sets `_syncedAt`, and fires `SyncStateChanged`.
  - `TailnetTickAsync`: `await SyncNowAsync();` after `SyncMemoryOnTickAsync()`.
- [ ] **Step 4: Build and run the self-test.** Expected: exit 0.
- [ ] **Step 5: Run the loopback check.**
  1. Start the app twice with `--image-share-loopback`, each with its own scratch `AGENT_ORCHESTRATOR_DATA`. Use a test-only `RecordChange` from a small `--sync-check` arg if that is simpler; delete the arg afterwards.
  2. Confirm that a record put on the device reaches the primary's `sync\records.json`.
  3. If the loopback setup costs more than about 15 minutes, skip it: Task 1's round trip through the JSON wire format already covers the merge. Note that it was skipped.
- [ ] **Step 6: Commit** with "Synced build 1: POST /share/sync and the device's sync loop".

---

## Step 2: Profiles and the mode switch

### Task 3: Profiles (device-only list, profile files, switch rules)

**Files:** Create `launcher/AgentOrchestrator/Profiles.cs`; modify `Models.cs` (`public string SyncMode { get; set; } = "";`, where "" means not decided yet) and `App.xaml.cs` (`Profiles.SelfTest();`).

**Interfaces (produces):**
```csharp
internal static class Profiles
{
    public static readonly HashSet<string> DeviceOnly; // AppSettings member names, below
    public static string Folder => Path.Combine(AppSettings.DataRoot, "profiles");
    public static string PathOf(string profile);       // "local" | "synced" -> <Folder>\<profile>.json
    public static JsonObject Strip(JsonObject settings);                    // a copy without DeviceOnly members
    public static JsonObject Overlay(JsonObject current, JsonObject profile); // current's DeviceOnly members + the profile's others
    public static void Write(string path, JsonObject settings, WorkerPreset workers); // atomic; {"schema":1,"settings":{…},"workers":{…}}
    public static (JsonObject Settings, WorkerPreset Workers)? Read(string path, out string? problem); // missing: null, problem null; damaged: null, problem set, file set aside
    public static string Decide(AppSettings s);        // the starting SyncMode when "": "synced" if ShareHost is set, else "local"
    public static string? SwitchRefusal(string from, string to, bool primary, bool connected, bool working); // null = allowed
    public static void SelfTest();
}
```

**DeviceOnly** (`AppSettings` member names, *my call*; the self-test checks each one exists):
- Window and layout: WindowLeft, WindowTop, WindowWidth, WindowHeight, WindowMaximized, DetailsWidth, SidebarCollapsed.
- Last-used items: LastProject, LastConversation, SelectedWorker.
- Folders: ModelsFolder, ImageModelsFolder, HubDownloadFolder.
- Connection and listeners: ShareModels, ShareHost, LocalApi, LocalApiPort, WebAppOn, WebAppPort.
- Microphone and hotkeys: Microphone, CallMicMode, PushToTalkKey.
- Computer use: ComputerApps.
- Strata install: StrataCommand, StrataDataDir, StrataProjectionFile.
- Browser: BrowserUrl, BrowserOpen.
- Old sync state: FeedsSyncedHost, FeedsFetchedUtc, SkillsSyncedHost, SkillsSynced.
- Timings and once-only flags: LoadSeconds, RemoteHelpShown, Once.
- Voices (they point at local voice files): Tts, CustomVoices, TtsStudio, ChatterboxVoices.
- This feature: SyncMode.

Rule for new members: a member holding a path, window or UI layout, hardware, or connection detail goes in DeviceOnly; anything else belongs to the profile.

**SwitchRefusal** returns these exact strings:
- `working`: "Wait for the reply or run to finish, then switch".
- `primary`: "This PC is the primary: its setup is the synced one".
- `to == "synced"` and `!connected`: "Connect to the primary first (Settings > Connections)".
- `to == "remote"`: "Remote mode comes in a later update".
- `from == to`: null.

- [ ] **Step 1: Write the failing self-test** `Profiles.SelfTest()`, in a temp folder:
  - Every DeviceOnly name is an `AppSettings` property (reflection).
  - `Strip` drops `ShareHost` and keeps `Theme`.
  - `Overlay(current{ShareHost:"100.1.1.1",Theme:"Gold"}, profile{Theme:"Oled",ShareHost:"x"})` gives `ShareHost "100.1.1.1"` and `Theme "Oled"`.
  - A Write then Read round trip keeps settings and `workers.Workers.Count`.
  - **ProfileDamaged:** reading `"{bad"` returns null, sets `problem`, and the `local.json.damaged-*` file still holds `"{bad"`.
  - A missing file returns null with a null problem.
  - `Decide` gives "synced" with ShareHost set and "local" without.
  - Each `SwitchRefusal` string above, plus null for an allowed local-to-synced switch.
- [ ] **Step 2: Build and run the self-test.** Expected: the build fails.
- [ ] **Step 3: Implement `Profiles.cs`** per Interfaces. In `AppSettings.Load`'s caller (MainWindow start-up), when `SyncMode == ""`, set it with `Decide` and Save. That is the one-time migration. The first switch writes the outgoing profile, so the current setup becomes that profile and nothing is lost.
- [ ] **Step 4: Build and run the self-test.** Expected: exit 0.
- [ ] **Step 5: Commit** with "Synced build 2: profiles and the switch rules".

### Task 4: The mode switch, profile swap, relaunch and primary label

**Files:** Create `MainWindow.Modes.cs`; modify `MainWindow.xaml` (the sidebar's top strip, the share card), `MainWindow.FeedSync.cs`, and `App.xaml.cs`.

**Interfaces:**
- Consumes: Task 3's `Profiles.*`; `LauncherLogic.CapturePreset(name, LauncherLogic.EnsureWorkerConfig(_workflowRoot!), CurrentWorkers())`; `LauncherLogic.ApplyPresetRoles(path, preset)` through `WriteConfigs(WorkerConfigTargets(), …)`; `ModelsWorking`; `AskDialog`; `Quit`.
- Produces: `private void SwitchMode(string to)` and `private void RefreshModeSwitch()`.

- [ ] **Step 1: Write the failing ui-smoke check** in the `--ui-smoke` path (it runs minimized, behind other windows):
  - `ModeLocal`, `ModeSynced` and `ModeRemote` exist.
  - `ModeRemote.IsEnabled == false`.
  - On a fresh smoke data folder, which has no ShareHost, `ModeLocal.IsChecked == true` and `ModeSynced.IsEnabled == false`.
- [ ] **Step 2: Build and run the ui-smoke.** Expected: it fails (`ModeLocal` does not exist).
- [ ] **Step 3: Implement.**
  - **XAML.**
    - Replace the collapsed `NavSwitch` border with a `ModeSwitch` border, styled the same: three `SegToggle`s named `ModeLocal`, `ModeSynced` and `ModeRemote`, with the texts "Local", "Synced" and "Remote".
    - On the primary, the border is collapsed and a "★ Primary" badge (`PrimaryBadge`) shows in its place.
    - Relabel the share card to "This PC is the primary" (its title and `AutomationProperties.Name`).
  - **`SwitchMode(to)`**, in order; any failure stops here with a toast, and nothing has been changed:
    1. Check `SwitchRefusal(…, working: ModelsWorking)`. A refusal shows a toast and stops.
    2. On the first switch to Local (no `local.json` yet), ask once: `AskDialog("Switch to Local", "Your synced setup is kept; Local uses this device's own", "Switch")`.
    3. `Read(PathOf(arriving))`. A damaged file shows a toast with the problem and stops.
    4. Write the outgoing profile: `Strip(current settings JSON)` plus `CapturePreset`.
    5. If the incoming profile is missing, use the outgoing one (first use).
    6. Apply the incoming workers' roles with `ApplyPresetRoles` on `WorkerConfigTargets()`.
    7. `AppSettings.Parse(Overlay(current, incoming).ToJsonString())`, then set `Workers = incoming.Workers.Workers` and `SyncMode = to`, then Save.
    8. Relaunch: `Process.Start(Environment.ProcessPath!, $"--after {Environment.ProcessId}")`, then `Quit()`.
  - **`App.OnStartup`:** with `--after <pid>`, wait for that process to exit (up to 30 s; ignore `ArgumentException`) before going on. The share listener's port is free by then.
  - **`FeedsConnected`:** add `&& _settings.SyncMode != "local"`, so the old memory, feeds and skills syncs stop in Local mode. `SyncNowAsync` uses the same gate.
- [ ] **Step 4: Build, then run the self-test and the ui-smoke.** Expected: both exit 0.
- [ ] **Step 5: Run the swap check in a scratch data folder.**
  1. Seed `settings.json`: Theme "Gold", ShareHost "100.64.0.1", SyncMode "synced".
  2. Call `SwitchMode("local")` from a test-only path, skipping the relaunch.
  3. Change Theme to "Oled", then `SwitchMode("synced")`.
  4. Expect: Theme "Gold", ShareHost "100.64.0.1", and `local.json` holding "Oled".
  5. Run this as a `--ui-smoke` block if a relaunch hook makes that simple; otherwise check by hand and note it.
- [ ] **Step 6: Commit** with "Synced build 2: the Local / Synced switch, profile swap and primary badge".

### Task 5: Sync indicator, panel, primary line and offline banner

**Files:** Modify `MainWindow.Modes.cs`, `MainWindow.Sync.cs` (adding `SyncLine`) and `MainWindow.xaml` (a header row below the top strip).

**Interfaces:**
- Consumes: Task 2's sync state and `SyncStateChanged`; Task 4's `SwitchMode`.
- Produces: `internal static string SyncLine(bool primary, string mode, bool syncing, bool offline, bool needsUpdate, int waiting, DateTime? last, DateTime now)`, plus `internal static string PrimaryLine(bool primary, string primaryName)`.

Copy (exact):

**SyncLine**, first match wins:

| Condition | Text |
|---|---|
| primary | "★ Primary" |
| mode == "local" | "Local mode · not syncing" |
| needsUpdate | "The primary's app needs an update to sync" |
| syncing | "Syncing…" |
| offline, waiting > 0 | "Primary offline · {waiting} changes waiting" (1 → "1 change waiting") |
| offline, nothing waiting | "Primary offline" |
| last is null | "Not synced yet" |
| synced under a minute ago | "Synced · just now" |
| synced under an hour ago | "Synced · {m}m ago" |
| otherwise | "Synced · {h}h ago" |

**PrimaryLine:** on the primary, "★ This PC · primary"; otherwise "★ {name} · primary" ("★ primary not found yet" when the name is "").

**Banner text:** "{name} (primary) is offline", with a **Switch to Local** button.

- [ ] **Step 1: Write the failing self-test** `SyncLineSelfTest()` (add it to the `--self-test` list). It asserts every row above, including:
  - `SyncLine(false,"synced",false,true,false,3,null,now) == "Primary offline · 3 changes waiting"`.
  - `SyncLine(false,"synced",false,false,false,0,now.AddSeconds(-20),now) == "Synced · just now"`.
  - The 404 row.
  - Both PrimaryLine forms.
- [ ] **Step 2: Build and run the self-test.** Expected: the build fails.
- [ ] **Step 3: Implement.**
  - Add a `RowDefinition Height="Auto"` under the 46 px strip, holding:
    - `PrimaryLineText`, muted.
    - `SyncIndicator`: a ghost button showing `SyncLine` with a colored dot (green when synced, amber while syncing or with changes waiting, red when offline, gray in Local mode).
    - `PrimaryOfflineBanner`: shown only in Synced mode while `_syncOffline`. It holds the banner text and a `Switch to Local` button that calls `SwitchMode("local")`.
  - Clicking `SyncIndicator` opens a popup with:
    - the last sync time;
    - what changed (`_syncLastChanges` counted by kind, e.g. "3 settings, 1 worker"; "Nothing changed");
    - the primary's name;
    - a **Sync now** button (calls `SyncNowAsync`).
  - Redraw on `SyncStateChanged` and once a minute (the Tailnet tick), so "Xm ago" stays current.
- [ ] **Step 4: Build, then run the self-test and the ui-smoke.** Expected: both exit 0. Add one ui-smoke assert: `SyncIndicator` shows "Local mode · not syncing" on the smoke data folder.
- [ ] **Step 5: Commit** with "Synced build 2: the sync indicator, panel, primary line and offline banner".

---

## Steps 3-6 (outline; each gets its own detailed plan when its turn comes)

3. **Move the existing syncs onto records.**
   - Record kinds and payloads: `setting` (one per AppSettings profile member, payload = its JSON), `worker` (one per custom worker plus each built-in role's config.json object), `model-preset`, `worker-preset`, `skill` (manifest entry plus content), `memory-item` (memory.py export record, keyed by uid), `feed`, `profile`.
   - Appliers: each kind's `Apply` writes into `_settings`, config.json or the engine store, then refreshes its page. Every local edit path calls `RecordChange`.
   - Fill the Synced profile from the primary on first join.
   - Sync when a page that shows synced things opens (Settings, Model Settings, Skills, Memory & Knowledge).
   - Mark the primary with ★ in Settings > Connections and the System Monitoring tab.
   - Settings and Model Settings show "Synced from {name} (primary): changes here reach every device"; device-only settings carry a "This device only" chip.
   - Changing the primary (option A): the old primary's records are copied to the new one, the new primary's own setup is kept as its Local profile, and devices re-point within a minute.
   - Then remove `/share/memory`, `/share/skills`, `/share/feeds`, `/share/profile`, `/share/usage` and `/share/presets` in the release after.
   - Open question for that plan: where the Local profile's memory lives (a separate `memory.db` per profile, or one shared store).
4. **Synced inference routing.**
   - In Synced mode, workers point at the primary's shared models (as "Run on the primary PC" does), with the primary's `/share/load` options.
   - Images go through the shared image path and Strata through `/share/strata`.
   - Tools run locally; TTS and dictation stay local.
   - API-key references the device cannot satisfy show "key missing on this device".
5. **Remote mode.**
   - Apply `docs/superpowers/plans/2026-12-01-remote-chats.md`, narrowed to the primary only.
   - The sidebar's list is replaced by the primary's chats, with the header strip "Running on {name}: files and tools are that PC's".
   - Enable `ModeRemote`.
6. **Phone and tablet** (spec 9a).
   - A Local | Synced choice beside the device's name in the web app's PC list. It calls a web endpoint that runs that PC's `SwitchMode`.
   - The ★ primary label in the PC list and header, and the sync state line.
   - Phone edits go through `RecordChange` in Synced mode.
