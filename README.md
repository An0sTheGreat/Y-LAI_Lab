<p align="center"><img src="docs/assets/ylai-banner.png" alt="Y-LAI Lab: Your AI. Your hardware. Nobody else's business." width="100%"></p>

# Y-LAI Lab

**Zero-Cloud, Local AI Lab. Your AI. Your hardware. Nobody else's business.**

A Windows desktop app that turns the AI models on your own PC into a team: they chat with you, write code, make pictures, talk and learn, with your chats and files stored on your machine.

<p align="center">
<a href="#features"><b>Features</b></a> &nbsp;·&nbsp;
<a href="#screenshots"><b>Screenshots</b></a> &nbsp;·&nbsp;
<a href="#install"><b>Install</b></a> &nbsp;·&nbsp;
<a href="#privacy"><b>Privacy</b></a> &nbsp;·&nbsp;
<a href="#docs"><b>Docs</b></a>
</p>

<p align="center"><a href="https://ko-fi.com/C0S72C9QWL"><img src="https://ko-fi.com/img/githubbutton_sm.svg" alt="Support Y-LAI Lab on Ko-fi"></a></p>

> Y-LAI Lab used to be called Agent Orchestrator. On a PC that had it, the old `Agent Orchestrator.exe` in `dist` still opens the app, and the data now lives in `%APPDATA%\Y-LAI Lab` (the old folder path still points there). Some internal names (the `AGENT_ORCHESTRATOR_*` variables) keep the old name.

![Y-LAI Lab on a desktop, an iPad and a phone: a picture painted on this PC's GPU, on the Images page and in a chat](docs/images/hero.jpg)

Work in **Tandem**: a fast **Lead** does the work, and when it gets stuck (a test keeps failing after its fixes, it repeats itself, or it runs out of steps) its **Partner**, a stronger model, takes over until the problem is fixed, then hands the task back. Describe what you want in plain words and watch it happen, or just chat.

## Features

<table>
<tr>
<td width="33%" valign="top"><b>Chat</b> — local models in a clean, Claude-like window, with Research mode, pictures in replies and search across every conversation.</td>
<td width="33%" valign="top"><b>Code &amp; Tandem</b> — a fast model codes in your folder; when it gets stuck, a stronger Partner takes over and hands back once it is fixed.</td>
<td width="33%" valign="top"><b>Workers</b> — a model per role (Lead, Partner, your own), local, on Strata or Basalt, or hosted, each with a purpose that tunes it, saved as presets.</td>
</tr>
<tr>
<td valign="top"><b>Model Hub</b> — find and download models that fit your graphics card, inside the app.</td>
<td valign="top"><b>Remote API</b> — optional hosted models (OpenRouter, OpenAI, Groq, Gemini and more, or a custom URL).</td>
<td valign="top"><b>Images</b> — local image models (Qwen-Image, FLUX, Z-Image, Krea 2 and others) on their own page or in a chat.</td>
</tr>
<tr>
<td valign="top"><b>Text to Speech</b> — Studio, voices (Kokoro, optional Chatterbox), read-aloud, dictation and voice calls, all on your PC.</td>
<td valign="top"><b>Memory &amp; Knowledge</b> — remembers what you ask it to; follows feeds and pages and answers with source and date.</td>
<td valign="top"><b>Learning</b> — a local model works on tasks, then trains on what it got right; a new build goes live only if it passes an exam.</td>
</tr>
<tr>
<td valign="top"><b>Browser &amp; search</b> — a built-in browser the models can read, click and type in while you watch; web search with Tavily, DuckDuckGo or Bing.</td>
<td valign="top"><b>Skills &amp; computer use</b> — reusable instructions per chat; optional control of approved programs.</td>
<td valign="top"><b>Phone &amp; tablet app</b> — your chats, code, images, memory, Strata, Basalt and system stats from your phone or iPad over Tailscale.</td>
</tr>
<tr>
<td valign="top"><b>Your other PCs</b> — share models, and optionally settings, workers, memory and skills, between your PCs; watch every PC's load.</td>
<td valign="top"><b>Strata &amp; Basalt</b> — start, watch and stop these local inference servers from title bar pills, with presets and every engine setting.</td>
<td valign="top"><b>Local API, themes &amp; updates</b> — let your own apps use your workers; seven themes with accent colours; in-app updates with release notes.</td>
</tr>
</table>

<details>
<summary><b>Chat and Code</b></summary>

- Conversations sit in a sidebar; replies come back with headings, tables, code blocks and pictures in place. Switch tools on per conversation: web search, Research, vision, tools and image generation.
- **Research mode:** the Research chip beside Search has the model plan, search, read with notes, fill one round of gaps and write a report with numbered sources. With **Full access** on, it first looks at this PC (runs commands and reads files), then researches the web around what it found.
- **Thinking** shows as "Thought for N seconds", counting up live; the newest thinking section opens and older ones fold. Each reply's footer ends with the tokens used and how long the turn took.
- **Steering:** type while a reply runs and the message steers it; **Send now** (or Enter) stops the reply and sends yours next.
- **The / list:** commands, then skills, with your favourites first.
- **Code chats keep running** when you switch to another chat; come back to see where they got to.
- **To-do card:** when a model works through a list, it shows above the message box with the item it is on. Fold it to the current item with its grab bar.
- **Empty replies:** if a model stops with an empty reply after using tools, it is asked once to continue.
- **Automatic checks:** in Code, the project's own checks run by themselves after edits (up to two rounds), and the model crunches images and data with Python scripts.
- **Command time limits:** each command a model runs has a time limit the model picks for it (about 15 seconds for a version check, minutes for a build), so a command that never exits can't hold up a reply.
- A new Code conversation starts on the worker you last picked.
- **Tools on request:** when a worker's purpose has turned off a tool your message needs (making pictures, the browser), the model asks, and you can turn it on for this message or for the whole conversation. Tools you turned on show as chips.
- **Tandem** (Settings > Models & Agents > Workflow > **Tandem (Lead + Partner)**) pairs two agents on one task:
  - The **Lead** does the work, usually a fast model (Qwen4 on Basalt, say).
  - When the Lead gets stuck, the **Partner** takes over the same conversation, usually a stronger model (Flash Next, say). Stuck means a test or check that fails twice with edits between, the same call repeated, the reply going in circles, or the step limit reached.
  - Once the check that got it stuck passes, the Lead takes the task back. If both get stuck, the turn stops and says what was tried.
  - **Automatic swaps** is on by default. Off, the chat only says the Lead looks stuck, and you can send the next message to the Partner yourself.
  - Pick the pair in the message box: its picker has **Lead** and **Partner** columns, **Next message: Partner** and one purpose for both. Any agent can be either side: local, Strata, Basalt or hosted.
  - If both sides run on Basalt or Strata, each hand-over restarts that server with the other side's settings (seconds on Basalt, minutes on Strata).
  - When the Partner has its own context (its own model, or its own Start with), Chat shows a **Lead Context** card with a **Partner Context** card below it once the Partner has replied; the phone app shows a ring and card for each.
- The other workflows (**Lead + Reviewer**, **Lead + Implementer + Reviewer**, **Lead only**) keep the older **Start project** runs, which work through `PROJECT.md` one reviewed item at a time and save progress in `STATE.md`. Tandem has no project runs.

</details>

<details>
<summary><b>Workers and models</b></summary>

- Each worker gets its own model with its settings beside it. Save a setup as a preset and switch in one click. The padlock in Model Settings locks a worker so presets leave it alone.
- **Purposes:** each worker has a purpose (General Communications, Research, Coding, Code Review, Web Development, Program Development, Images or Default) that tunes its prompt, tools and settings. A new custom worker asks what it's for first. Prompts keep the hard rules first and stay the same between turns, so small models stay on track and the model can reuse its cache.
- The chat's worker picker has a **Load** button beside each worker, so you can load its model from the message box.
- Workflows under **Settings > Models & Agents**: **Tandem (Lead + Partner)**, **Lead + Reviewer**, **Lead + Implementer + Reviewer** or **Lead only**.
- **Start with Basalt / Start with Strata:** at the top of any agent's model settings. Pick a preset or Custom, and that agent runs on that server, which starts (or restarts with those settings) before its turn. A folding **Basalt settings** or **Strata settings** section below Context length has every setting the server's pill has (model, vision, context and the engine rows): a preset fills them, and changing any of them makes it Custom. Settings only the app's own llama-server uses are hidden while it is on.
- **Model Hub:** browse Hugging Face models, see which fit your graphics card and memory, and download them.
- **Remote API (optional):** any worker can use a hosted model through OpenRouter or another provider with your own key. Sort by price, pick which providers may serve it, and set a price limit. Local and hosted workers can be mixed.
- **Unload all models** in the title bar frees everything that is loaded: chat models, the image model, speech models, Strata and Basalt.

</details>

<details>
<summary><b>Images and Text to Speech</b></summary>

- **Images:** make pictures with local image models or with hosted image models, on the Images page (gallery and full control, with Auto Aspect) or by asking in any chat. Several pictures asked for in a chat are made in one go, and Strata or Basalt comes back by itself after a chat's pictures. FLUX.3 Image Klein downloads its Q8_0 model and text encoder (about 10.4 GB), which still fits a 16 GB card.
- **Image model folders:** image models can live on any drive. **Settings > System** has **Image model folders** (several places to load image models from) and **Image downloads** (where they download, or Reset to the default). The Images page's **Add folder…** adds to the same list.
- **Text to Speech** page, in four sub-tabs:
  - **Studio:** type or paste text, pick a voice, press Speak, and export an MP3 to `%APPDATA%\Y-LAI Lab\TTS_Output`.
  - **Voices:** Kokoro voice builds, your custom voices, the voice library, and the optional Chatterbox install and voice maker.
  - **Reading & playback:** voice, speed, volume and how replies and calls are read aloud.
  - **Dictation:** the speech model and microphone.
- **Dictation** puts your words in the message box, ready to edit; nothing is sent until you press Send. **Push to talk** uses F8 by default (**Settings > Controls**). **Voice calls** are a spoken back-and-forth you can interrupt at any time.
- All speech runs on your PC. No voice or text goes to an online speech service.

</details>

<details>
<summary><b>Memory, Knowledge and Learning</b></summary>

- **Memory:** say "remember this", "from now on" and the like, and the model saves it; a "Saved to memory" notice shows each save. Nothing is saved without you asking. Every memory goes with each message (up to about 3,000 characters). The Memory & Knowledge page lists every item to add, edit or delete. **Turn off** keeps an item in the list but no model sees it, and **Turn on** brings it back. **Use memory in chats** switches memory off on this PC: chats neither see nor save memories, and your items are kept. Memory is used only with models on your PC; once a chat has used it, a hosted model can't continue that chat.
- **Knowledge:** add news feeds or any web page. Feeds are fetched when the app starts (unless fetched in the last 30 minutes) and every 24 hours while it is open, or press **Fetch now**. Answers can say where a fact came from and when. It starts with BBC World and Hacker News; remove them and add your own.
- **Learning:** a local student model works on tasks and is graded, then trains on what it got right during the hours you set. Each new build must pass an exam before it goes live, and you can roll back to an earlier build. Training needs an optional runtime (about 3.5 GB, installed from the page) and uses the GPU while it runs. Runs start by hand for now.

</details>

<details>
<summary><b>Browser, search and skills</b></summary>

- **Built-in browser:** models open pages, read them (including with JavaScript), take screenshots, and click, type and scroll with a mouse and keyboard of their own. Reading a page with JavaScript asks once per site, unless the chat is on **Allow All**.
- **Web search:** Tavily when you add its key (**Settings > Connections > Web search**), otherwise DuckDuckGo, falling back to Bing. Pages are read for their main content.
- **Computer use** (off by default): approve the programs a model may use, and it can work in one window with your real mouse and keyboard. Press Esc to stop it.
- **Skills:** reusable instructions you switch on per conversation, from the Skills page.

</details>

<details>
<summary><b>Phone and tablet app, your other PCs, Strata and Basalt</b></summary>

- **Phone app:** opens in the phone's browser and can sit on the home screen. The work keeps running on your PC. It has chats (with Research mode and the Browser), Code, Images, Skills, Memory, Knowledge, System Monitoring, Settings, Start/Stop Strata and Basalt with the same presets and engine settings as the PC, and Unload all models. Your chats and code chats sit in a left panel like the desktop's, and the app opens to a new chat. Take a photo with the phone's camera and attach it, with thumbnails before you send. Swipe right to go back or open the panel, and pull down to refresh. On an iPad it uses the full width with a pinned sidebar, the message box keeps every control on one line, and Images is laid out like the desktop's page. Turn a phone sideways for tabs down the side. Each agent's model page works like the desktop's Model Settings: a presets bar with Revert and Save, Start with Basalt or Strata with their own settings (each change saves as Custom), the chat system prompt, and Sampling, Output and Other columns. Its model list shows only models still on the PC. If you have more than one PC, switch between them from the PC's name at the top of the panel, and rename them there if you like.
- **Files and sign-in:** Files is an Explorer-style file browser for the PC (Details, List and Thumbnails, rename, move, copy, delete to the Recycle Bin, edit text files, upload and download), behind Full access. The app can ask for an optional password or 4-8 digit PIN, set in **Settings > Security**. It stays signed in through a refresh and asks again after an hour of not using it.
- **Set it up:** install [Tailscale](https://tailscale.com) on your PC and phone with the same account, switch on **Settings > Connections > Phone app over Tailscale**, scan the QR code, then use **Add to Home screen**. Only your own Tailscale account can open it, and it is never exposed to the public internet. See [Phone app](docs/phone-app.md).
- **Share models:** **Settings > Connections > Share models with my other PCs** runs one PC's models (chat and image) for the app on your other PCs over Tailscale. The other PC lists them on the Remote API page under Primary PC.
- **Local or Synced:** a PC connected to a primary can stay **Local** (its own settings, workers, memory, skills and feeds) or switch to **Synced**, which keeps settings, workers, presets, memory, skills, Knowledge feeds and your profile the same on every Synced PC. Hardware-specific settings stay on each PC.
- **Remote:** work inside the primary from another PC. The sidebar lists only the primary's chats and code chats; opening or starting one runs it on the primary (its models, files and tools), shown in this PC's own chat and Code views and live alongside the phone. Nothing is stored or run on this PC. Remote shares the Synced setup, so switching between Synced and Remote needs no restart. **Settings > Connections > Remote mode** off hides Remote from the switch on this PC.
- **System Monitoring:** a live CPU, RAM and GPU card for this PC and your other PCs on Tailscale.
- **Profile:** your picture, name, OpenRouter credit, usage stats, a year of token activity and your PCs, in its own window. In the phone app, tap your name at the foot of the menu to open it.
- **Strata:** if Strata (a separate local inference server) is installed, the **Strata** pill in the title bar starts it and shows its status. Its popover has presets (save and delete your own), a Context slider and an Engine section with every launch option (KV, drafting, MTP, KV resident, VRAM reserve, expert cache and more).
- **Basalt:** a faster Strata engine for NVIDIA Blackwell cards, with its own pill. Its popover picks a model pack and preset, with Context up to 1M and every engine setting (KV, KV resident, draft tokens, RAM and VRAM reserve, RAM for experts).
- **Server stats:** the gauge button in the status bar, left of the eye, lifts a console with live Strata and Basalt stats: speed while it writes, the average, the last replies with cache hits, and any alerts. Each running server gets its own console. Drag the panel's top edge to resize it.
- **Their workers:** any agent can run on Strata or Basalt with **Start with Strata / Basalt** in its model settings. The app also comes with a Strata worker ("Flash Next Fast") and a Basalt worker. Starting either from its pill picks its worker in Chat and Code, and a message to the worker starts its server if it is stopped. Only one of Strata, Basalt and the app's own models holds the GPU at a time. A connected PC or the phone can start either on the primary PC.
- **Updates:** the update icon at the bottom of the left bar lights up with a count when the app, Strata, Basalt, llama.cpp or Pi has a newer version. The Updates window lists each one with what you have, what's newest and the notes in between, and each has its own Update button (Basalt's opens its rebuild guide).
- **Local API:** **Settings > Connections > Local API for my apps** lets apps on this PC use your workers and image models like an online AI service.

</details>

## Screenshots

<table>
<tr>
<td align="center"><a href="docs/images/code.png"><img src="docs/images/code.png" width="260" alt="The Code view, working inside a project folder"></a><br><sub>Code</sub></td>
<td align="center"><a href="docs/images/images.png"><img src="docs/images/images.png" width="260" alt="The Images page"></a><br><sub>Images</sub></td>
<td align="center"><a href="docs/images/phone-hero.png"><img src="docs/images/phone-hero.png" width="260" alt="The phone app, upright and sideways"></a><br><sub>Phone app</sub></td>
</tr>
</table>

<details>
<summary><b>More screenshots</b></summary>

<table>
<tr>
<td align="center"><a href="docs/images/tandem-picker.png"><img src="docs/images/tandem-picker.png" width="260" alt="Tandem: the message box picker with Lead and Partner columns"></a><br><sub>Tandem picker</sub></td>
<td align="center"><a href="docs/images/search.png"><img src="docs/images/search.png" width="260" alt="Search across every conversation"></a><br><sub>Search</sub></td>
<td align="center"><a href="docs/images/workers.png"><img src="docs/images/workers.png" width="260" alt="Model Settings: LEAD, PARTNER and VOICE, each with its own model"></a><br><sub>Agents</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/model-hub.png"><img src="docs/images/model-hub.png" width="260" alt="The Model Hub"></a><br><sub>Model Hub</sub></td>
<td align="center"><a href="docs/images/remote-api.png"><img src="docs/images/remote-api.png" width="260" alt="The Remote API page"></a><br><sub>Remote API</sub></td>
<td align="center"><a href="docs/images/voice.png"><img src="docs/images/voice.png" width="260" alt="A voice call in progress"></a><br><sub>Voice call</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/system-monitor.png"><img src="docs/images/system-monitor.png" width="260" alt="System Monitoring: this PC and another PC on Tailscale"></a><br><sub>System Monitoring</sub></td>
<td align="center"><a href="docs/images/knowledge.png"><img src="docs/images/knowledge.png" width="260" alt="The Knowledge page"></a><br><sub>Knowledge</sub></td>
<td align="center"><a href="docs/images/browser.png"><img src="docs/images/browser.png" width="260" alt="The built-in browser beside a Code conversation"></a><br><sub>Browser</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/skills.png"><img src="docs/images/skills.png" width="260" alt="The Skills page"></a><br><sub>Skills</sub></td>
<td align="center"><a href="docs/images/settings-appearance.png"><img src="docs/images/settings-appearance.png" width="260" alt="Settings: themes and accent colours"></a><br><sub>Themes and accents</sub></td>
<td align="center"><a href="docs/images/start-with.png"><img src="docs/images/start-with.png" width="260" alt="Model settings with Start with Basalt on: the Basalt settings section"></a><br><sub>Start with Basalt</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/strata-pill.png"><img src="docs/images/strata-pill.png" width="260" alt="The Strata status pill and its start panel"></a><br><sub>Strata pill</sub></td>
<td align="center"><a href="docs/images/basalt-pill.png"><img src="docs/images/basalt-pill.png" width="260" alt="The Basalt pill's start panel: preset, model, context and engine settings"></a><br><sub>Basalt pill</sub></td>
<td align="center"><a href="docs/images/todo-card.png"><img src="docs/images/todo-card.png" width="260" alt="The model's to-do list above the message box"></a><br><sub>To-do card</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/dialog-dim.png"><img src="docs/images/dialog-dim.png" width="260" alt="A dialog with the app dimmed and blurred behind it"></a><br><sub>Dialogs</sub></td>
<td align="center"><a href="docs/images/memory.png"><img src="docs/images/memory.png" width="260" alt="Memory: the Use memory in chats switch, and one memory turned off"></a><br><sub>Memory</sub></td>
<td></td>
</tr>
</table>

**Themes:** Graphite (the default), Dark Parchment, Parchment, OLED, Liquid Glass, Track Gold and Flat.

<table>
<tr>
<td align="center"><a href="docs/images/chat-ParchmentDark.png"><img src="docs/images/chat-ParchmentDark.png" width="260" alt="Dark Parchment theme"></a><br><sub>Dark Parchment</sub></td>
<td align="center"><a href="docs/images/chat-Parchment.png"><img src="docs/images/chat-Parchment.png" width="260" alt="Parchment theme"></a><br><sub>Parchment</sub></td>
<td align="center"><a href="docs/images/chat-Oled.png"><img src="docs/images/chat-Oled.png" width="260" alt="OLED theme"></a><br><sub>OLED</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/chat-Glass.png"><img src="docs/images/chat-Glass.png" width="260" alt="Liquid Glass theme"></a><br><sub>Liquid Glass</sub></td>
<td align="center"><a href="docs/images/chat-Gold.png"><img src="docs/images/chat-Gold.png" width="260" alt="Track Gold theme"></a><br><sub>Track Gold</sub></td>
<td align="center"><a href="docs/images/chat-Graphite.png"><img src="docs/images/chat-Graphite.png" width="260" alt="Graphite theme, the default"></a><br><sub>Graphite (default)</sub></td>
</tr>
</table>

**Phone app:**

<table>
<tr>
<td align="center"><a href="docs/images/phone-chats.png"><img src="docs/images/phone-chats.png" width="180" alt="Phone: a new chat"></a><br><sub>New chat</sub></td>
<td align="center"><a href="docs/images/phone-chat.png"><img src="docs/images/phone-chat.png" width="180" alt="Phone: a chat"></a><br><sub>A chat</sub></td>
<td align="center"><a href="docs/images/phone-code.png"><img src="docs/images/phone-code.png" width="180" alt="Phone: Code"></a><br><sub>Code</sub></td>
<td align="center"><a href="docs/images/phone-settings.png"><img src="docs/images/phone-settings.png" width="180" alt="Phone: Settings"></a><br><sub>Settings</sub></td>
</tr>
</table>

<table>
<tr>
<td align="center"><a href="docs/images/phone-landscape-chat.png"><img src="docs/images/phone-landscape-chat.png" width="390" alt="Phone: a chat in landscape"></a><br><sub>Chat, sideways</sub></td>
<td align="center"><a href="docs/images/phone-landscape-code.png"><img src="docs/images/phone-landscape-code.png" width="390" alt="Phone: Code in landscape"></a><br><sub>Code, sideways</sub></td>
</tr>
</table>

<table>
<tr>
<td align="center"><a href="docs/images/phone-drawer.png"><img src="docs/images/phone-drawer.png" width="180" alt="Phone: the left panel with your PCs, pages and chats"></a><br><sub>Left panel</sub></td>
<td align="center"><a href="docs/images/phone-strata.png"><img src="docs/images/phone-strata.png" width="180" alt="Phone: Start Strata with Vision, Projection and Context"></a><br><sub>Start Strata</sub></td>
<td align="center"><a href="docs/images/phone-system.png"><img src="docs/images/phone-system.png" width="180" alt="Phone: System Monitoring"></a><br><sub>System Monitoring</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/phone-model-settings.png"><img src="docs/images/phone-model-settings.png" width="180" alt="Phone: an agent's Model Settings, starting with Basalt"></a><br><sub>Model Settings</sub></td>
<td align="center"><a href="docs/images/phone-memory.png"><img src="docs/images/phone-memory.png" width="180" alt="Phone: Memory, with one memory turned off"></a><br><sub>Memory</sub></td>
<td></td>
</tr>
</table>

<table>
<tr>
<td align="center"><a href="docs/images/ipad-hero.png"><img src="docs/images/ipad-hero.png" width="390" alt="iPad, landscape: chat with the sidebar pinned"></a><br><sub>iPad</sub></td>
<td align="center"><a href="docs/images/ipad-portrait-chat.png"><img src="docs/images/ipad-portrait-chat.png" width="300" alt="iPad, portrait: a chat"></a><br><sub>iPad portrait</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/ipad-landscape-code.png"><img src="docs/images/ipad-landscape-code.png" width="390" alt="iPad, landscape: a Code conversation with its files"></a><br><sub>iPad Code</sub></td>
<td align="center"><a href="docs/images/ipad-model-settings.png"><img src="docs/images/ipad-model-settings.png" width="300" alt="iPad, portrait: an agent's Model Settings with Basalt settings, system prompt and Settings columns"></a><br><sub>iPad Model Settings</sub></td>
</tr>
</table>

</details>

## Install

Two ways in: the **release**, a ready-to-run zip, or the **source**, cloned with Git. Each can be installed by hand or by your AI coding agent.

### Release: manual install

[Releases](https://github.com/An0sTheGreat/Y-LAI_Lab/releases/latest) has a zip that also carries **Strata** and **Basalt** in its `components` folder; the app finds them by itself. Basalt needs an NVIDIA Blackwell card (RTX 50 series). Models are not included.

**You need:** Windows 10 or 11, [Git](https://git-scm.com/download/win) with [Git LFS](https://git-lfs.com) (for in-app updates), and [Python 3.11 or newer](https://www.python.org/downloads/) on your `PATH`.

1. Download `Y-LAI-Lab-<version>-win-x64.zip` from the latest release. To check it, compare `Get-FileHash <zip>` with `SHA256SUMS.txt` beside it.
2. Unzip it where you want the app, for example your user folder. You get a `Y-LAI_Lab` folder.
3. Run `git lfs install` once.
4. Download `Y-LAI-Lab.exe` from the newest `app-` release on the [Releases](https://github.com/An0sTheGreat/Y-LAI_Lab/releases) page and save it as `Y-LAI_Lab\dist\Y-LAI Lab.exe` (the zip's own copy is an older build that can't update itself). Then open it. There's no installer.
5. Open **Settings** (the gear at the bottom left) **> System** and press **Download llama-server**. The app picks the right build (CUDA, Vulkan or CPU) for your hardware.
6. Get a model from the **Model Hub**, or start **Strata** from the title bar and let it download one (it shows the size first). Basalt runs `.basalt` model files: put them in its models folder (Hugging Face has them, for example `jesdga/Qwen3.8-Flash-Next-Basalt`).
7. Press **New** to start a chat, or **+** beside CODE to work in a folder.

The zip is a git copy of the app; once its program file is replaced, the update icon works as it does for a clone.

### Release: agent install

> [!TIP]
> Open **Show the prompt**, copy it into Claude Code, Codex, Gemini CLI or another AI coding agent, and answer its questions as it goes.

<details>
<summary><b>Show the prompt</b></summary>

```text
Please install Y-LAI Lab on this Windows PC from its latest GitHub release: https://github.com/An0sTheGreat/Y-LAI_Lab/releases/latest
Work one step at a time, tell me what you are doing, and ask me before anything that downloads large files or needs admin rights.
Never type passwords, sign-in or verification codes, or API keys for me: hand those steps to me.

1. Prerequisites. Install only what is missing, with winget, then open a fresh shell and confirm each version:
   Git:          winget install --id Git.Git -e
   Git LFS:      winget install --id GitHub.GitLFS -e
   Python 3.11+: winget install --id Python.Python.3.12 -e   (it must be on PATH)
   Then run: git lfs install
2. Download. From the latest release, get Y-LAI-Lab-<version>-win-x64.zip (about 800 MB; ask me first) and SHA256SUMS.txt.
   Check the zip with Get-FileHash against SHA256SUMS.txt and stop if it does not match.
3. Unzip. Ask me which folder to use (suggest my user folder) and extract the zip there; it holds a Y-LAI_Lab folder.
   Download Y-LAI-Lab.exe from the newest app- release on the Releases page (https://github.com/An0sTheGreat/Y-LAI_Lab/releases) and save it as Y-LAI_Lab\dist\Y-LAI Lab.exe (the clone's own copy is an older build that can't update itself).
4. Hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory. Tell me whether Basalt can run here
   (it needs an NVIDIA Blackwell card, RTX 50 series); Strata runs on more cards.
5. Start Y-LAI_Lab\dist\Y-LAI Lab.exe.

After the first launch, walk me through the rest one step at a time, and wait for me to confirm each before the next:
- Settings (the gear at the bottom left) > System > Download llama-server.
- A first model: the Model Hub (sidebar, under Model Control) for one that fits my graphics card, or the Strata pill in the
  title bar, which downloads its own model after showing the size. Basalt needs a .basalt model file from Hugging Face
  (for example jesdga/Qwen3.8-Flash-Next-Basalt, ask me first: tens of GB) in its models folder.
- Settings > Models & Agents > Workflow: Tandem (Lead + Partner) pairs a fast Lead with a stronger Partner. Help me pick a model
  for each; on Basalt or Strata, use Start with Basalt / Start with Strata in each agent's Model settings.
- Press New to start a chat, or + beside CODE to work in a folder.
- Only point me to these for later, do not set them up: hosted models on the Remote API page; the phone app (Settings >
  Connections > Phone app over Tailscale) and Share models with my other PCs, which both need Tailscale.
Finish with a short summary: what was installed, where the app is, and how to update it (the Update button: the update icon at the bottom
of the left bar).
```

</details>

---

### Source: agent setup

> [!TIP]
> **The quickest way in.** Already using Claude Code, Codex, Gemini CLI or another AI coding agent? Pick an option below, open **Show the prompt**, copy it into your agent and answer its questions as it goes. It installs and configures everything, then walks you through the few steps only you can do, one at a time.

---

| | **Local only** | **Full setup** |
|---|:-:|:-:|
| Chat, Code, Images, Text to Speech | ✓ | ✓ |
| Phone & iPad app | — | ✓ |
| Share models with your other PCs | — | ✓ |
| Strata & Basalt | — | ✓ |
| Hosted models (Remote API) | later | ✓ |
| Accounts to sign in to | none | Tailscale |

---

#### Option 1 · Local only (simplest)

*Best for: one PC, everything on your machine, nothing to sign in to.*

**What the agent does**
- Installs Git, Git LFS and Python if they are missing
- Downloads the app and checks your graphics card
- Optionally fetches two small starter models (asks first)
- Starts the app, then walks you through the llama-server download and your first chat

<details>
<summary><b>Show the prompt</b></summary>

```text
Please set up Y-LAI Lab (formerly Agent Orchestrator, https://github.com/An0sTheGreat/Y-LAI_Lab) on this Windows PC, local only: no Tailscale, no Strata.
Work one step at a time, tell me what you are doing, and ask me before anything that downloads large files or needs admin rights.

1. Prerequisites. Install only what is missing, with winget, then open a fresh shell and confirm each version:
   Git:          winget install --id Git.Git -e
   Git LFS:      winget install --id GitHub.GitLFS -e
   Python 3.11+: winget install --id Python.Python.3.12 -e   (it must be on PATH)
   The app carries its own .NET runtime; nothing else is needed.
2. Get the app. Ask me which folder to use (suggest my user folder), then run there:
   git lfs install
   git clone https://github.com/An0sTheGreat/Y-LAI_Lab.git
   If Y-LAI_Lab\dist\Y-LAI Lab.exe is a tiny text file (an LFS pointer), run `git lfs pull` in the folder.
   Download Y-LAI-Lab.exe from the newest app- release on the Releases page (https://github.com/An0sTheGreat/Y-LAI_Lab/releases) and save it as Y-LAI_Lab\dist\Y-LAI Lab.exe (the clone's own copy is an older build that can't update itself).
3. Hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory. With no NVIDIA card, models run more slowly on another GPU or the CPU.
4. Starter models, about 6 GB (ask first). They go to the Hugging Face cache, where the app finds them:
   python -m pip install -U huggingface_hub
   hf download unsloth/Qwen3.5-4B-GGUF --include "*Q4_K_M*"
   hf download unsloth/Phi-4-mini-instruct-GGUF --include "*Q5_K_M*"
   (No `hf` command? Use `huggingface-cli download` with the same arguments.) If I would rather choose my own, skip this.
5. Start Y-LAI_Lab\dist\Y-LAI Lab.exe.

After the first launch, walk me through the rest one step at a time, and wait for me to confirm each before the next:
- Settings (the gear at the bottom left) > System > Download llama-server. It installs the engine that runs the models (CUDA, Vulkan or CPU, for my hardware).
- If I skipped step 4: the Model Hub (sidebar, under Model Control) to find and download a first model that fits my graphics card.
- Press New to start a chat, or + beside CODE to work in a folder.
- Tell me plainly what stays on this PC (models, chats, code, memory, voice, images) and what uses the internet, only when I use it: hosted models on the Remote API page, web search, the built-in browser, knowledge feeds and pages, and downloads.
- Only point me to these for later, do not set them up: hosted models on the Remote API page (pick a service such as OpenRouter and paste its key in the API key box; Key help says where to get one); the phone app (Settings > Connections > Phone app over Tailscale) and Settings > Connections > Share models with my other PCs, which both need Tailscale (the README's full feature set setup covers them).
Finish with a short summary: what was installed, where the app is, and how to update it (the Update button: the update icon left of the call button).
```

</details>

---

#### Option 2 · Full setup (phone, other PCs, Strata)

*Best for: using the app from your phone or iPad, sharing models between PCs, and running Strata.*

**What the agent does**
- Everything in Option 1
- Installs Tailscale and hands you the sign-in
- Checks for Strata and helps you set it up
- Walks you through the phone app, Share models, the Strata pill and Remote API keys

<details>
<summary><b>Show the prompt</b></summary>

```text
Please set up Y-LAI Lab (formerly Agent Orchestrator, https://github.com/An0sTheGreat/Y-LAI_Lab) on this Windows PC with the full feature set: local models, Tailscale for my phone and other PCs, Strata, and hosted models.
Work one step at a time, tell me what you are doing, and ask me before anything that downloads large files or needs admin rights.
Never type passwords, sign-in or verification codes, or API keys for me: hand those steps to me.

1. Prerequisites. Install only what is missing, with winget, then open a fresh shell and confirm each version:
   Git:          winget install --id Git.Git -e
   Git LFS:      winget install --id GitHub.GitLFS -e
   Python 3.11+: winget install --id Python.Python.3.12 -e   (it must be on PATH)
   Tailscale:    winget install --id Tailscale.Tailscale -e
   The app carries its own .NET runtime; nothing else is needed.
2. Get the app. Ask me which folder to use (suggest my user folder), then run there:
   git lfs install
   git clone https://github.com/An0sTheGreat/Y-LAI_Lab.git
   If Y-LAI_Lab\dist\Y-LAI Lab.exe is a tiny text file (an LFS pointer), run `git lfs pull` in the folder.
   Download Y-LAI-Lab.exe from the newest app- release on the Releases page (https://github.com/An0sTheGreat/Y-LAI_Lab/releases) and save it as Y-LAI_Lab\dist\Y-LAI Lab.exe (the clone's own copy is an older build that can't update itself).
3. Hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory.
4. Starter models, about 6 GB (ask first), into the Hugging Face cache, where the app finds them:
   python -m pip install -U huggingface_hub
   hf download unsloth/Qwen3.5-4B-GGUF --include "*Q4_K_M*"
   hf download unsloth/Phi-4-mini-instruct-GGUF --include "*Q5_K_M*"
   (No `hf` command? Use `huggingface-cli download` with the same arguments.)
5. Strata (skip if I don't use it). It is a separate local inference server, not part of this repo. Ask me whether I have it and where I got it; never guess a download address, and install it only with Strata's own installer or instructions. Then check that `strata.cmd` is on PATH (the app looks for it there), that `strata profile list` shows a profile, and that `strata launch --list-presets` shows a preset (`strata launch` makes one).
6. Start Y-LAI_Lab\dist\Y-LAI Lab.exe.

After the first launch, walk me through the rest one step at a time, and wait for me to confirm each before the next:
- Settings (the gear at the bottom left) > System > Download llama-server.
- Tailscale: I sign in on this PC, then install Tailscale on my phone and sign in to the same account. In the Tailscale admin console, HTTPS certificates and Serve must be on for my tailnet.
- Settings > Connections > Phone app over Tailscale: switch it on (if Tailscale reports a problem, the line under it says what, with an Enable Serve link when there is one). Open the address, or scan the QR code, on my phone, then add it to the home screen: the browser menu > Add to Home screen (Android), or Share > Add to Home Screen (iPhone).
- Settings > General > Start with Windows, so the app keeps running in the tray for the phone.
- A second PC, if I have one: here, Settings > Connections > Share models with my other PCs, then Copy the connection code; on the other PC (Tailscale and the app set up the same way), paste it under Connect to another PC and press Connect. The code is a key: keep it private.
- Strata: the Strata pill in the title bar starts it with a preset (a first load can take many minutes) and stops it. Starting it picks the app's own Flash Next Fast worker in Chat and Code, already pointed at Strata; nothing to set up by hand. A connected PC gets the same worker.
- Hosted models, if I want them: on the Remote API page pick a service (OpenRouter, OpenAI, Groq and others), a model, and Apply to an agent; I paste the key in the API key box (Key help says where to get one). Keys stay encrypted on this PC.
- Tell me plainly what stays local and what leaves the PC: models, chats, code, memory, voice and images stay here; the phone app and model sharing go only between my own devices, encrypted by Tailscale; hosted models on the Remote API page, web search, the built-in browser, knowledge feeds and pages, and downloads use the internet when I use them.
Finish with a short summary: what was installed, where the app is, and how to update it (the Update button: the update icon left of the call button).
```

</details>

### Source: manual install

**You need:** Windows 10 or 11, [Git](https://git-scm.com/download/win) with [Git LFS](https://git-lfs.com) (the `.exe` is stored with LFS), and [Python 3.11 or newer](https://www.python.org/downloads/) on your `PATH`. A graphics card helps a lot; the default setup uses small models that fit in a few GB of video memory.

1. Download the code:

   ```powershell
   git lfs install
   git clone https://github.com/An0sTheGreat/Y-LAI_Lab.git
   ```

2. Download `Y-LAI-Lab.exe` from the newest `app-` release on the [Releases](https://github.com/An0sTheGreat/Y-LAI_Lab/releases) page and save it as `Y-LAI_Lab\dist\Y-LAI Lab.exe` (the clone's own copy is an older build that can't update itself). Then open it. There's no installer. Opening it again while it sits in the tray brings that window back instead of starting a second copy.
3. Open **Settings** (the gear at the bottom left) **> System** and press **Download llama-server**. The app picks the right build (CUDA, Vulkan or CPU) for your hardware.
4. Get a model from the **Model Hub**, or use one you have. Models in your Hugging Face cache, or in a models folder you add, are found automatically.
5. Press **New** to start a chat, or **+** beside CODE to work in a folder.

**Updating:** when a newer version is published, the update icon at the bottom of the left bar lights up. Click it to see what changed, then **Update** to close, update and reopen the app. Nothing updates until you press it.

## Privacy

- **Local by default.** Models run on your PC, and your chats, code, memory, voice and images are stored on your PC.
- **No account, no telemetry.** Updates install only when you press Update; to show the update icon, the app checks this GitHub repository for new versions at start and every 6 hours.
- **Your own devices, encrypted.** The phone app, model sharing, Synced mode and System Monitoring travel between your devices over Tailscale, which encrypts the traffic, and only your own Tailscale account is let in.
- **Online features are opt-in, and named.** These do use the internet when you use them: hosted models on the Remote API page (OpenRouter and other providers), web search (Tavily, DuckDuckGo or Bing), the built-in browser, fetching knowledge feeds and pages, the update check, and downloads (models from Hugging Face, llama-server and runtimes).
- **Your memory stays local.** It is never sent to a hosted model, and once a chat has used it, a hosted model can't continue that chat.

## Docs

- [Reference](docs/reference.md): every feature, setting and command-line option in detail
- [Phone app](docs/phone-app.md): what it needs, how it's secured, and what stays on the PC
- **Ideas:** [Discussions > Ideas](https://github.com/An0sTheGreat/Y-LAI_Lab/discussions/categories/ideas) · **Bugs:** [open an issue](https://github.com/An0sTheGreat/Y-LAI_Lab/issues/new/choose) · **Questions:** [Discussions](https://github.com/An0sTheGreat/Y-LAI_Lab/discussions)

## License

Y-LAI Lab is open source under the [MIT License](LICENSE). Strata and Basalt, bundled in the release zip, keep their own licenses (both MIT), and the fonts and icons below keep theirs.

<details>
<summary><b>Credits and screenshots</b></summary>

The app ships with open fonts under the SIL Open Font License: [Geist and Geist Mono](https://github.com/vercel/geist-font) in the desktop and phone apps (`launcher/AgentOrchestrator/Fonts`, `web/assets/fonts`), and [Newsreader](https://github.com/productiontype/Newsreader) in the desktop app. The model makers' logos on the Remote API page come from [LobeHub Icons](https://github.com/lobehub/lobe-icons) (MIT); the logos belong to their owners and only identify a model's maker (`launcher/AgentOrchestrator/Assets/Vendors/NOTICE.md`).

The desktop screenshots come from the app itself: `"Y-LAI Lab.exe" --screenshots <folder>` renders them off-screen at 1920x1080 from a folder of sample data (`AGENT_ORCHESTRATOR_DATA`).

</details>
