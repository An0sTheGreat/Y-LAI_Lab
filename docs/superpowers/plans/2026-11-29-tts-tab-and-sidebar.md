# Text to Speech Tab and Sidebar Regrouping Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Regroup the sidebar under three headers, merge Memory and Knowledge into one page, and add a Text to Speech tab
that takes over every Settings › Voice setting and adds a Studio for typing text, hearing it, and exporting MP3s.

**Architecture:** WPF launcher (`launcher/AgentOrchestrator`). Pure logic (names, paths, MP3, peaks) goes in a new static
`TtsStudio` class with a self-test. The page is a new `TtsView` grid beside `LearningView`. The Settings Voice XAML
moves into it with its `x:Name`s kept, so the existing builders (`BuildSpeakOut`, `BuildTtsModels`, `BuildChatterbox`,
`BuildChatterboxVoices`, the microphone box) keep working untouched. The Studio is a new partial,
`MainWindow.TtsStudio.cs`.

**Tech Stack:** .NET 8 WPF, NAudio 2.2.1 (already referenced; `MediaFoundationEncoder` for MP3).

**Spec:** `docs/superpowers/specs/2026-11-29-voice-tab-and-sidebar-design.md`. Concept: `docs/concepts/tts-tab-concept.html`.

## Global Constraints

- No new NuGet packages and no downloads. MP3 goes through `NAudio.MediaFoundation.MediaFoundationEncoder.EncodeToMp3`.
- Audio never leaves the PC: no hosted text-to-speech.
- Themed only through existing DynamicResources (`Card`, `Border`, `Muted`, `TextPrimary`, the accent brushes, `DisplayFont`); no hard-coded colours.
- Sidebar copy exactly: `New`, `Search`, header `MODEL CONTROL`, `Model Hub`, `Model Settings`, `Remote API`, header `CREATOR SUITE`, `Images`, `Text to Speech`, header `INTELLIGENCE LAB`, `Skills`, `Learning`, `Memory & Knowledge`, then the CHAT and CODE sections.
- "Models Hub" becomes "Model Hub" everywhere the user sees it (sidebar, page title, toasts, tooltips).
- Page title `Text to Speech` with a `TTS` tag; sub-tabs `Studio`, `Voices`, `Reading & playback`, `Dictation`, opening on Studio.
- Default export folder: `Path.Combine(AppSettings.DataRoot, "TTS_Output")`, created on first export.
- Default file name: `yyyy-MM-dd_HH-mm_<slug>`, where the slug is the text's first 4 words joined by `-`, keeping only `[A-Za-z0-9_-]`, cut to 32 characters, or `speech` when that leaves nothing.
- Never overwrite: `name.mp3` exists → `name (2).mp3`, then `(3)`…
- Quality options 128 / 192 / 320 kbps, default 192.
- Settings › Voice is removed from the Settings window. Every "Settings > Voice" the user can read becomes "Text to Speech" (see Task 4's list).
- Moved settings keep their behaviour. Do not rewrite their builders.
- Tests: the gates are a build, `--self-test` and a new narrow `--tts-smoke` (Task 2 creates it, modelled on `--webapp-smoke`: same off-screen, behind-other-windows startup in `App.xaml.cs`, a 3-minute timeout, and only this plan's checks in `MainWindow.TtsSmoke.cs`). The user does not want the full `--ui-smoke` run unless they ask, so never run it. Still keep its checks correct: where this spec changes the behaviour a `--ui-smoke` check pins (the sidebar order, Settings › Voice → TTS tab, separate Memory/Knowledge pages → one page), update that check, and add the same check to `--tts-smoke` so it actually runs. Never weaken a check.
- Builds go to `-o "Y:\Programs\Agent Setup\.scratch\selftest-bin"` (`bin\Release` may be locked by the user's running app).
- Commit to the branch named in your handoff with `git commit -F <file>`, ending the message with the `Co-Authored-By` line.

## Review Focus

1. Long text with Chatterbox (a 3,000-word paste): Speak must not freeze the window. Generation runs off the UI thread, and Stop or editing cancels it. Pinned in Task 5's smoke (cancel mid-generation leaves the Studio usable).
2. Export before anything was generated, or after the text was edited since: Export generates first (or uses the audio heard only when the text is unchanged). It never saves stale audio. Pinned in Task 5.
3. A chosen export folder that no longer exists, or can't be written to: a clear toast, nothing saved, no crash. Pinned in Task 1 (`ExportError`) and Task 5.
4. File names Windows rejects: `CON`, a trailing dot or space, `a/b`. `NameError` flags them and Export refuses. Pinned in Task 1.
5. Chatterbox not installed, or failing at load: the Studio reads with the voice's Kokoro stand-in and shows the same note chat shows. Pinned in Task 5's smoke with the Chatterbox seam failing.

---

### Task 1: `TtsStudio` logic and its setting

**Files:**
- Create: `launcher/AgentOrchestrator/TtsStudio.cs`
- Modify: `launcher/AgentOrchestrator/Models.cs` (add `TtsStudioSettings` and `AppSettings.TtsStudio`)
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (register `TtsStudio.SelfTest()` in the self-test list)

**Interfaces:**
- Produces (all `internal static` in `TtsStudio`):
  - `string DefaultName(string text, DateTime now)`
  - `string? NameError(string name)`: null when it's fine; otherwise the message the UI shows. Empty or whitespace-only names return null, because empty means the default.
  - `string DefaultFolder` → `Path.Combine(AppSettings.DataRoot, "TTS_Output")`
  - `string UniquePath(string folder, string name)` → full path ending `.mp3` that does not exist yet
  - `string? ExportError(string folder)`: null when the folder exists or can be created and written; otherwise a message
  - `void EncodeMp3(float[] samples, int rate, int kbps, string path)`: mono float → 16-bit PCM → MP3 via `MediaFoundationEncoder.EncodeToMp3(reader, path, kbps * 1000)`
  - `float[] Peaks(float[] samples, int bars)`: max |sample| per bar, 0..1, length `bars` (all zeros for empty input)
  - `IReadOnlyList<string> Recent(string folder, int count)`: newest `*.mp3` by write time, at most `count`; empty when the folder is missing
- Produces in `Models.cs`: `internal sealed class TtsStudioSettings { string Folder = ""; int Kbps = 192; bool OpenAfter; }` (`Folder` "" = default) and `public TtsStudioSettings TtsStudio { get; set; } = new();` on `AppSettings`.

- [ ] **Step 1: Write `TtsStudio.SelfTest()` with these checks (local `Check(bool, string)` as in `ApiKeys.SelfTest`), all in a temp folder deleted at the end**

```csharp
var now = new DateTime(2026, 11, 29, 9, 5, 0);
Check(DefaultName("The storm rolled in just after midnight.", now) == "2026-11-29_09-05_The-storm-rolled-in", "default name");
Check(DefaultName("  ", now) == "2026-11-29_09-05_speech" && DefaultName("¿¡ — …", now) == "2026-11-29_09-05_speech", "no usable words");
Check(DefaultName(new string('x', 80), now).Length == "2026-11-29_09-05_".Length + 32, "slug cut to 32");
Check(NameError("") is null && NameError("my take 2") is null, "fine names");
foreach (var bad in new[] { "a/b", "a:b", "what?", "CON", "nul", "trailing.", "trailing ", "a\"b" })
    Check(NameError(bad) is not null, $"bad name {bad}");
File.WriteAllBytes(Path.Combine(dir, "take.mp3"), []);
File.WriteAllBytes(Path.Combine(dir, "take (2).mp3"), []);
Check(UniquePath(dir, "take") == Path.Combine(dir, "take (3).mp3") && UniquePath(dir, "new") == Path.Combine(dir, "new.mp3"), "unique path");
Check(ExportError(dir) is null && ExportError(Path.Combine(dir, "made", "deeper")) is null, "creatable folder");
Check(ExportError(@"Q:\no\such\drive") is not null || !Directory.Exists(@"Q:\"), "unwritable folder");
var tone = Enumerable.Range(0, 24000 * 2).Select(i => (float)(0.5 * Math.Sin(i * 2 * Math.PI * 440 / 24000))).ToArray();
var mp3 = Path.Combine(dir, "tone.mp3");
EncodeMp3(tone, 24000, 192, mp3);
using (var r = new Mp3FileReader(mp3)) Check(Math.Abs(r.TotalTime.TotalSeconds - 2) < 0.15, "mp3 length");
var p = Peaks(tone, 90);
Check(p.Length == 90 && p.All(v => v is > 0.4f and <= 0.51f) && Peaks([], 10).All(v => v == 0), "peaks");
Check(Recent(dir, 2).Count == 2 && Path.GetFileName(Recent(dir, 2)[0]) == "tone.mp3" && Recent(Path.Combine(dir, "missing"), 5).Count == 0, "recent");
```

- [ ] **Step 2: Build and run the self-test; expect it to fail at compile (no `TtsStudio`)**

Run: `dotnet build launcher/AgentOrchestrator -c Debug -o .scratch/selftest-bin`, then `.scratch/selftest-bin/"Agent Orchestrator.exe" --self-test`
Expected: build error naming `TtsStudio` members.

- [ ] **Step 3: Implement the members listed under Interfaces in `TtsStudio.cs`, and the setting in `Models.cs`**

Reserved names for `NameError`: `CON PRN AUX NUL COM1–COM9 LPT1–LPT9`, case-insensitive, with or without an extension. Also flag `Path.GetInvalidFileNameChars()` and a trailing dot or space. `EncodeMp3` wraps the samples in a `RawSourceWaveStream` of 16-bit mono PCM at `rate` (clip to ±1). Call `MediaFoundationApi.Startup()` once.

- [ ] **Step 4: Build and run `--self-test`; expect exit 0**

- [ ] **Step 5: Commit** — `TtsStudio: default names, safe file names, unique paths, MP3 export, peaks and recent files, with a self-test`

---

### Task 2: Sidebar groups and the Model Hub rename

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.Sidebar.cs:79-93` (unified branch of `RefreshSidebarList`; add `SidebarGroup(string title)`)
- Modify: every user-visible "Models Hub" string (`grep -rn "Models Hub" launcher/AgentOrchestrator`), including the page title in `MainWindow.ModelHub.cs`
- Create: `launcher/AgentOrchestrator/MainWindow.TtsSmoke.cs`; Modify: `launcher/AgentOrchestrator/App.xaml.cs` (`--tts-smoke`)
- Modify: the full ui-smoke order checks, to the new order: `MainWindow.xaml.cs` ~2532-2533 (`const string top`), ~3186 and ~3247; `MainWindow.Search.cs` ~345; `MainWindow.ModelHub.cs` ~1700 and ~2404

**Interfaces:**
- Produces: `private FrameworkElement SidebarGroup(string title)`, a non-clickable `TextBlock` with `Tag = "GROUP:" + title`, 10.5 px SemiBold capitals in `Muted`, margin like the CHAT header's but lighter.
- Produces: sidebar `Tag`s (smokes find rows by these): `+New,+Search,GROUP:MODEL CONTROL,+Model Hub,+Model Settings,+Remote API,GROUP:CREATOR SUITE,+Images,+Text to Speech,GROUP:INTELLIGENCE LAB,+Skills,+Learning,+Memory & Knowledge,SECTION:CHAT,?,SECTION:CODE`.
- In this task, `+Text to Speech` calls `OpenTts("studio")` and `+Memory & Knowledge` calls `OpenMemoryKnowledge()`. Add both as stubs that open the existing Memory page and do nothing for TTS. Tasks 3 and 4 replace them.

- [ ] **Step 1: Add the `--tts-smoke` mode (`App.xaml.cs` beside `--webapp-smoke`; `internal async Task<bool> TtsSmoke()` in a new `MainWindow.TtsSmoke.cs`). Its first check: the sidebar's tags equal the list above. Change the `top` constant in the full smoke (~2533) to the same list. Run `--tts-smoke`; expect FAIL at that check**
- [ ] **Step 2: Rebuild the unified branch in that order with `SidebarGroup`, rename Models Hub, and update the other order checks to the same order**
- [ ] **Step 3: Build; run `--self-test` (exit 0) and `--tts-smoke` (exit 0)**
- [ ] **Step 4: Commit** — `Sidebar: Model Control, Creator Suite and Intelligence Lab groups; Models Hub is Model Hub`

---

### Task 3: One Memory & Knowledge page

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.LearningPages.cs` (`OpenLearning`, `RenderMemoryPage`, the Knowledge renderer, `LearningShow`)
- Modify: the smokes that open `+Memory` / `+Knowledge` (`MainWindow.xaml.cs` ~3239-3247 `LearningShows(...)`)

**Interfaces:**
- Produces: `private void OpenMemoryKnowledge()` → `OpenLearning("mk")`; page `Tag = "MemoryKnowledgePage"`.
- The page: title `Memory & Knowledge`, intro `What local models know about you, and what your feeds said. Used in chat with models on this PC only, never sent to hosted models.`, then two jump links (`Memory`, `Knowledge`) that `BringIntoView` their section. Then a `Memory` section (display font, 20) with all of today's Memory controls, then a `Knowledge` section with all of today's Knowledge controls.
- The renderers fill two section `StackPanel`s, `_memorySection` and `_knowledgeSection`, instead of calling `LearningShow`. A Memory change redraws only `_memorySection`, and a Knowledge change only `_knowledgeSection`, so the scroll position stays put. The guards `_learningPage != "memory"` / `"knowledge"` become `!= "mk"`.

- [ ] **Step 1: In `TtsSmoke` (and the full smoke's `LearningShows` steps), open `+Memory & Knowledge` and expect both "Never sent to hosted models" and the BBC feed on one page with `Tag == "MemoryKnowledgePage"`; run; expect FAIL**
- [ ] **Step 2: Implement as above. Keep the old Memory/Knowledge test hooks working through the new page**
- [ ] **Step 3: Add to `TtsSmoke`: add a memory item, then check the Knowledge feed rows are the same objects as before (only Memory redrew), and that the page's ScrollViewer offset didn't change**
- [ ] **Step 4: Build; `--self-test` and `--tts-smoke` exit 0**
- [ ] **Step 5: Commit** — `Memory & Knowledge: one page, Memory on top; each part redraws on its own`

---

### Task 4: The Text to Speech page takes over Settings › Voice

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.xaml`: add `<Grid x:Name="TtsView" Grid.Column="1" Visibility="Collapsed">` after `ImagesView` (~1379). Move the whole `StackPanel Tag="Voice"` content (~2260-2324) into it. Remove the Settings "Voice" nav `RadioButton` (~1952).
- Create: `launcher/AgentOrchestrator/MainWindow.TtsPage.cs` (`OpenTts`, `CloseTts`, sub-tab switching)
- Modify: every `Open*` page method that closes the others (`OpenLearning`, `OpenImages`, `OpenSkills`, `OpenModelHub`, `OpenRemoteApi`, `OpenWorkerTab`, `ShowView`): add `CloseTts()`, and add theirs to `OpenTts`
- Modify: the user-visible "Settings > Voice" strings → "Text to Speech": `MainWindow.Dictation.cs:94,148`, `MainWindow.Call.cs:91`, `MainWindow.SpeakOut.cs:83`, `MainWindow.WebVoice.cs:15,131` (→ "on the PC (Text to Speech)"), `Chatterbox.cs:352`. Update comments mentioning it in passing. README's Voice section too.
- Modify: `MainWindow.Dictation.cs:95`: `OpenSettings(VoiceDownloadButton)` → `OpenTts("dictation")`. Its smoke (~283-286) now checks that `TtsView` is visible on the Dictation sub-tab and that the toast reads "Download the speech model in Text to Speech".

**Interfaces:**
- Produces: `private void OpenTts(string tab = "studio")` (tabs `"studio" | "voices" | "reading" | "dictation"`), `private void CloseTts()`, `private string _ttsTab`.
- Layout: header (title `Text to Speech` in DisplayFont 26 + a bordered `TTS` tag; intro `Write something and hear it in your voices, and set how replies and calls are read.`). Then a tab strip in the concept's style (muted text, the active tab underlined with the accent). Then four panels in a ScrollViewer, MaxWidth 860 for the settings panels:
  - **Voices**: the existing `VoiceViewKokoro`/`VoiceViewChatterbox` switch, `KokoroSettings`, `ChatterboxSettings`.
  - **Reading & playback**: the `Speech output` block (`EngineKokoro`/`EngineChatterbox`, `SpeakOutHint`, `SpeakOutPanel`).
  - **Dictation**: the `Speech model` block (`VoiceDownloadButton`, `VoiceStatus`) and the microphone block (`MicrophoneBox`). The hint becomes `The microphone dictation and calls listen to. …`.
  - **Studio**: an empty `StackPanel x:Name="TtsStudioPanel"` (Task 5 fills it).
- Keep every moved control's `x:Name`. Anything that checked "is the Settings Voice page visible" now checks `TtsView` and `_ttsTab`.

- [ ] **Step 1: Update the full smoke's dictation check as above (not run), and add to `TtsSmoke`: the same dictation check, then click `+Text to Speech`, expect `TtsView` visible on Studio; click each sub-tab and expect `VoiceDownloadButton` under Dictation, `EngineKokoro` under Reading & playback, `KokoroSettings` under Voices; the Settings window has no "Voice" tab. Run; expect FAIL**
- [ ] **Step 2: Move the XAML, add `MainWindow.TtsPage.cs`, wire the Open/Close pairs, and update the strings**
- [ ] **Step 3: Build; `--self-test` and `--tts-smoke` exit 0. In the full smoke, update only how the earlier voice checks (Kokoro builds, Chatterbox voices, speak-out) reach the controls; their assertions stay as they are**
- [ ] **Step 4: Commit** — `Text to Speech page: Voices, Reading & playback and Dictation move out of Settings`

---

### Task 5: The Studio

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.TtsStudio.cs`
- Modify: `MainWindow.TtsPage.cs` (build the Studio into `TtsStudioPanel` the first time it shows)
- Modify: `MainWindow.TtsSmoke.cs` (a Studio step)

**Interfaces:**
- Consumes: Task 1's `TtsStudio.*` and `AppSettings.TtsStudio`. Also `SpeechText.Sentences`, `VoiceReader(voice, kokoro, chatterbox).Read(sentence, speed, ct)` (Kokoro and Chatterbox with stand-in fallback and `Note`), `SpeechPlayer.OutputDevice(TtsSettings)`, `ChatterboxVoice`, `Tts.Rate`.
- Produces test seams: `internal Func<string, VoiceChoice, float, CancellationToken, float[]>? _studioKokoro` and `internal ChatterboxSeam? _studioChatterbox` (null = the real engines). Also `Task StudioSpeakAsync()`, `void StudioStop()`, `Task<string?> StudioExportAsync()` (the saved path, or null with a toast).

Layout, as in the concept: left column (composer, status line, player, Export MP3 card) and a right column 300 wide
(Voice card, Recent exports). They stack under each other below 1100 px of page width.

- **Composer**: multi-line `TextBox`, the count line `N words · N characters · ≈ m:ss` (2.6 words/second ÷ speed), `Open text file` (.txt/.md, UTF-8, read into the box), `Clear`, `Speak` (accent button; Ctrl+Enter in the box).
- **Voice card**: Kokoro/Chatterbox switch, a voice list for that engine (Kokoro: `Tts` voices plus custom blends; Chatterbox: `AppSettings.ChatterboxVoices`), sliders from the chosen voice (Kokoro: Speed 0.5–2 from `TtsSettings.Speed`; Chatterbox: Exaggeration 0.25–2, Cfg / pace 0–1, Temperature 0.05–2 from that voice), `Reset to the voice's settings`, and `Save to this voice` (Chatterbox: writes the three values to that `ChatterboxVoice`) / `Save as the reading speed` (Kokoro: writes `TtsSettings.Speed`). Each save goes through the app's settings save, with a toast. Below: `Make a new Chatterbox voice, blend Kokoro voices or download builds under Voices.` with "Voices" opening that sub-tab. Starts on the engine and voice in `TtsSettings`.
- **Speak**: splits with `SpeechText.Sentences(text)` (the raw text, not `ForSpeech`: this is prose the user typed). It synthesises one sentence at a time on a background task with a `CancellationTokenSource`. It plays each one as soon as it's ready through a `WaveOutEvent` on `OutputDevice(TtsSettings)`, adds `TtsSettings.SentencePauseMs` of silence between sentences, applies `TtsSettings.Volume`, and appends to one `List<float>` take. Status line: `Generating sentence i of n with <voice>…`, then `Ready: m:ss of speech.`. While it reads, the box turns read-only and the current sentence is highlighted (selection, or a highlighted run in an overlay; builder's call). Clicking the box or Stop cancels generation and playback and makes the box editable again. A Chatterbox fallback shows `VoiceReader.Note` as the same toast chat shows.
- **Player**: play/pause, a waveform of `TtsStudio.Peaks(take, 90)` bars that seeks on click, and `m:ss / m:ss`.
- **Export MP3**: file name box pre-filled with `DefaultName(text, DateTime.Now)` and updated as the text changes, until the user types their own (empty → default again), with `.mp3` after it and the `NameError` message under it. Folder box (`AppSettings.TtsStudio.Folder`, or `DefaultFolder` when empty), `Browse…` (`Microsoft.Win32.OpenFolderDialog`, saved), `Use the default folder`. Quality 128/192/320 (saved). After saving: `Stay here` / `Open the folder` (saved). A line showing the full path it will write. `Export MP3` checks `ExportError` and `NameError`. If the take is missing, or the text changed since it was made, it generates first. Then `UniquePath` and `EncodeMp3` on a background thread, a toast `Saved <file>.mp3`, and Recent refreshes.
- **Recent exports**: `TtsStudio.Recent(folder, 5)` rows (name, length, a play button), plus `Open folder` (Explorer).
- The Studio never blocks chat read-aloud or calls. When either starts, or the page closes, the Studio's playback stops. The take is kept, so Play resumes it.

- [ ] **Step 1: Write the Studio step in `TtsSmoke`, with `_studioKokoro` returning 0.2 s of tone per sentence and the data folder redirected as the smoke already does:**
  - type 3 sentences, `StudioSpeakAsync`, and expect the take ≈ 3×0.2 s plus 2 pauses, and the status to start with `Ready:`;
  - `StudioExportAsync` twice with the default name: two files, the second ending ` (2).mp3`, both in `<data>\TTS_Output`, and Recent showing 2;
  - name `a/b`: Export refuses with the `NameError` text and saves nothing;
  - edit the text after speaking, then Export: it generates again first (the stub's call count goes up);
  - `StudioStop` mid-generation (a stub that blocks until cancelled): the box is editable within 1 s and the status is not `Generating…`;
  - Chatterbox chosen with `_studioChatterbox` throwing: it reads with the stand-in and the `Note` toast shows;
  - folder set to a path under a file (not a folder): Export refuses with the `ExportError` text.
  Run; expect FAIL.
- [ ] **Step 2: Implement the Studio as above**
- [ ] **Step 3: Build; `--self-test` and `--tts-smoke` exit 0**
- [ ] **Step 4: Manual check for the reviewer: open the page in each theme (Graphite, Dark Parchment, Parchment, OLED, Gold, Glass) and compare with `docs/concepts/tts-tab-concept.html`**
- [ ] **Step 5: Commit** — `Text to Speech Studio: type, hear it in your voices, export MP3s`
