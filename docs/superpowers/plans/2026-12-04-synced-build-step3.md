# Synced Build, Step 3 (move the existing syncs onto records) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make settings, workers, presets, memory, skills, Knowledge feeds, profile and usage sync through the record store and `/share/sync` (part 1), give Local mode its own memory, skills and feeds, and retire the old per-feature syncs on devices.

**Architecture:**
- **Settings.** Every successful `AppSettings` save fires an event. The settings are diffed against the last synced snapshot, and each changed member becomes a record: list members become one record per item.
- **Stores.** Memory, feeds, skills, profile and usage are "scanned" (export, then diff against their records) on each sync and after their own edits.
- **Incoming records.** Each kind has an applier that writes the store and refreshes the UI.
- **Pure logic and wiring are split.** Diff/apply logic lives in pure, self-tested classes; MainWindow partials only wire them up.

**Tech Stack:** WPF .NET 8 (C#), System.Text.Json(.Nodes), the existing `SyncStore` / `MainWindow.Sync.cs` / `Profiles.cs`, the Python engine's `memory.py` and `knowledge.py` CLIs, `--self-test` and `--ui-smoke`.

**Spec:** `SYNCED-BUILD.md` (sections 4, 5, 6, 9; build step 3). Part 1 plan: `docs/superpowers/plans/2026-12-04-synced-build-part1.md` (merged in 29de741).

## Global Constraints

- **Transport.** Tailscale only, using the existing share listener and share key. No new ports or listeners. The protocol stays `"protocol": 1`; new reply fields are optional, so an older PC ignores them.
- **Conflicts.** Newest change wins per record. A local change is stamped `max(now, previous + 1 ms)` (`SyncStore.Put`).
- **Old endpoints.** `/share/memory`, `/share/skills`, `/share/feeds`, `/share/profile`, `/share/usage` and `/share/presets` keep being *served* by the primary for one release. Devices stop *calling* them once the primary answers `/share/sync` (`!_syncNeedsUpdate`).
- **Device-only data** never goes into a record:
  - API keys, paths and folders, window layout, hardware, conversations and connection details;
  - `Profiles.DeviceOnly`;
  - nested paths: `ImageSettings.LocalModel` and `InitImage` in `ImageGen`/`ChatImage`, `ImageFile.Local` in `ImageQuants`, and `WorkerSetting.ModelPath`/`GgufFile`, plus `model_path` and `gguf_file` inside role `auto_load` objects.
  - On apply, this device keeps its own values for all of these.
- **Who syncs.** A device in Local mode never records or applies. The primary records its own edits (it is the master) and serves them.
- **Data safety.**
  - Tests use scratch folders only.
  - Files are written atomically.
  - A damaged or unreadable file is set aside and kept, never wiped.
  - An applied tombstone moves a skill to the Recycle Bin (`LauncherLogic.Recycle`). It is never deleted outright.
- **UI copy:**
  - "Synced from {name} (primary): changes here reach every device."
  - "This PC is the primary: changes here reach every device."
  - "Local mode: changes here stay on this PC."
  - "This device only" (chip).
- **Sandbox and process rules.** Use only WMI-created processes for the real app data. Run tests behind the user's windows. Commit with `git commit -F <file> -- <paths>`.
- **Build and test.** Every task uses:
  - `dotnet build "launcher/AgentOrchestrator/AgentOrchestrator.csproj"`, which must give 0 errors;
  - `"launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.exe" --self-test`, which must exit 0;
  - and, where UI is touched, the same exe with `--ui-smoke`. The ui-smoke's known stop is "The handle is invalid" in ComputerSmoke while the desktop is locked, and is acceptable. ModeSmoke and the sync smokes run before it.

## Review Focus

1. **A synced setting arrives while that settings control is open on screen.** The control must show the new value, and applying it must not record it back as a fresh local edit (no echo loop). Test: Task 3, "an applied record is not re-recorded".
2. **A record from another PC carrying a path** (a worker's model file, an image model). This PC's own path must be kept. Test: Task 2, `StripPaths` / `Apply` keep-local cases.
3. **The primary's store rebuilt, or a different primary.** The device re-sends everything and pulls everything; nothing is silently skipped. Test: Task 1, epoch reset.
4. **A large skill (up to 5 MB) or many skills at once.** Pages stay under the body cap and nothing gets stuck resending. Test: Task 1, byte paging.
5. **Local-mode edits to memory, skills or feeds.** They stay on this PC and never reach the primary; switching back to Synced restores the synced stores untouched. Test: Task 7, ModeSmoke store swap.

## Files

| File | Responsibility |
|---|---|
| `SyncStore.cs` | epoch; byte-bounded pages; `RequeueAll` |
| `SettingsRecords.cs` (new) | pure: settings JSON ↔ records (kinds, ids, path stripping, apply keeping local values) |
| `StoreRecords.cs` (new) | pure: memory/feed/skill/profile/usage snapshots ↔ records (diff, merge-to-store) |
| `MainWindow.SyncApply.cs` (new) | recording on save/scan, applying incoming records per kind, UI refresh after apply |
| `Models.cs` | `AppSettings.Saved` event (fired after a successful TrySave) |
| `Profiles.cs` | `DeviceOnly` additions; per-profile store folders and their swap |
| `MainWindow.Modes.cs` | store swap in `SwapProfiles` |
| `MainWindow.Sync.cs` | epoch handling; scans before each sync; apply after each round |
| `MainWindow.Tailnet.cs`, `MemorySync.cs`, `SkillSync.cs`, `FeedSync.cs`, `Profile.cs`, `Share.cs` | old device-side syncs skipped when records sync |
| `MainWindow.xaml`, `MainWindow.xaml.cs` (OpenSettings), `MainWindow.SystemMonitorPage.cs` | header line, chips, ★ marks, sync on page open |

---

### Task 1: SyncStore: epoch and byte-bounded pages

**Files:** Modify `SyncStore.cs`, `MainWindow.Sync.cs`.

**Interfaces (produces):**
- `SyncReply` gains a trailing optional `string? Epoch = null`.
- `SyncStore.Epoch` is a string. On the primary it is created as a new GUID ("N" format) the first time a store is created empty, and again when a damaged store is set aside. It is persisted as `"epoch"` in records.json.
- `public void RequeueAll()` puts every record that is not a tombstone into the outbox.
- `public const int PageBytes = 4 << 20;`
- `Request` and `Exchange` cut a page when its serialized records reach `PageBytes`. A page always holds at least one record.

**Rules:**
- `Exchange` sets `Epoch`.
- `Apply` behaves as follows when `reply.Epoch` is non-null and differs from the stored epoch:
  - stored epoch non-empty: set `Pulled = 0`, call `RequeueAll()`, store the new epoch, and set Unsaved;
  - stored epoch empty: just store the new epoch.
- The device loop already repeats while `More` or the outbox shrinks.

- [ ] **Step 1: Write the failing self-test cases in `SyncStore.SelfTest`:**
  - (o) epoch: after A syncs with P, rebuild P as a fresh store. A's next sync sends every record and receives every record. P ends up holding A's records, and A's `Pulled` equals P's last version.
  - (p) byte paging: 3 records with 3 MB string payloads take 3 exchanges in each direction, and every request body is at most `PageBytes` plus one record.
  - (q) an old reply with no epoch (null) changes nothing.
- [ ] **Step 2: Build and run the self-test.** It fails (the build fails on `Epoch`).
- [ ] **Step 3: Implement** per Interfaces. `MainWindow.Sync.cs` needs no change beyond what compiles.
- [ ] **Step 4: Build and run the self-test.** Expect exit 0. Negative check: set aside the epoch reset in `Apply`; (o) must fail. Restore.
- [ ] **Step 5: Commit** "Synced build 3: the primary's epoch resets a device's pull; pages bounded by size".

### Task 2: SettingsRecords (pure)

**Files:** Create `SettingsRecords.cs`. Modify `Profiles.cs` (add `"MultiModel"` and `"HubFitsGpu"` to `DeviceOnly`; they are hardware). Modify `App.xaml.cs` to add `SettingsRecords.SelfTest()`.

**Interfaces (produces):**
```csharp
internal static class SettingsRecords
{
    // list members synced one record per item: member -> (kind, id of an item)
    public static readonly Dictionary<string, (string Kind, Func<JsonNode, string> Id)> Lists;
    //   "Workers" -> ("worker", w => w["Id"]); "Presets" -> ("worker-preset", p => p["Name"]);
    //   "ChatPresets" -> ("chat-preset", p => p["Name"]); "ModelPresets" -> ("model-preset", p => p["Name"] + "|" + p["Model"])
    // Other non-DeviceOnly members: kind "setting", id = member name, payload = the member's value.
    public static List<(string Kind, string Id, JsonNode? Payload)> Diff(JsonObject before, JsonObject after); // null payload = removed item
    public static JsonObject Apply(JsonObject current, IEnumerable<SyncRecord> records);  // current with the records' values; DeviceOnly and nested paths from current kept
    public static JsonNode StripPaths(string kind, string idOrMember, JsonNode payload);   // nested device paths removed
    public static void SelfTest();
}
```
- Nested paths to strip:
  - `ImageGen.LocalModel` and `ImageGen.InitImage` (likewise in `ChatImage`);
  - every `ImageQuants.*.Local`;
  - a worker's `ModelPath` and `GgufFile`.
- On `Apply`, a stripped field takes this PC's current value (empty for a new item).
- Tombstones (`Deleted`) remove list items or are ignored for `setting`.
- Records whose kind is unknown or whose member is DeviceOnly are ignored.
- Item order: existing items keep their positions; new items are appended.

- [ ] **Step 1: Write the failing self-test** `SettingsRecords.SelfTest()`:
  - `Diff` of `{Theme:"Gold"}` → `{Theme:"Oled"}` gives `[("setting","Theme","Oled")]`.
  - `Diff` ignores `ShareHost`.
  - `Diff` of `Workers` with one worker's `Name` changed gives one `("worker", id, …)` record.
  - A removed preset gives a null payload.
  - `Diff` payloads never contain `ModelPath` or `LocalModel`.
  - `Apply` of a worker record over current `{Workers:[{Id:"w",ModelPath:"C:\\m\\a.gguf",Name:"A"}]}` with payload `{Id:"w",Name:"B"}` gives `Name "B"` and `ModelPath "C:\\m\\a.gguf"`.
  - `Apply` of `setting ShareHost` changes nothing.
  - A tombstoned `model-preset` is removed.
- [ ] **Step 2: Build and run the self-test.** It fails.
- [ ] **Step 3: Implement.** Use JsonNode deep clone and compare with `JsonNode.DeepEquals`.
- [ ] **Step 4: Build and run the self-test.** Expect exit 0. Negative check: skip `StripPaths` in `Diff`; the "never contain ModelPath" assert must fail. Restore.
- [ ] **Step 5: Commit** "Synced build 3: settings, workers and presets as records (pure)".

### Task 3: Settings, workers and presets sync live

**Files:** Modify `Models.cs` (add `public event Action? Saved;`, raised after a successful TrySave write; `[JsonIgnore]`). Create `MainWindow.SyncApply.cs`. Modify `MainWindow.Sync.cs`.

**Interfaces:**
- Consumes: Task 2; `RecordChange(kind, id, payload)`; `SyncStore.Apply`'s return value.
- Produces:
  - `private bool SyncsRecords => _settings.ShareModels || FeedsConnected;` (the primary, or a device in Synced mode with the key).
  - `private JsonObject? _syncedSettings;`, the last recorded or applied snapshot.
  - `private void RecordSettings()`, which handles `_settings.Saved`.
  - `private void ApplyRecords(IReadOnlyList<SyncRecord> changed)`, called after each device round and, on the primary, after `ServeSync`'s Exchange.
  - `private void RefreshAfterSync(IReadOnlySet<string> kinds)`.

**How it fits together:**
- **`RecordSettings`.** It returns while `!SyncsRecords` or while `_applying`. Otherwise it diffs `_syncedSettings` against the current settings JSON, calls `RecordChange` for each entry, then sets the snapshot.
- **The first snapshot.** At start, the snapshot is the settings JSON, and nothing is recorded.
- **Built-in roles.** Kind `role`, id = role name, payload = that role's config.json object with `auto_load.model_path`/`gguf_file` stripped.
  - Recorded by `RecordRoles()`, called after every successful `WriteConfigs`/`SyncCustomWorkers`. It diffs against a role snapshot read from `WorkerConfigTargets()[0]`.
  - Applied through `WriteConfigs(WorkerConfigTargets(), path => LauncherLogic.ApplyPresetRoles(path, preset))` with the local paths kept.
- **`ApplyRecords`.**
  1. Set `_applying = true`.
  2. Build the new settings with `SettingsRecords.Apply`.
  3. Copy every non-DeviceOnly property into `_settings` by reflection.
  4. Save, and set the snapshot.
  5. Write the roles.
  6. Call `RefreshAfterSync`.
  7. Set `_applying = false` in a finally.
- **`RefreshAfterSync`** calls whichever of these the changed members need:
  - `ApplyTheme()` (Theme/ThemeAccents), `ApplyChatWidth()`, `SetSidebar(_settings.SidebarCollapsed, false)`;
  - `RefreshPresetButtons()`, `RefreshSidebarList()`;
  - for workers/roles: the `ApplyPreset` reload sequence (`_cards.Clear(); LoadWorkers(); PrefillCards(); RefreshWorkerTab(force: true)`), skipped while `ModelsWorking` and retried on the next tick;
  - `RefreshSettingsControls()`: a new method that re-pushes the Settings page controls from `_settings` under `_initializing = true`, extracted from the constructor's control set-up so both share it.
- **Old preset paths.** In `MainWindow.Share.cs`, `CopySharedPresetsAsync` and the `/share/presets` POST from a device are skipped when `SyncsRecords && !_syncNeedsUpdate`.

- [ ] **Step 1: Write the failing ui-smoke check** `SettingsSyncSmoke`, next to ModeSmoke, on a scratch store:
  - `RecordSettings` after `_settings.Theme = "Oled"; _settings.Save()` puts one `setting|Theme` record in the outbox.
  - `ApplyRecords([setting Theme = "Gold"])` sets `_settings.Theme == "Gold"`, leaves the outbox unchanged ("an applied record is not re-recorded"), and the Appearance radio for Gold is checked.
  - `ApplyRecords([worker w Name "B"])` renames the card and keeps its ModelPath.
- [ ] **Step 2: Run it.** It fails.
- [ ] **Step 3: Implement** per Interfaces.
- [ ] **Step 4: Build, then run the self-test and the ui-smoke** to the known stop. Negative check: remove the `_applying` guard; the "not re-recorded" check must fail. Restore.
- [ ] **Step 5: Commit** "Synced build 3: settings, workers, roles and presets sync through records".

### Task 4: Memory and feeds as records

**Files:** Create `StoreRecords.cs` (pure). Extend `MainWindow.SyncApply.cs`. Modify `MainWindow.MemorySync.cs` and `MainWindow.FeedSync.cs` (old device path skipped when records sync).

**Interfaces (produces):**
- `StoreRecords.MemoryChanges(IEnumerable<JsonObject> export, Func<string, SyncRecord?> get) : List<(string Id, JsonNode? Payload)>`. Kind `memory-item`, id = `uid`, payload = the export record. A record is emitted when it is new, or when its `updated` is newer than the stored record's `updated`. A `deleted` export record becomes a payload with `deleted:true`, not a tombstone: memory keeps tombstones itself.
- `StoreRecords.FeedChanges(IEnumerable<JsonObject> feeds, IEnumerable<SyncRecord> current) : List<(string Id, JsonNode? Payload)>`. Kind `feed`, id = url. A url missing locally becomes a tombstone.
- `StoreRecords.FeedList(IEnumerable<SyncRecord> feedRecords) : List<JsonObject>`, the live feeds.
- Wiring:
  - `ScanMemoryAsync()` runs `memory.py export` and records the changes.
  - `ScanFeedsAsync()` reads `<LearningFolder>\feeds.json` and records the changes.
  - Both run before each `SyncNowAsync` round. Memory also scans after a chat turn that saved memory and after Memory page edits (where `SyncMemoryAsync` is called today).
  - Apply: changed `memory-item` records go to `memory.py import` (a file of `{"records":[…]}`). Changed `feed` records lead to `knowledge.py set-feeds` with `FeedList` of all feed records.
  - The primary scans its own stores the same way, on its tick.

- [ ] **Step 1: Write the failing self-test** `StoreRecords.SelfTest()`:
  - `MemoryChanges` emits a new uid and an updated uid, skips an unchanged one, and turns a deleted export into a payload with `deleted:true`.
  - `FeedChanges` turns a removed url into a tombstone.
  - `FeedList` ignores tombstones.
  - Smoke: two scratch learning folders on the record path. A memory added on A appears in B after a sync; a feed removed on A disappears from B. Add it to the existing memory/feed sync smokes in WebAppSmoke.
- [ ] **Step 2: Run the tests.** They fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Build, then run the self-test and the ui-smoke.** Expect green to the known stop.
- [ ] **Step 5: Commit** "Synced build 3: memory and Knowledge feeds sync through records".

### Task 5: Skills as records

**Files:** Extend `StoreRecords.cs` and `MainWindow.SyncApply.cs`. Modify `MainWindow.SkillSync.cs`.

**Interfaces (produces):**
- Kind `skill`, id = folder name, payload = `{"hash","modified","files":[{"path","data"}]}`. This reuses `SkillSync`'s hash and `SkillFolder` shape. Skills over `SkillSyncCap` stay local and are never recorded.
- `StoreRecords.SkillChanges(IEnumerable<SkillState> local, IEnumerable<SyncRecord> current) : List<(string Id, bool Deleted)>`. It emits a change for a new or different hash, and a tombstone for a recorded skill whose folder is gone. The caller reads the folder for the payload.
- Apply:
  - A newer `skill` record is written with the existing staged `WriteSkillFolder`.
  - A tombstone moves the folder to the Recycle Bin.
  - Both are followed by `RefreshSkillsPageIfShown()`.
  - The on/off switches and favourites are settings members already covered by Task 3. `SkillsOff` and `FavoriteSkills` are profile settings, not device-only.

- [ ] **Step 1: Write the failing self-test and smoke:**
  - `SkillChanges`: a new skill gives a change, an edited skill gives a change, a removed skill gives a tombstone, and an unchanged skill gives nothing.
  - Smoke on scratch folders: a skill created on A appears on B; deleting it on A sends it to B's Recycle Bin (B's folder is gone, and `Recycle` was called).
- [ ] **Step 2: Run the tests.** They fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Build, then run the self-test and the ui-smoke.**
- [ ] **Step 5: Commit** "Synced build 3: skills sync through records".

### Task 6: Profile and usage as records

**Files:** Extend `StoreRecords.cs` and `MainWindow.SyncApply.cs`. Modify `MainWindow.Tailnet.cs` (`SyncProfileAsync` and `ExchangeUsageAsync` skipped when records sync) and `Profiles.cs` (remove `ProfileName` and `ProfileChanged` from DeviceOnly; `ProfilePicture` stays, because it is a path).

**Interfaces (produces):**
- Kind `profile`, id `"me"`, payload `{"name","png" (base64 of avatar),"changed"}`. Recorded when the name or picture is edited (Profile.cs:188, :305). Applied with `TakeProfile`.
- Kind `usage`, id = `Environment.MachineName`, payload = `_stats.Own()` JSON. Recorded at most once per tick when it changed. Applied into `Others` (each PC owns its own id, so there are no conflicts), followed by `RefreshProfile()`.

- [ ] **Step 1: Write the failing smoke checks:** a renamed profile on A shows on B; A's usage appears in B's `Combined()`.
- [ ] **Step 2: Run them.** They fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the tests.** Expect green.
- [ ] **Step 5: Commit** "Synced build 3: profile and usage sync through records".

### Task 7: Local mode gets its own memory, skills and feeds

**Files:** Modify `Profiles.cs` and `MainWindow.Modes.cs`.

**Interfaces (produces):**
- `Profiles.StoreFolder(string profile) => Path.Combine(Folder, profile)`.
- `Profiles.SwapStores(string dataRoot, string learning, string from, string to) : string?`, returning null on success or a problem.
  - It moves the live `skills` folder, `learning\memory.db` (with `-wal`/`-shm` if present) and `learning\feeds.json` into `StoreFolder(from)`.
  - It then moves `StoreFolder(to)`'s copies into place.
  - The first time `to` has no stores, it copies the outgoing ones in instead (a first Local starts as a copy).
  - If any step fails, it moves everything back and returns the problem.
- `SwapProfiles` calls it after the outgoing profile is written and before settings.json. A problem stops the switch with a toast and changes nothing.

- [ ] **Step 1: Write the failing test.**
  - Self-test on a scratch dataRoot: swap synced→local→synced. The synced memory.db/skills/feeds come back byte-identical. A file added to local skills stays in `StoreFolder("local")`.
  - A locked memory.db (FileShare.None) makes `SwapStores` return a problem and leaves every file where it was.
  - ModeSmoke: after `SwapProfiles("local")`, deleting a local skill and swapping back to synced leaves the synced skill present.
- [ ] **Step 2: Run it.** It fails.
- [ ] **Step 3: Implement.** Use `Directory.Move`/`File.Move` (same volume) and roll back on failure.
- [ ] **Step 4: Build, then run the self-test and the ui-smoke.** Negative check: skip the rollback; the locked-file test must fail. Restore.
- [ ] **Step 5: Commit** "Synced build 3: Local mode keeps its own memory, skills and feeds".

### Task 8: First join and changing the primary

**Files:** Modify `MainWindow.Sync.cs`, `MainWindow.Share.cs` (the primary switch) and `Profiles.cs`.

**Interfaces (produces):**
- **First join.** When a device records-syncs for the first time with an empty store (`Pulled == 0`, no records):
  - It keeps its current setup as the Local profile: write `profiles\local.json` from `Strip(current)` plus the captured workers, if it is missing, and copy its stores into `StoreFolder("local")`.
  - It then lets the primary's records apply over it.
  - Its own setup is never pushed as part of the first join. In the first round, the outbox is cleared of the records the scan created for settings, workers, presets and roles. Memory, skill and feed items are kept, so they merge as a union, as today.
- **Changing the primary (spec option A).**
  - Turning on "This PC is the primary" while this PC is connected to another primary (`ShareHost` set and answering) asks "Make this PC the primary? HOME-PC's synced setup is copied here first; this PC's own setup is kept as its Local profile." with the old primary's real name.
  - On confirm:
    1. Run one full `SyncNowAsync`.
    2. Write the Local profile as in first join.
    3. Turn on sharing.
  - The store keeps its records, and its epoch becomes a new GUID, so every device re-sends and re-pulls (Task 1).
  - The old primary steps down when it next pairs: its `ShareModels` stays as the user set it. A message on the old primary is out of scope.

- [ ] **Step 1: Write the failing smoke checks:**
  - A device with Theme "Oled" joining a primary with Theme "Gold" ends with Theme "Gold", and its `local.json` holds "Oled".
  - The first-join outbox holds no `setting` records.
  - A new primary's epoch differs from its previous one.
- [ ] **Step 2: Run them.** They fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the tests.** Expect green.
- [ ] **Step 5: Commit** "Synced build 3: first join fills the Synced profile; changing the primary keeps both setups".

### Task 9: What the user sees

**Files:** Modify `MainWindow.xaml` (a header TextBlock `SyncScopeText` above `SettingsScroll`), `MainWindow.xaml.cs` (`OpenSettings`), `MainWindow.SystemMonitorPage.cs`, and the page openers for Model Settings, Skills, and Memory & Knowledge.

**Interfaces:**
- `internal static string SyncScopeLine(bool primary, string mode, string primaryName)` returns the three copy lines from Global Constraints.
- `OpenSettings` fills `SyncScopeText`. It adds a "This device only" chip, a small muted bordered TextBlock, beside the controls bound to DeviceOnly members. Use a static map `DeviceOnlyControls` (control name → member) covering the Connections page share, phone app and local API controls, the folders, the microphone and push-to-talk, computer use, and full access and sandbox.
- Settings > Connections: the share card title shows "★" when this PC is the primary.
- System Monitoring: the primary's card title gets a "★ " prefix. The primary is this PC when `ShareModels` is on; otherwise it is the peer whose IP equals `ShareHost`.
- Opening Settings, Model Settings, Skills, or Memory & Knowledge calls `_ = SyncNowAsync();` when `SyncsRecords`.

- [ ] **Step 1: Write the failing self-test and smoke checks:**
  - `SyncScopeLine` returns all three strings exactly.
  - ui-smoke: `SyncScopeText` reads "Local mode: changes here stay on this PC." on the smoke folder, and at least one "This device only" chip exists on the Connections page.
- [ ] **Step 2: Run them.** They fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the tests.** Expect green.
- [ ] **Step 5: Commit** "Synced build 3: synced-from line, device-only chips, primary stars, sync on page open".
