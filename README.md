<p align="center"><img src="docs/assets/ylai-banner.png" alt="Y-LAI Lab: Your AI. Your hardware. Nobody else's business." width="100%"></p>

# Agent Orchestrator

**A desktop app that turns the AI models on your own PC into a team: they chat with you, write code, make pictures and talk, all without your data leaving your computer.**

![Agent Orchestrator in the Graphite theme: a conversation with headings, a list, a table and a code block](docs/images/chat-Graphite.png)

Big cloud AI is impressive, but it costs money, sends your work somewhere else, and changes without asking. Agent Orchestrator runs the models already on your PC and gives them what they need to be useful: tools, a sandbox, a web browser, memory and a workflow. A **Lead** plans the work, an optional **Implementer** writes the code, and a **Reviewer** checks every finished step before the next one starts. You describe what you want in plain words and watch it happen, or just chat.

## Have your AI agent set it up

Already using Claude Code, Codex, Gemini CLI or another AI coding agent on your PC? Let it do the whole setup. Press the copy button at the top right of the box below, paste it into your agent, and answer its questions as it goes. Prefer to do it yourself? See [Installation](#installation).

```text
Please set up Agent Orchestrator (https://github.com/An0sTheGreat/agent-orchestrator) on this Windows PC for me.
Work one step at a time, tell me what you are doing, and ask me before anything that downloads large files or needs admin rights.

1. Prerequisites. Check for each one, and install only what is missing with winget:
   - Git:            winget install --id Git.Git -e
   - Git LFS:        winget install --id GitHub.GitLFS -e
   - Python 3.11+:   winget install --id Python.Python.3.12 -e   (it must be on PATH)
   After installing, open a fresh shell so PATH updates apply, then confirm `git --version`, `git lfs version` and `python --version`.

2. Get the app. Ask me which folder to put it in (suggest my user folder), then run there:
   git lfs install
   git clone https://github.com/An0sTheGreat/agent-orchestrator.git
   Check that agent-orchestrator\dist\Agent Orchestrator.exe is several MB. If it is a tiny text file (an LFS pointer), run `git lfs pull` inside the folder.

3. Check my hardware. Run `nvidia-smi` if it exists and tell me my graphics card and its memory. If there is no NVIDIA card, tell me the models will run more slowly on another GPU or the CPU.

4. Download the starter models into the Hugging Face cache, where the app finds them automatically. Tell me the total size (about 6 GB) and ask before starting:
   python -m pip install -U huggingface_hub
   hf download unsloth/Qwen3.5-4B-GGUF --include "*Q4_K_M*"
   hf download unsloth/Phi-4-mini-instruct-GGUF --include "*Q5_K_M*"
   (If the `hf` command is missing, use `huggingface-cli download` with the same arguments.)
   Optional, only if I want the three-worker workflow (Lead + Implementer + Reviewer), about 3 GB more:
   hf download unsloth/Qwen2.5-Coder-3B-Instruct-GGUF --include "*Q8_0*"

5. Start the app: agent-orchestrator\dist\Agent Orchestrator.exe

6. The last step happens inside the app. Ask me to do it, or do it yourself if you can control my screen:
   Settings (the gear at the bottom left) > System > Download llama-server.
   This installs the engine that runs the models. The app picks the right build (CUDA, Vulkan or CPU) for my hardware.

7. Finish with a short summary: what was installed, where the app is, and how to update it later
   (close the app, then run `git pull` in the agent-orchestrator folder).
```

## Contents

- [Have your AI agent set it up](#have-your-ai-agent-set-it-up)
- [Features at a glance](#features-at-a-glance)
- [Chat](#chat)
- [Code and Start project](#code-and-start-project)
- [Your workers and models](#your-workers-and-models)
- [Images](#images)
- [Voice](#voice)
- [Memory and Knowledge](#memory-and-knowledge)
- [Browser, search and skills](#browser-search-and-skills)
- [Themes](#themes)
- [Phone app](#phone-app)
- [Privacy](#privacy)
- [Installation](#installation)
- [Updating](#updating)
- [Suggestions and bug reports](#suggestions-and-bug-reports)
- [Learn more](#learn-more)

## Features at a glance

| Feature | What it does |
|---|---|
| **Chat** | Talk to your local models in a clean, Claude-like window. |
| **Code and Start project** | Point it at a folder and have a team of small models build a whole project, one reviewed step at a time. |
| **Workers** | Pick a model for each role (Lead, Implementer, Reviewer and your own), local or online. |
| **Model Hub** | Find and download models that fit your graphics card, inside the app. |
| **Images** | Make pictures with local image models or online ones, on their own page or right in a chat. |
| **Voice** | Speak your messages, hear replies read aloud, or hold a spoken conversation. |
| **Memory** | The app remembers what you tell it, and you can see, edit or delete every item. |
| **Knowledge** | Follow news feeds and web pages, and get answers that name their source and date. |
| **Browser** | A built-in browser the models can read, click and type in while you watch. |
| **Phone app** | Use your chats and projects from your phone, over your own private network. |
| **Local API** | Let your other apps use Agent Orchestrator the way they would use an online AI service. |

## Chat

Conversations sit in a sidebar, replies come back with headings, tables and code blocks, and a search box finds any old conversation in a moment. Switch tools on per conversation: web search, vision, tools and image generation.

![Search across every conversation](docs/images/search.png)

## Code and Start project

> **This is what Agent Orchestrator is built for.** Start project lets small local models, the kind that fit on one ordinary graphics card, finish big tasks on their own.

Small models write good code, but they lose their way in a long task: they forget what they already did, and an early mistake spoils everything after it. Start project is built around those limits:

- **One step at a time.** You describe the goal in a file called `PROJECT.md`. The Lead works through it one small, checkable item at a time.
- **Every step is reviewed.** When the Lead says an item is done, the Reviewer checks the actual file changes and answers PASS or FAIL. Only a PASS counts. A FAIL goes back with the problems to fix.
- **Progress is saved to disk.** Finished items are written to `STATE.md`, so nothing is lost or redone, and a stopped run picks up where it left off.
- **Long runs don't overflow.** Old steps are summarized automatically, so a run can go for hours.
- **Changes stay safe.** Commands run in a sandbox that asks before touching the network or other folders.

![The Code view, working inside a project folder](docs/images/code.png)

![A project run: the Lead works an item, the Reviewer checks it](docs/images/project.png)

## Your workers and models

Each worker (Lead, Implementer, Reviewer, and any you add) gets its own model, with its settings right beside it. Save a setup as a preset and switch in one click. Choose the workflow that suits your PC under **Settings > Models & Agents**:

- **Lead + Reviewer** (the default): the Lead does the work and the Reviewer approves each finished item.
- **Lead + Implementer + Reviewer**: the Lead plans, the Implementer writes the code, and the Reviewer checks it.

![Model Settings: each worker with its own model](docs/images/workers.png)

**Model Hub.** Browse models from Hugging Face, see at a glance which ones fit your graphics card and memory, and download them without leaving the app.

![The Model Hub](docs/images/model-hub.png)

**Online models when you want them.** Any worker can use an online model through OpenRouter instead. Sort by price, pick which providers may serve it, and set a price limit. Local and online workers can be mixed.

![The Remote API page](docs/images/remote-api.png)

## Images

Make pictures with local image models (Qwen-Image, FLUX, Z-Image and others) or with OpenRouter's image models. Use the Images page for a gallery and full control, or ask for a picture in any chat.

![The Images page](docs/images/images.png)

## Voice

- **Dictation:** press the microphone and speak. Your words appear in the message box, ready to edit and send. Nothing is sent until you press Send.
- **Push to talk:** hold a key to speak (F8 by default; change it under **Settings > Controls**).
- **Read aloud:** have any reply spoken, or every reply.
- **Voice calls:** a spoken back-and-forth with your models. Talk over a reply at any time to interrupt it.

Everything about speech lives on the **Text to Speech** page in the sidebar, in four sub-tabs:

- **Studio:** type or paste text, pick a voice and press Speak. Export it as an MP3 into `%APPDATA%\Agent Orchestrator\TTS_Output`, named `YYYY-MM-DD_HH-MM_<first words>` by default.
- **Voices:** the Kokoro voice builds, your custom voices and the voice library, plus the optional Chatterbox install and voice maker.
- **Reading & playback:** the voice, speed, volume and rules for how replies and calls are read aloud.
- **Dictation:** the speech model and the microphone.

All speech is handled on your PC. No voice or text goes to an online speech service.

![A voice call in progress](docs/images/voice.png)

## Memory and Knowledge

**Memory.** Tell the app something once ("I prefer Python for scripts") and it remembers in later chats. The Memory & Knowledge page lists every item, and you can add, edit or delete any of them. A deleted item is gone from the next chat. Memory is used only with models running on your PC and is never sent to an online model.

![The Memory page](docs/images/memory.png)

**Knowledge.** Add news feeds or any web page, and press **Fetch now**. The app stores what it reads with its source and date, so answers can say where a fact came from and when. It starts with BBC World and Hacker News, and you can remove those and add your own.

![The Knowledge page](docs/images/knowledge.png)

## Browser, search and skills

- **Built-in browser:** the models can open pages, read them, take screenshots, and click, type and scroll with a mouse and keyboard of their own. Yours stay free, and you see the same tabs they do.
- **Computer use** (off by default): approve the programs a model may use, and it can work in one window with your real mouse and keyboard. Press Esc to stop it at any time.
- **Skills:** reusable instructions you switch on per conversation, from the Skills page.

![The built-in browser beside a Code conversation](docs/images/browser.png)

![The Skills page](docs/images/skills.png)

## Themes

Seven themes, each with its own accent colour: Graphite (the default), Dark Parchment, Parchment, OLED, Liquid Glass, Track Gold and Flat.

| | |
|---|---|
| ![Dark Parchment](docs/images/chat-ParchmentDark.png) | ![Parchment](docs/images/chat-Parchment.png) |
| ![OLED](docs/images/chat-Oled.png) | ![Liquid Glass](docs/images/chat-Glass.png) |

![Settings: themes and accent colours](docs/images/settings-appearance.png)

## Phone app

Use Agent Orchestrator from your phone. It opens in the phone's browser and can sit on your home screen like a normal app. The work keeps running on your PC, and the phone shows it. If you have more than one PC, switch between them from the menu.

![The phone app, upright and sideways](docs/images/phone-hero.png)

| Chats | A chat | Code | Settings |
|:---:|:---:|:---:|:---:|
| ![Chats list](docs/images/phone-chats.png) | ![A chat](docs/images/phone-chat.png) | ![Code](docs/images/phone-code.png) | ![Settings](docs/images/phone-settings.png) |

Turn the phone sideways for a wider layout with the tabs down the side:

![A chat in landscape](docs/images/phone-landscape-chat.png)

![Code in landscape](docs/images/phone-landscape-code.png)

**Set it up in three steps:**

1. Install [Tailscale](https://tailscale.com) on your PC and your phone, and sign in to the same account on both.
2. In the desktop app, open **Settings > General** and switch on **Phone app over Tailscale**.
3. Scan the QR code it shows with your phone, then use your browser's **Add to Home screen**.

Only your own Tailscale account can open it, and it is never exposed to the public internet. See [Phone app](docs/phone-app.md) for details.

## Privacy

- **Everything runs on your PC.** Your models, code, chats, memory and voice stay on your machine.
- **No account, no telemetry, no auto-updater.** A new version arrives only when you choose to update.
- **Online services are optional.** Web search, online models and fetching feeds are off unless you turn them on.
- **Your memory never goes online.** Once a chat has used your memory, an online model can't continue that chat.

## Installation

### What you need

- Windows 10 or 11
- [Git](https://git-scm.com/download/win) with [Git LFS](https://git-lfs.com) (the app's `.exe` is stored with LFS)
- [Python 3.11 or newer](https://www.python.org/downloads/), added to your `PATH`
- A graphics card helps a lot. The default setup uses small models that fit in a few GB of video memory.

### Steps

1. Download the code:

   ```powershell
   git lfs install
   git clone https://github.com/An0sTheGreat/agent-orchestrator.git
   ```

2. Open `agent-orchestrator\dist\Agent Orchestrator.exe`. There's no installer and nothing else to set up.
3. Open **Settings** (the gear at the bottom left) **> System** and press **Download llama-server**. This is the engine that runs the models, and the app picks the right version for your hardware.
4. Get a model from the **Model Hub**, or use one you already have. Models in your Hugging Face cache, or in a models folder you choose, are found automatically.
5. Press **New** to start a chat, or **+** beside CODE to work in a folder.

## Updating

Close the app and run this in the `agent-orchestrator` folder:

```powershell
git pull
```

That's the whole update. If you're happy with your version, you can stay on it as long as you like.

## Suggestions and bug reports

- **Have an idea?** Post it in [Discussions > Ideas](https://github.com/An0sTheGreat/agent-orchestrator/discussions/categories/ideas).
- **Found a bug?** Open an [issue](https://github.com/An0sTheGreat/agent-orchestrator/issues/new/choose). The form asks for the few details that help most.
- **Questions or show-and-tell?** Head to [Discussions](https://github.com/An0sTheGreat/agent-orchestrator/discussions).

## Learn more

- [Reference](docs/reference.md): every feature, setting and command-line option in detail
- [Phone app](docs/phone-app.md): what it needs, how it's secured, and what stays on the PC

The app ships with three open fonts, [Inter](https://rsms.me/inter/), [Newsreader](https://github.com/productiontype/Newsreader) and [JetBrains Mono](https://www.jetbrains.com/lp/mono/), under the SIL Open Font License (`launcher/AgentOrchestrator/Fonts`). The model makers' logos on the Remote API page come from [LobeHub Icons](https://github.com/lobehub/lobe-icons) (MIT); the logos belong to their owners and only identify a model's maker (`launcher/AgentOrchestrator/Assets/Vendors/NOTICE.md`).

The desktop screenshots come from the app itself: `"Agent Orchestrator.exe" --screenshots <folder>` renders them off-screen at 1920x1080 from a folder of sample data (`AGENT_ORCHESTRATOR_DATA`).
