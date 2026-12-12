# Phone app

Use Y-LAI Lab (formerly Agent Orchestrator) from your phone or iPad, over Tailscale. It is a web app that opens in the browser and can sit on the home screen like an app. Your chats keep running on the PC.

## What you need

- Tailscale on the phone and on each PC, signed in to the same Tailscale account.
- HTTPS certificates and Serve turned on for your tailnet. If either is off, the line under the switch in Settings shows Tailscale's own message, with a link to enable it when Tailscale gives one.
- The desktop app running on each PC. **Settings > General > Startup > Start with Windows** keeps it running in the tray.

## Turn it on

1. On the PC, open **Settings > Connections** and switch on **Phone app over Tailscale**.
2. The address appears (`https://<this PC>.<your tailnet>.ts.net/`) with a **Copy** button and a QR code. Open it on the phone.

## Add it to the home screen

Open the address in the phone's browser, then use the browser's menu: **Add to Home screen** (Android) or **Share > Add to Home Screen** (iPhone). It then opens full screen with its own icon.

## Switch PCs

The PC's name at the top of the left panel is the switcher, with ★ for the primary PC. Tap it to list your PCs that have the app on, with a dot for online, and pick one to switch to it in place. The phone picks which PC to talk to. Whether that PC is Local, Synced or Remote is set on the PC itself.

The pencil beside a PC renames it on this phone or iPad only. Enter (or tapping away) keeps the name, Escape cancels, and a blank name goes back to the PC's own. A renamed PC shows its own name in small type under the new one.

## Offline

The app itself is cached on the phone, so it still opens when the PC cannot be reached. A banner says so and lists your other PCs, so you can switch to one that answers.

## What the phone does to the desktop

The desktop follows the phone: opening a conversation or sending a message on the phone opens that conversation in the PC's window too. The phone never shows the window or brings it to the front. A window hidden in the tray stays hidden, a minimized one stays minimized, and one behind other windows stays behind.

## Security

- Only your own Tailscale login can open it. The PC checks the login Tailscale adds to each request and refuses anyone else; a phone signed in to another account sees a page saying so.
- An optional password or 4-8 digit PIN, set on the PC in **Settings > Security**. With it on, the app asks for it, stays signed in through a refresh, and asks again after an hour of not using it. Full access can be changed from the app only while the sign-in is on.
- The API accepts calls only from the app's own page and from the pages of your own PCs (this is how switching PCs works). A page on any other site is refused.
- It is not exposed to the internet: the app listens on `127.0.0.1` only, and Tailscale Serve publishes it on your tailnet.

## What it has

- **Left panel**, laid out like the desktop's sidebar: the PC switcher, New chat and Search, the menu sections, then your conversations under **Chat**, **Code** and **Projects** (each section folds, and a dot marks a chat that is replying). The foot shows the profile set on the PC (its name and picture, the same on every PC of your account), your lifetime tokens and the Settings cog. Tap your name for your Profile: picture, name, OpenRouter credit, usage, a year of token activity and your PCs. The app opens to a new, empty chat. Long-press a conversation to delete it; the ⋯ menu in an open chat renames, moves or archives it.
- **Chat**: tools per message (Web search, Research, Tools, Vision), effort, which worker to send to, skills for the turn, and pictures in replies (tap any picture for full screen). Type while a reply runs and the message steers it; **Send now** on a queued message interrupts with it. The globe beside the thinking toggle opens the model's Browser. Close and reopen the app mid-reply and it shows all the thinking and work so far.
- **Message box**: on a phone the camera, mic and send sit beside the text, and the options button (sliders), the worker, Vision and Effort sit under it. On an iPad or a computer every control sits on one line with the mic and send, and a new chat's box is centred in landscape. The options button opens attachments (Photos, plus Camera on an iPad), Web search, Research, Tools, Vision and the image settings; on a phone, Research is only there. Attached photos show as thumbnails, and a photo taken with the phone upright stays upright. Your sent message shows only what you typed, with its photos underneath.
- **Files, Browser and Terminal** for chats as well as Code: in the ⋯ menu as a sheet, or a column beside the chat in landscape. With **Full access** on, a chat's Files browses your home folder and every drive (never System32, `.git` folders or `api_key.txt`). Files is an Explorer-style browser: Details, List and Thumbnails views, rename, move, copy, delete to the Recycle Bin, edit text files, upload by dragging files in, and download. On a large screen the terminal is a real terminal window: type straight into it, with colours and history.
- **Code**: the run strip, TODO, the live run, files and diffs, PROJECT.md, extra folders, the terminal and the model's browser.
- **Images**: with Auto Aspect, steps and a Turbo LoRA switch. On an iPad or a computer it is laid out like the desktop's page: the settings on the left (the prompt fills the height, and Steps and Guidance have sliders), the picture large on the right with **100%**, **Fit** and **Full size**, and the gallery as a strip underneath. Upright, the picture, the gallery and the settings stack.
- **Skills**.
- **Menu sections** in the left panel: Model Settings, Remote API, **Unload all models**, **Start/Stop Strata** and **Start/Stop Basalt**; Images; Skills, **Memory** (add, edit, delete, Turn off / Turn on, and the Use memory in chats switch), **Knowledge** (feeds, Fetch now, claims) and System Monitoring (this PC and your others).
- **Strata and Basalt sheets**: the same as the PC's popovers. Pick, save and delete presets, set Context and every Engine setting. Starting either picks its worker in Chat and Code. Both start on the primary PC. On a PC connected to a primary, saving or deleting a preset is refused: the presets are the primary's, so change them there.
- **Settings**: General, Appearance, Models, Agents (each worker's model settings, presets and the GPU estimate), Remote API, Plugins, Voice, Usage & tokens and About.
- **Tandem**: Settings > Agents has the Tandem (Lead + Partner) workflow with Automatic swaps under it. In Tandem the options menu's Send to shows **Lead** and **Partner** columns of agents, with Next message: Partner. Each agent's model page works like the PC's Model Settings: a presets bar with Revert and Save, **Start with Basalt** or **Start with Strata** with their own settings (each change saves as Custom), the chat system prompt, and Sampling, Output and Other columns. Its model list shows only models still on the PC. A Tandem Code chat has no project run.

## Gestures

- Swipe right goes back. On the first screen (a new chat, or a chat opened from the panel) it opens the left panel and keeps the chat. It does nothing in a sheet, the viewer, the message box or anything that scrolls sideways.
- Pull down from the top to refresh.
- On an iPad the app uses the full width, with the left panel pinned as a sidebar that can be hidden.

## Limits

These stay on the PC:

- The Model Hub (downloads and the models folder).
- Switching a PC between Local and Synced. Do it on the PC.
- Folder and file pickers on the PC. The phone has its own folder browser for Code.
- Entering, renaming or removing API keys, and setting up a new custom Remote API server.
- Sandbox setup.
- Sharing codes.
- Turning the phone app off.
- Editing project files by hand. Only PROJECT.md can be edited from the phone.
- The browser's file pickers and the PC's own dialogs.

The first back gesture on a freshly opened page can close the app. This is a browser rule.

## For developers

The server is `launcher/AgentOrchestrator/WebServer.cs`, the routes and Settings switch are in `MainWindow.WebApp.cs`, and the front end is the embedded `launcher/AgentOrchestrator/web/` folder (plain JavaScript modules, no build step). The routes and live events are listed in [the reference](reference.md#phone-app-api).

- `--webapp-smoke`: runs only the phone app's checks in the app's window (exit code 0 on success).
- `--webapp-dev <port>` (dev only): serves the app at `http://127.0.0.1:<port>/` for a browser on the same PC, taking every local request as the owner's, with fake Tailscale data, seeded sample chats and a temporary data folder. It never runs `tailscale serve` and saves no setting.
- Front-end tests: `node --test "launcher/AgentOrchestrator/web/test/*.test.mjs"`
