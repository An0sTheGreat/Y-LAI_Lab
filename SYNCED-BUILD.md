# Synced build: Local, Synced and Remote modes

Status as of 2026-12-09: design approved by the owner (2026-12-04). Approach chosen: **1, one sync system run by the primary PC**.
This document is the reference for the whole build. **Steps 1-3 are built and published** (section 13): records and
`POST /share/sync`, the Local | Synced switch with its profiles, the primary badge and sync indicator, and settings, workers,
presets, memory, skills, Knowledge feeds and the profile syncing through records. **Step 5, Remote mode, is built**
(plan `docs/superpowers/plans/2026-12-09-remote-mode.md`). **Steps 4 and 6 are open**: synced inference routing as a whole,
and the phone's Local/Synced picker (the phone lists and switches PCs only). Plans: `docs/superpowers/plans/2026-12-04-synced-build-part1.md`
(steps 1-2) and `2026-12-04-synced-build-step3.md`. For what the app does today, see the README.

## 1. Why

Today every PC of the owner's syncs a few things, each its own way (memory, skills, Knowledge feeds, profile, presets on
connect), shares a few others (models, Strata start/stop), and never syncs the rest (workers, most settings). Nothing shows
what synced, when, or from where, and settings quietly differ between PCs (sharing found switched off, "Flash Next Fast"
reappearing, presets that look selectable but change nothing). The user cannot tell what is in sync.

The goal is to feel like signing in to ChatGPT or Claude on any device: the same setup everywhere, edits anywhere reach
every device, and it is always obvious which device is the primary and what state sync is in.

## 2. The three modes

A **mode switch** sits at the top right of the left menu (where the old Chat/Code switch was): **Local | Synced | Remote**.
Every non-primary device has it; the primary shows its role instead (section 4).

| | Local | Synced | Remote |
|---|---|---|---|
| Models, presets, workers, settings | this device's own (the **Local profile**) | the primary's (the **Synced profile**) | the primary's (the same Synced profile) |
| Model inference (chat models, image models, Strata) | this device | the primary | the primary |
| Files, commands, browser, computer use | this device | **this device** | the primary |
| Where new chats are stored and run | this device | this device | the primary |
| Chats listed in the sidebar | this device's | this device's | **only the primary's** |
| Edits to settings, workers, presets... | stay on this device | go to the primary, then to every device | go to the primary, then to every device |

- Switching to **Local** swaps in the whole Local profile at once: its models, workers, presets and settings replace the
  Synced ones. Switching back to Synced or Remote swaps the Synced profile back in. Nothing is lost either way; each profile
  keeps its own state.
- Synced and Remote share one profile because both use the primary.
- Remote connects to the primary only (not to any other device).

## 3. Goals

1. One sync system: the primary holds the master copy of everything in the Synced profile; devices pull changes and push
   their edits; every synced thing goes through it.
2. Everything syncs, except the short device-only list (section 6).
3. The mode switch applies all of section 2 in one click.
4. Always visible: which device is the primary, which mode this device is in, and the sync state.
5. Remote mode: work inside the primary from another device, with its chats, files and tools.
6. The phone/tablet web app lets the user pick (1) the device to work on, as today's PC list does, and (2) that device's
   mode, **Local** or **Synced** (section 9a).

## 4. The primary

- Exactly one device per Tailscale account is the primary: the one that shares its models (today's Share models switch,
  renamed **This PC is the primary**). Others find it automatically, as today (MainWindow.Tailnet.cs pairing).
- Labelled everywhere it matters: a ★ and "primary" beside its name in the left menu header, the sync indicator, Settings >
  Connections, the phone's PC list and the System Monitoring tab.
- On the primary itself the mode switch is replaced by a "★ Primary" badge: its current setup *is* the Synced profile's
  master copy. The primary has no separate Local profile while it is primary - *my call*.
- **Changing the primary (the owner: option A).** If a second device turns on "primary" while one exists, it is asked to
  confirm. Then: (1) the old primary's Synced profile is copied to the new primary; (2) the new primary's own setup is kept
  as its Local profile; (3) the new primary becomes the master and the old one steps down to an ordinary device in Synced
  mode; its devices re-point within a minute. Nothing synced so far is lost.
- **Primary offline (the owner: option A).** A device in Synced or Remote mode whose primary does not answer shows a banner,
  "HOME-PC (primary) is offline", with a **Switch to Local** button. Chats that need the primary wait until it is back or the
  user switches. Nothing switches by itself; the chosen mode never changes behind the user's back.

## 5. The sync system

### 5.1 Records
Everything synced is a **record**: `kind` (worker, model-preset, worker-preset, setting, skill, memory-item, feed, profile,
strata-settings, image-settings...), `id`, `version`, `changed` (time + device), `deleted` (tombstone), `payload` (JSON).

Granularity - *my call*: **one record per setting key** (so two devices editing different settings never overwrite each
other); one record per worker, per preset, per skill, per memory item, per feed.

Device-bound parts of a synced record - *my call*: synced workers use the primary's models, so local model paths do not
apply; an API-key reference the device cannot satisfy shows "key missing on this device" on the worker; project folders
are device-only and never part of a record.

### 5.2 Exchange
- One endpoint on the primary over the existing share listener (Tailscale address, share key): `POST /share/sync` with the
  device's changes since its last sync; the answer is the primary's changes since then.
- **Newest change wins** per record, using the timestamps memory sync already uses (with its clock-skew guard).
- A device syncs at start, every minute, right after any local edit to a synced record, and when the user opens a page that
  shows synced things.
- **Offline**: if the primary does not answer, edits are kept in the device's outbox and pushed on reconnect (newest wins);
  the indicator says so.

### 5.3 What moves over
Today's separate syncs fold into this one and are removed: memory (`/share/memory`), skills (`/share/skills`), feeds
(`/share/feeds`), profile/usage (`/share/profile`, `/share/usage`), presets (`/share/presets` and Connect's copy).
Model sharing (`/share/load`, models.ini) and Strata (`/share/strata`) stay as they are: they are inference, not records,
but their saved options become records too, so they show in sync state.

Rollout - *my call*: the old endpoints keep working for one release beside `/share/sync`, and the sync protocol carries a
version number, so a PC that updates later still syncs; they are removed in the release after. As of 2026-12-07 the primary
still serves `/share/memory`, `/share/skills`, `/share/feeds`, `/share/profile`, `/share/usage` and `/share/presets` for older
PCs; devices no longer call them once the primary answers `/share/sync`. Removing them is still to do.

## 6. What syncs and what stays on the device

**Synced profile (every device, master on the primary):** custom workers and the built-in roles' options, model presets,
worker presets, Settings (General, Appearance/themes/accents, Ponytail, chat options, Image Gen chat settings incl. Auto
Aspect, Research/Search defaults, Strata choices), skills (user-added) and their on/off and favourites, memory, Knowledge
feeds and their schedule, profile name/picture and usage, Model Settings saved for shared models (the load options).

**Device only (never synced):**
- API keys (encrypted per Windows user; they cannot move safely). Each device keeps its own; the Synced profile marks which
  keys a worker needs so a missing one is shown, not silently broken.
- Paths and hardware: models folder, project folders, browser profile, window size/position, which GPU.
- Conversations (they live on the device that ran them; section 7).
- Connection details: the primary's address and share key, Tailscale identity.

**Local profile (Local mode only):** this device's own workers, presets, models and settings, exactly as today's app keeps
them. The first time a device joins, its current setup becomes its Local profile and the Synced profile is filled from the
primary.

## 7. Chats

- A conversation is stored only on the device where it ran. Two devices never write the same conversation file.
- **Local / Synced:** the sidebar lists this device's chats (Chat, Code, Projects as today).
- **Remote:** the sidebar lists only the primary's chats; opening or starting one runs it on the primary, shown here
  through the same connection the phone uses.
- Remote mode reuses the remote chats design (`docs/superpowers/specs/2026-12-01-remote-chats-design.md`), with these
  changes: it targets the primary only, and it replaces the list instead of mixing PCs with tags.

## 8. How Synced mode runs inference on the primary

- Workers in the Synced profile point at the primary's shared models (as "Run on the primary PC" does today); their load
  options are the primary's (`/share/load`).
- Image generation uses the primary's image models (today's shared image path).
- Strata is the primary's (today's `/share/strata`).
- Tools (files, commands, browser, computer use) run on this device, in this device's folders.
- Text-to-speech and dictation stay on the device, in Synced and in Remote mode (they need its speakers and microphone) -
  *my call*.

## 9. What the user sees

```
 ┌───────────────────────────────────────┐
 │ Y-LAI Lab        [Local|Synced|Remote] │
 │ ★ HOME-PC · primary   ● Synced · 1m ago│
 │ + New chat                             │
 │ CHAT ▸   CODE ▸   PROJECTS ▸           │
 └───────────────────────────────────────┘
```

- **Sync indicator** under the switch: "Synced · just now", "Syncing…", "Primary offline · 3 changes waiting",
  "Local mode · not syncing". A click opens a small panel: last sync, what changed, the primary's name, a Sync now button.
- **Settings and Model Settings** in Synced/Remote show a line at the top: "Synced from HOME-PC (primary): changes here
  reach every device." Device-only settings carry a "This device only" chip.
- **Mode switch** asks once before the first switch to Local ("Your synced setup is kept; Local uses this device's own").
- **Remote mode** shows the remote chats header strip: "Running on HOME-PC: files and tools are that PC's".

## 9a. The phone and tablet

- **Device:** chosen from the PC list, as today. The work (files, commands, chats) happens on that device; the phone is
  a screen for it.
- **Mode for that device:** a **Local | Synced** choice beside the device's name.
  - Local: that device's own models, presets and settings.
  - Synced: the primary's models, presets and settings; the model runs on the primary, the work on the connected device.
  - No Remote choice: picking the primary as the device already means everything runs there.
- The choice is **that device's mode** - the same switch as on its own screen, so changing it from the phone changes it at
  the PC too and both always show where things run - *my call*.
- The phone also shows the ★ primary label in its PC list and header, and the sync state.
- Settings, workers and presets edited from the phone follow the device's mode: in Synced they are synced records (they
  reach every device); in Local they stay on that device.

## 10. Non-goals

- More than one primary per account, or syncing between two different accounts.
- Syncing API keys, model files or image files themselves (models stay on the primary; Local mode uses this device's own).
- Moving a conversation from one device to another.
- Running several chats at once on one device (separate item, not part of this build).
- Anything outside the user's own Tailscale account.

## 11. Anti-goals (failure even if it works)

- The user unsure what is synced, where something runs, or which device is the primary.
- A setting changing on a device without the indicator showing a sync.
- Two devices writing the same conversation, or a sync silently dropping an edit.
- Local mode losing the device's own setup, or Synced mode overwriting it.
- New open ports or listeners beyond today's share listener and the phone app.

## 12. Constraints

- Tailscale only; the existing share key and listener (ImagePort 8782) carry the sync.
- Claude's sandbox: launch/quit/edit the app's data only via WMI-created processes (see memory notes) when testing.
- Data safety first, as in the memory-sync review: smokes run on their own scratch stores, never the real data; schema
  changes have a migration with a lock; a damaged or unreadable sync state never wipes local data.
- The engine (Python) reads `config.json`; workers synced as records must still write that file on each device.

## 13. Build order (for the plan)

Each step leaves the app working and publishable - *my call*. Status as of 2026-12-07 is marked on each step.

1. **DONE.** **Records and the sync endpoint**: record store on every device, `POST /share/sync`, newest-wins merge, outbox,
   tests and a two-store smoke.
2. **DONE.** **Profiles and the mode switch** (Local | Synced; Remote came in step 5): Local and Synced profiles (settings, workers, presets split by profile), the switch,
   first-join migration, the primary label, the sync indicator and panel.
3. **DONE** (old endpoints still served, see 5.3). **Move the existing syncs onto records**: presets, workers, settings, then memory, skills, feeds, profile; remove the old
   endpoints once nothing uses them.
4. **OPEN** (the pieces that exist, models, images and Strata shared from the primary, predate this build). **Synced inference routing**: workers, images and Strata on the primary; tools stay local; device-only list enforced.
5. **DONE (2026-12-09).** **Remote mode**: the remote chats design narrowed to the primary, the primary's chat list, the header strip.
6. **OPEN, not started** (the phone has no mode picker; only the Phone app additions in `docs/phone-app.md` exist). **Phone/tablet**: the device picker plus that device's Local/Synced choice (9a), primary label, sync state, any web
   endpoints the new records replace.

## 14. Left to the builder

Record storage format (SQLite or JSON), batching and paging of `/share/sync`, the exact indicator wording within the
section 9 states, the order inside each build step, and the migration mechanics, provided the data-safety constraints hold.

## 15. Decisions log

- 2026-12-04, the owner: approach 1 (one sync system run by the primary).
- The owner: Synced = inference on the primary, work (files, tools) on the device; Remote = everything on the primary.
- The owner: Local/Synced list only this device's chats; Remote lists only the primary's.
- The owner: primary offline -> banner with Switch to Local, nothing automatic (option A).
- The owner: changing the primary -> old Synced profile copied over first, new primary's own setup kept as Local (option A).
- The owner: the phone picks the device to work on, and that device's mode (Local or Synced).
- My calls (the owner may overrule): the phone's mode choice is the device's own mode (shared with its screen); record per setting key; old endpoints kept one release with a protocol version; each
  build step shippable; TTS/dictation stay on the device; primary has no Local profile while primary; device-bound parts
  of records as in 5.1.
- 2026-12-04, my call: Local mode keeps its own memory, skills and Knowledge feeds (swapped with the profile), so Local edits never reach the primary.
- 2026-12-04, my call: knowledge.db (fetched articles) is shared by both modes; only feeds.json, memory and skills are per mode.
