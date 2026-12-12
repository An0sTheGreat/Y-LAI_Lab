# Screenshots

The phone and iPad pictures in `docs/images/` (`phone-*.png`, `ipad-*.png`) come from here. Windows, Node 22+, Microsoft Edge
(set `EDGE` to its path if it is not in the default place). Run from the repository root:

    dotnet build launcher/AgentOrchestrator
    node tools/screenshots/shoot.mjs "launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Y-LAI Lab.exe" .scratch/raw
    node tools/screenshots/frame.mjs .scratch/raw docs/images

- `shoot.mjs` starts the app with `--webapp-dev 48761` (its own sample conversations in a temp folder under `.scratch/`, never
  your profile) and headless Edge on CDP port 9333, takes the raw screens, then stops both and deletes its scratch folder.
  The API answers are rewritten on the way to the page: demo PCs (Studio-PC, Laptop, Media-PC), the account `you@example.com`,
  the tailnet `lab.example.ts.net`, made-up System monitoring numbers and a fake Strata state (Strata is never asked or started).
  This PC's name, user name and home folder are swapped out of every answer and out of the page text.
- `frame.mjs` puts each raw screen in `phone-frame.html` (390x844 phone) or `ipad-frame.html` (iPad Pro 13", 1376x1032) on the
  same dark background, at 2x, into the output folder.
- Look at every picture before committing it: no real PC names, accounts, tailnets or paths.

`seed-desktop.py` (the same arguments) also writes a `PROJECT.md` and a sibling `landing-page` folder without one, for the Code view's
start screens.

`seed.py <data folder> <project folder> <engine folder>` seeds a sample data folder (chats, a Code project, memory, knowledge,
skills, pictures) for the desktop app's `--screenshots <folder>` mode; it needs Pillow and imports the engine's `memory` and
`knowledge`. Point `AGENT_ORCHESTRATOR_DATA` at the seeded folder when you run `--screenshots`.

The desktop pictures show folder paths (the status bar, the Basalt models folder beside the data folder), so seed into a neutral drive letter, never a path under your own folders:

    subst P: <empty scratch folder>
    python tools/screenshots/seed-desktop.py P:\data P:\Projects\weather-app engine
    (AGENT_ORCHESTRATOR_DATA=P:\data) "Y-LAI Lab.exe" --screenshots P:\out
    subst P: /d

The screens each tool writes (`.png`):

- `frame.mjs`: `phone-chats`, `phone-chat`, `phone-drawer`, `phone-strata`, `phone-system`, `phone-code`, `phone-settings`,
  `phone-model-settings`, `phone-memory`, `phone-landscape-chat`, `phone-landscape-code`, `phone-hero` (upright and sideways), `ipad-hero`, `ipad-landscape-code`,
  `ipad-portrait-chat`, `ipad-model-settings`, and `hero` (desktop, iPad and phone together) when the raw folder also holds the desktop's `hero-desktop.png`.
- `--screenshots`: `chat-<theme>` (Graphite, ParchmentDark, Parchment, Oled, Glass, Gold), `todo-card`, `todo-card-collapsed`,
  `code`, `project`, `project-start`, `workers`, `start-with`, `start-with-basalt`, `start-with-strata`, `search`, `voice`,
  `images`, `hero-desktop`, `model-hub`, `memory`, `knowledge`, `skills`, `remote-api`, `tts` and `system-monitor`.

Ports 48761, 9333 and 9334 must be free.
