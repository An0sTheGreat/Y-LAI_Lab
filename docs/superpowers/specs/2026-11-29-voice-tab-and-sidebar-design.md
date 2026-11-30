# Voice tab and sidebar regrouping: design

Approved concept: `docs/concepts/tts-tab-concept.html` (interactive mock, all themes).

## Intent

The user wants a fast way to turn typed text into speech with the voices they already set up in Settings › Voice
(Kokoro voices, and Chatterbox voices with their cloned clips and settings), and save the result as an MP3. They
also want the sidebar regrouped under headers so the growing list of tabs reads as a pro tool.

## Goals

1. **Sidebar order and headers** (the unified build, `RefreshSidebarList`, `AppSettings.Unified`):
   - New, Search (no header)
   - **MODEL CONTROL**: Model Hub (renamed from "Models Hub" everywhere the user sees it), Model Settings, Remote API
   - **CREATOR SUITE**: Images, Voice
   - **INTELLIGENCE LAB**: Skills, Learning, Memory & Knowledge
   - then the CHAT and CODE sections as today.
   Group headers are small muted capitals, lighter than CHAT/CODE, with no + or folder buttons. They can't be clicked.
2. **Memory & Knowledge**: one sidebar entry and one page. Memory comes first (as today: type + text + Add, item list with
   Edit/Delete), then Knowledge (feeds, Add URL, Fetch now, searchable claims, More). Links at the top jump to either
   part. Each part behaves as it does today.
3. **Voice tab** (new page):
   - A text box (type or paste; Open text file loads .txt/.md), word/character count and an estimated length.
   - Voice panel: a Kokoro / Chatterbox switch and a list of the user's voices for that engine. Sliders start at the
     voice's saved settings: Speed for Kokoro; Exaggeration, CFG and Temperature for Chatterbox (Turbo ignores the
     first two, as today). "Reset to the voice's settings" and "Save to this voice" (writes to the same settings
     Settings › Voice uses). Kokoro has one speed shared by every Kokoro voice (`TtsSettings.Speed`), so for Kokoro the
     button reads "Save as the reading speed".
   - **Speak** (Ctrl+Enter) generates sentence by sentence and shows progress. The first sentence plays as soon as it's
     ready, on the speaker chosen in Settings › Voice, and the sentence being read is highlighted. Clicking the text
     goes back to editing.
   - Player: play/pause, a waveform you can click to seek, and the time.
   - **Export MP3**:
     - File name: defaults to `YYYY-MM-DD_HH-MM_<first words of the text>` (up to 4 words, at most 32 safe
       characters; `speech` when there's no usable word). Users can type their own. Characters Windows forbids are
       flagged before saving. An empty name means the default.
     - Folder: defaults to `%APPDATA%\Agent Orchestrator\TTS_Output`. Browse… opens the folder picker, the choice is
       remembered, and "Use the default folder" resets it.
     - Quality: 128 / 192 (default) / 320 kbps. After saving: stay, or open the folder.
     - A name that already exists gets ` (2)`, ` (3)` and so on, never an overwrite.
   - Recent exports: the newest five MP3s in the chosen folder, each with play, plus "Open folder".

## Non-goals

- No new voices, cloning or Kokoro downloads here: Settings › Voice keeps that, and the Voice tab links to it.
- No WAV/OGG export, no batch files, no SSML.
- The phone web app's menu is unchanged in this pass.
- The non-unified (Chat/Code switch) sidebar is unchanged apart from the Model Hub rename.

## Anti-goals

- Audio never leaves the PC: no hosted text-to-speech.
- Exporting must never overwrite an existing file without asking.
- The Voice tab must not stop chat or calls from speaking. While it generates, chat read-aloud waits, as two
  read-alouds do today.

## Constraints

- Uses the existing engines: `Tts.Synthesize(text, VoiceChoice, speed)` and `Chatterbox.Synthesize(text, voice)`. Both
  return 24 kHz mono float samples.
- MP3 encoding uses NAudio's `MediaFoundationEncoder` (the Windows MP3 encoder; NAudio is already a dependency). No
  new packages and no downloads.
- The ui-smoke sidebar checks that assert the old order (`MainWindow.xaml.cs` near 2533 and 3186,
  `MainWindow.Search.cs` 345, `MainWindow.ModelHub.cs` 1700) are updated to the new specified order. That's the
  behaviour changing, not a weakened test. The separate Memory/Knowledge checks become checks of the merged page.
- Themed through the existing DynamicResources only, so every theme and accent works.

## Approaches

- **Encoding: Windows MP3 encoder through NAudio (picked)** vs bundling LAME. The Windows encoder ships with Windows 10
  and 11, needs nothing new and handles 128–320 kbps. LAME would add a native DLL and a licence for no gain here.
- **Generation: sentence by sentence, playing as it goes (picked)** vs generating everything, then playing. Chatterbox
  is slow on long text, so playing the first sentence early makes the tab feel responsive. The export joins the same
  samples, so what you hear is what you save.
- **Memory & Knowledge: one scrolling page (picked)** vs two tabs inside one page. Scrolling keeps both visible and
  needs no new controls. The jump links cover long Memory lists.

## Left to the builder

- Icons for Voice and Memory & Knowledge (Segoe Fluent glyphs in the app's style).
- How the waveform is drawn (peaks per bar from the samples).
- Where the Voice tab's folder and quality settings are saved (alongside `TtsSettings` is fine).
