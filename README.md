<p align="center"><img src="docs/assets/ylai-banner.png" alt="Y-LAI Lab: Your AI. Your hardware. Nobody else's business." width="100%"></p>

# Y-LAI Lab

**Zero-Cloud, Local AI Lab. Your AI. Your hardware. Nobody else's business.**

A Windows desktop app that turns the AI models on your own PC into a team: they chat with you, write code, make pictures, talk and learn, with your chats and files stored on your machine.

<p align="center">
<a href="#features"><b>Features</b></a> &nbsp;·&nbsp;
<a href="#screenshots"><b>Screenshots</b></a> &nbsp;·&nbsp;
<a href="#agent-setup"><b>Agent Setup</b></a> &nbsp;·&nbsp;
<a href="#manual-install"><b>Manual Install</b></a> &nbsp;·&nbsp;
<a href="#privacy"><b>Privacy</b></a> &nbsp;·&nbsp;
<a href="#docs"><b>Docs</b></a>
</p>

> Y-LAI Lab was formerly called Agent Orchestrator; some file and folder names (the repository, `Agent Orchestrator.exe`, the `%APPDATA%\Agent Orchestrator` data folder) still use that name.

![Y-LAI Lab on a desktop, an iPad and a phone: a picture painted on this PC's GPU, on the Images page and in a chat](docs/images/hero.jpg)

A **Lead** plans the work, an optional **Implementer** writes the code, and a **Reviewer** checks every finished step before the next one starts. Describe what you want in plain words and watch it happen, or just chat.

## Features

<table>
<tr>
<td width="33%" valign="top"><b>Chat</b> — local models in a clean, Claude-like window, with search across every conversation.</td>
<td width="33%" valign="top"><b>Code &amp; Start project</b> — small local models build a whole project from <code>PROJECT.md</code>, one reviewed step at a time.</td>
<td width="33%" valign="top"><b>Workers</b> — a model per role (Lead, Implementer, Reviewer, your own), local or hosted, saved as presets.</td>
</tr>
<tr>
<td valign="top"><b>Model Hub</b> — find and download models that fit your graphics card, inside the app.</td>
<td valign="top"><b>Remote API</b> — optional hosted models (OpenRouter, OpenAI, Groq, Gemini and more, or a custom URL).</td>
<td valign="top"><b>Images</b> — local image models (Qwen-Image, FLUX, Z-Image and others) on their own page or in a chat.</td>
</tr>
<tr>
<td valign="top"><b>Text to Speech</b> — Studio, voices (Kokoro, optional Chatterbox), read-aloud, dictation and voice calls, all on your PC.</td>
<td valign="top"><b>Memory &amp; Knowledge</b> — remembers what you tell it; follows feeds and pages and answers with source and date.</td>
<td valign="top"><b>Learning</b> — a local model works on tasks, then trains on what it got right; a new build goes live only if it passes an exam.</td>
</tr>
<tr>
<td valign="top"><b>Browser &amp; search</b> — a built-in browser the models can read, click and type in while you watch; web search.</td>
<td valign="top"><b>Skills &amp; computer use</b> — reusable instructions per chat; optional control of approved programs.</td>
<td valign="top"><b>Phone &amp; tablet app</b> — your chats, code, images, Strata and system stats from your phone or iPad over Tailscale.</td>
</tr>
<tr>
<td valign="top"><b>Your other PCs</b> — share models between your PCs and watch every PC's load on System Monitoring.</td>
<td valign="top"><b>Strata</b> — start, watch and stop an installed Strata server from a title bar pill.</td>
<td valign="top"><b>Local API &amp; themes</b> — let your own apps use your workers; seven themes with accent colours.</td>
</tr>
</table>

<details>
<summary><b>Chat and Code</b></summary>

- Conversations sit in a sidebar; replies come back with headings, tables and code blocks. Switch tools on per conversation: web search, vision, tools and image generation.
- **Code chats keep running** when you switch to another chat; come back to see where they got to.
- **To-do card:** when a model works through a list, it shows above the message box with the item it is on. Fold it to the current item with its grab bar.
- **Empty replies:** if a model stops with an empty reply after using tools, it is asked once to continue.
- **Start project** is built for small models that lose their way in long tasks:
  - The Lead works through `PROJECT.md` one small, checkable item at a time.
  - The Reviewer checks the actual file changes and answers PASS or FAIL; only a PASS counts.
  - Finished items are written to `STATE.md`, so a stopped run picks up where it left off.
  - Old steps are summarized automatically, so a run can go for hours.
  - Commands run in a sandbox that asks before touching the network or other folders (unless you choose **Allow All**).

</details>

<details>
<summary><b>Workers and models</b></summary>

- Each worker gets its own model with its settings beside it. Save a setup as a preset and switch in one click.
- Workflows under **Settings > Models & Agents**: **Lead + Reviewer** (the default) or **Lead + Implementer + Reviewer**.
- **Model Hub:** browse Hugging Face models, see which fit your graphics card and memory, and download them.
- **Remote API (optional):** any worker can use a hosted model through OpenRouter or another provider with your own key. Sort by price, pick which providers may serve it, and set a price limit. Local and hosted workers can be mixed.
- **Unload all models** in the title bar frees everything that is loaded: chat models, the image model, speech models and Strata.

</details>

<details>
<summary><b>Images and Text to Speech</b></summary>

- **Images:** make pictures with local image models or with hosted image models, on the Images page (gallery and full control) or by asking in any chat.
- **Text to Speech** page, in four sub-tabs:
  - **Studio:** type or paste text, pick a voice, press Speak, and export an MP3 to `%APPDATA%\Agent Orchestrator\TTS_Output`.
  - **Voices:** Kokoro voice builds, your custom voices, the voice library, and the optional Chatterbox install and voice maker.
  - **Reading & playback:** voice, speed, volume and how replies and calls are read aloud.
  - **Dictation:** the speech model and microphone.
- **Dictation** puts your words in the message box, ready to edit; nothing is sent until you press Send. **Push to talk** uses F8 by default (**Settings > Controls**). **Voice calls** are a spoken back-and-forth you can interrupt at any time.
- All speech runs on your PC. No voice or text goes to an online speech service.

</details>

<details>
<summary><b>Memory, Knowledge and Learning</b></summary>

- **Memory:** tell the app something once and it remembers in later chats. The Memory & Knowledge page lists every item to add, edit or delete. Memory is used only with models on your PC; once a chat has used it, a hosted model can't continue that chat.
- **Knowledge:** add news feeds or any web page. Feeds are fetched when the app starts (unless fetched in the last 30 minutes) and every 24 hours while it is open, or press **Fetch now**. Answers can say where a fact came from and when. It starts with BBC World and Hacker News; remove them and add your own.
- **Learning:** a local student model works on tasks and is graded, then trains on what it got right during the hours you set. Each new build must pass an exam before it goes live, and you can roll back to an earlier build. Training needs an optional runtime (about 3.5 GB, installed from the page) and uses the GPU while it runs. Runs start by hand for now.

</details>

<details>
<summary><b>Browser, search and skills</b></summary>

- **Built-in browser:** models open pages, read them (including with JavaScript), take screenshots, and click, type and scroll with a mouse and keyboard of their own. Reading a page with JavaScript asks once per site, unless the chat is on **Allow All**.
- **Web search:** DuckDuckGo, falling back to Bing.
- **Computer use** (off by default): approve the programs a model may use, and it can work in one window with your real mouse and keyboard. Press Esc to stop it.
- **Skills:** reusable instructions you switch on per conversation, from the Skills page.

</details>

<details>
<summary><b>Phone and tablet app, and your other PCs</b></summary>

- **Phone app:** opens in the phone's browser and can sit on the home screen. The work keeps running on your PC. It has chats, Code, Images, Skills, Knowledge, System Monitoring, Settings, Start/Stop Strata and Unload all models. On an iPad it uses the full width with a pinned sidebar. Turn it sideways for tabs down the side. If you have more than one PC, switch between them from the menu.
- **Set it up:** install [Tailscale](https://tailscale.com) on your PC and phone with the same account, switch on **Settings > Connections > Phone app over Tailscale**, scan the QR code, then use **Add to Home screen**. Only your own Tailscale account can open it, and it is never exposed to the public internet. See [Phone app](docs/phone-app.md).
- **Share models:** **Settings > Connections > Share models with my other PCs** runs one PC's models (chat and image) for the app on your other PCs over Tailscale. The other PC lists them on the Remote API page under Primary PC.
- **System Monitoring:** a live CPU, RAM and GPU card for this PC and your other PCs on Tailscale.
- **Strata:** if Strata (a separate local inference server) is installed, the **Strata** pill in the title bar starts it with your Vision, Projection and Context (128k to 256k) choices, shows its status, and stops it. A connected PC or the phone can start it on the primary PC.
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
<td align="center"><a href="docs/images/project.png"><img src="docs/images/project.png" width="260" alt="A project run: the Lead works an item, the Reviewer checks it"></a><br><sub>Project run</sub></td>
<td align="center"><a href="docs/images/search.png"><img src="docs/images/search.png" width="260" alt="Search across every conversation"></a><br><sub>Search</sub></td>
<td align="center"><a href="docs/images/workers.png"><img src="docs/images/workers.png" width="260" alt="Model Settings: each worker with its own model"></a><br><sub>Workers</sub></td>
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
<td></td>
</tr>
<tr>
<td align="center"><a href="docs/images/strata-pill.png"><img src="docs/images/strata-pill.png" width="260" alt="The Strata status pill and its start panel"></a><br><sub>Strata pill</sub></td>
<td align="center"><a href="docs/images/todo-card.png"><img src="docs/images/todo-card.png" width="260" alt="The model's to-do list above the message box"></a><br><sub>To-do card</sub></td>
<td align="center"><a href="docs/images/dialog-dim.png"><img src="docs/images/dialog-dim.png" width="260" alt="A dialog with the app dimmed and blurred behind it"></a><br><sub>Dialogs</sub></td>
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
<td align="center"><a href="docs/images/phone-chats.png"><img src="docs/images/phone-chats.png" width="180" alt="Phone: chats list"></a><br><sub>Chats</sub></td>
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
<td align="center"><a href="docs/images/phone-drawer.png"><img src="docs/images/phone-drawer.png" width="180" alt="Phone: the menu with your PCs, System monitoring and Knowledge"></a><br><sub>Menu</sub></td>
<td align="center"><a href="docs/images/phone-strata.png"><img src="docs/images/phone-strata.png" width="180" alt="Phone: Start Strata with Vision, Projection and Context"></a><br><sub>Start Strata</sub></td>
<td align="center"><a href="docs/images/phone-system.png"><img src="docs/images/phone-system.png" width="180" alt="Phone: System Monitoring"></a><br><sub>System Monitoring</sub></td>
</tr>
</table>

<table>
<tr>
<td align="center"><a href="docs/images/ipad-hero.png"><img src="docs/images/ipad-hero.png" width="390" alt="iPad, landscape: chat with the sidebar pinned"></a><br><sub>iPad</sub></td>
<td align="center"><a href="docs/images/ipad-portrait-chat.png"><img src="docs/images/ipad-portrait-chat.png" width="300" alt="iPad, portrait: a chat"></a><br><sub>iPad portrait</sub></td>
</tr>
<tr>
<td align="center"><a href="docs/images/ipad-landscape-code.png"><img src="docs/images/ipad-landscape-code.png" width="390" alt="iPad, landscape: a Code conversation with its files"></a><br><sub>iPad Code</sub></td>
</tr>
</table>

</details>

## Agent setup

> [!TIP]
> **The quickest way in.** Already using Claude Code, Codex, Gemini CLI or another AI coding agent? Pick an option below, open **Show the prompt**, copy it into your agent and answer its questions as it goes. It installs and configures everything, then walks you through the few steps only you can do, one at a time.

---

| | **Local only** | **Full setup** |
|---|:-:|:-:|
| Chat, Code, Images, Text to Speech | ✓ | ✓ |
| Phone & iPad app | — | ✓ |
| Share models with your other PCs | — | ✓ |
| Strata | — | ✓ |
| Hosted models (Remote API) | later | ✓ |
| Accounts to sign in to | none | Tailscale |

---

### Option 1 · Local only (simplest)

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
   If Y-LAI_Lab\dist\Agent Orchestrator.exe is a tiny text file (an LFS pointer), run `git lfs pull` in the folder.
3. Hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory. With no NVIDIA card, models run more slowly on another GPU or the CPU.
4. Starter models, about 6 GB (ask first). They go to the Hugging Face cache, where the app finds them:
   python -m pip install -U huggingface_hub
   hf download unsloth/Qwen3.5-4B-GGUF --include "*Q4_K_M*"
   hf download unsloth/Phi-4-mini-instruct-GGUF --include "*Q5_K_M*"
   (No `hf` command? Use `huggingface-cli download` with the same arguments.) If I would rather choose my own, skip this.
5. Start Y-LAI_Lab\dist\Agent Orchestrator.exe.

After the first launch, walk me through the rest one step at a time, and wait for me to confirm each before the next:
- Settings (the gear at the bottom left) > System > Download llama-server. It installs the engine that runs the models (CUDA, Vulkan or CPU, for my hardware).
- If I skipped step 4: the Model Hub (sidebar, under Model Control) to find and download a first model that fits my graphics card.
- Press New to start a chat, or + beside CODE to work in a folder.
- Tell me plainly what stays on this PC (models, chats, code, memory, voice, images) and what uses the internet, only when I use it: hosted models on the Remote API page, web search, the built-in browser, knowledge feeds and pages, and downloads.
- Only point me to these for later, do not set them up: hosted models on the Remote API page (pick a service such as OpenRouter and paste its key in the API key box; Key help says where to get one); the phone app (Settings > Connections > Phone app over Tailscale) and Settings > Connections > Share models with my other PCs, which both need Tailscale (the README's full feature set setup covers them).
Finish with a short summary: what was installed, where the app is, and how to update it (close the app, then `git pull` in the Y-LAI_Lab folder).
```

</details>

---

### Option 2 · Full setup (phone, other PCs, Strata)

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
   If Y-LAI_Lab\dist\Agent Orchestrator.exe is a tiny text file (an LFS pointer), run `git lfs pull` in the folder.
3. Hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory.
4. Starter models, about 6 GB (ask first), into the Hugging Face cache, where the app finds them:
   python -m pip install -U huggingface_hub
   hf download unsloth/Qwen3.5-4B-GGUF --include "*Q4_K_M*"
   hf download unsloth/Phi-4-mini-instruct-GGUF --include "*Q5_K_M*"
   (No `hf` command? Use `huggingface-cli download` with the same arguments.)
5. Strata (skip if I don't use it). It is a separate local inference server, not part of this repo. Ask me whether I have it and where I got it; never guess a download address, and install it only with Strata's own installer or instructions. Then check that `strata.cmd` is on PATH (the app looks for it there), that `strata profile list` shows a profile, and that `strata launch --list-presets` shows a preset (`strata launch` makes one).
6. Start Y-LAI_Lab\dist\Agent Orchestrator.exe.

After the first launch, walk me through the rest one step at a time, and wait for me to confirm each before the next:
- Settings (the gear at the bottom left) > System > Download llama-server.
- Tailscale: I sign in on this PC, then install Tailscale on my phone and sign in to the same account. In the Tailscale admin console, HTTPS certificates and Serve must be on for my tailnet.
- Settings > Connections > Phone app over Tailscale: switch it on (if Tailscale reports a problem, the line under it says what, with an Enable Serve link when there is one). Open the address, or scan the QR code, on my phone, then add it to the home screen: the browser menu > Add to Home screen (Android), or Share > Add to Home Screen (iPhone).
- Settings > General > Start with Windows, so the app keeps running in the tray for the phone.
- A second PC, if I have one: here, Settings > Connections > Share models with my other PCs, then Copy the connection code; on the other PC (Tailscale and the app set up the same way), paste it under Connect to another PC and press Connect. The code is a key: keep it private.
- Strata: the Strata pill in the title bar starts it with Vision, Projection and Context (a first load can take many minutes) and stops it. To chat with it on this PC, add a custom worker (the + by the worker tabs) named Flash Next Fast; then on the Remote API page pick Custom URL, enter Strata's address with /v1 (its api_url, often http://127.0.0.1:8080/v1), press Load models, name the key variable STRATA_API_KEY, paste Strata's key, and Apply to that worker. A connected PC gets its own Flash Next Fast worker the first time it starts Strata.
- Hosted models, if I want them: on the Remote API page pick a service (OpenRouter, OpenAI, Groq and others), a model, and Apply to an agent; I paste the key in the API key box (Key help says where to get one). Keys stay encrypted on this PC.
- Tell me plainly what stays local and what leaves the PC: models, chats, code, memory, voice and images stay here; the phone app and model sharing go only between my own devices, encrypted by Tailscale; hosted models on the Remote API page, web search, the built-in browser, knowledge feeds and pages, and downloads use the internet when I use them.
Finish with a short summary: what was installed, where the app is, and how to update it (close the app, then `git pull` in the Y-LAI_Lab folder).
```

</details>

## Manual install

**You need:** Windows 10 or 11, [Git](https://git-scm.com/download/win) with [Git LFS](https://git-lfs.com) (the `.exe` is stored with LFS), and [Python 3.11 or newer](https://www.python.org/downloads/) on your `PATH`. A graphics card helps a lot; the default setup uses small models that fit in a few GB of video memory.

1. Download the code:

   ```powershell
   git lfs install
   git clone https://github.com/An0sTheGreat/Y-LAI_Lab.git
   ```

2. Open `Y-LAI_Lab\dist\Agent Orchestrator.exe`. There's no installer.
3. Open **Settings** (the gear at the bottom left) **> System** and press **Download llama-server**. The app picks the right build (CUDA, Vulkan or CPU) for your hardware.
4. Get a model from the **Model Hub**, or use one you have. Models in your Hugging Face cache, or in a models folder you add, are found automatically.
5. Press **New** to start a chat, or **+** beside CODE to work in a folder.

**Updating:** close the app and run `git pull` in the `Y-LAI_Lab` folder. There is no auto-updater; stay on your version as long as you like.

## Privacy

- **Local by default.** Models run on your PC, and your chats, code, memory, voice and images are stored on your PC.
- **No account, no telemetry, no auto-updater.**
- **Your own devices, encrypted.** The phone app, model sharing and System Monitoring travel between your devices over Tailscale, which encrypts the traffic, and only your own Tailscale account is let in.
- **Online features are opt-in, and named.** These do use the internet when you use them: hosted models on the Remote API page (OpenRouter and other providers), web search, the built-in browser, fetching knowledge feeds and pages, and downloads (models from Hugging Face, llama-server and runtimes).
- **Your memory stays local.** It is never sent to a hosted model, and once a chat has used it, a hosted model can't continue that chat.

## Docs

- [Reference](docs/reference.md): every feature, setting and command-line option in detail
- [Phone app](docs/phone-app.md): what it needs, how it's secured, and what stays on the PC
- **Ideas:** [Discussions > Ideas](https://github.com/An0sTheGreat/Y-LAI_Lab/discussions/categories/ideas) · **Bugs:** [open an issue](https://github.com/An0sTheGreat/Y-LAI_Lab/issues/new/choose) · **Questions:** [Discussions](https://github.com/An0sTheGreat/Y-LAI_Lab/discussions)

<details>
<summary><b>Credits and screenshots</b></summary>

The app ships with three open fonts, [Inter](https://rsms.me/inter/), [Newsreader](https://github.com/productiontype/Newsreader) and [JetBrains Mono](https://www.jetbrains.com/lp/mono/), under the SIL Open Font License (`launcher/AgentOrchestrator/Fonts`). The model makers' logos on the Remote API page come from [LobeHub Icons](https://github.com/lobehub/lobe-icons) (MIT); the logos belong to their owners and only identify a model's maker (`launcher/AgentOrchestrator/Assets/Vendors/NOTICE.md`).

The desktop screenshots come from the app itself: `"Agent Orchestrator.exe" --screenshots <folder>` renders them off-screen at 1920x1080 from a folder of sample data (`AGENT_ORCHESTRATOR_DATA`).

</details>
