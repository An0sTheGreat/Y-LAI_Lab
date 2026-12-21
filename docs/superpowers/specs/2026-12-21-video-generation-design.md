# Video generation (LTX 2.5 through ComfyUI) — design

Approved in conversation 2026-12-21 (build summary, then the owner's changes). This document writes that down for the planner.

## Intent

The owner already makes good LTX 2.5 videos in Comfy Desktop, and wants Y-LAI Lab to make them without opening Comfy Desktop:
from a Video Generation tab, and from any chat or Code chat by asking for one ("animate this picture", "make a video of…").
The phone/web app gets the same feature. Other PCs (the owner's laptop, anyone using the public app) set up ComfyUI and the
model files from the tab itself, so the app download stays one small exe.

## Goals

1. **Video Generation tab** (desktop), laid out nearly identically to the Images tab (Image Generation page,
   `MainWindow.ImageGen.cs` `BuildImagesPage`): the same header, a left card of sections, a right column with the stage,
   progress bar, status row, VRAM hint and gallery card. See "The tab" below.
2. **`generate_video` chat tool** in Chat and Code chats, mirroring `generate_image`: the chat's models leave the GPU, the video
   renders, the video shows inline in the chat with a player, the chat's models come back.
3. **Every purpose that can generate images can generate videos, by default** (`prompts/purposes.json`: a purpose drops
   `generate_video` exactly where it drops `generate_image`).
4. **Setup from the tab:** find an existing ComfyUI (Comfy Desktop's), else install a pinned ComfyUI; list the model files, tick
   off the ones on disk, download the rest.
5. **Startup arguments:** a section where the user types extra ComfyUI launch flags (`--use-sage-attention` and others).
6. **ComfyUI shuts down after the video is saved**, to free the most memory, and the chat's models reload only after a short
   delay, so they never load while the server is still shutting down.
7. **Web app, full version:** a Video Generation page (setup, form, queue, progress, gallery, playback) and videos in web chats.

## Non-goals (this build)

- Other video models or workflows, a workflow picker, or importing ComfyUI workflows in general.
- LTX prompt enhance (the 5.2 GB `gemma4_e2b_it_int8_convrot` model is never needed or downloaded: the branch is removed).
- Extending, editing or stitching videos; video-to-video.
- AMD or Intel GPUs, and an FP8 model choice for pre-RTX-50 cards (the tab says the NVFP4 file is made for RTX 50-series).
- Making a video on another PC (the Images page's REMOTE PC / shared-model route), the Local API for apps, and Pi turns
  (a Pi turn's llama-server cannot be stopped mid-turn, the same reason `image_gen` is cut there, `orchestrator.py` ~7339).

## Anti-goals (a failure even if it works)

- Stopping, restarting or reconfiguring the owner's own Comfy Desktop or its running server.
- A ComfyUI process the app started still running after its job, or after the app exits.
- The chat's models loading while ComfyUI still holds the GPU.
- Multi-gigabyte downloads inside the app's own download or release.
- Personal details in the shipped workflow or the repo (public repo: blank the prompt and image name; no user paths).

## Constraints

- Windows, WPF .NET 8 launcher; Python engine (`engine/orchestrator.py`); web app in `launcher/AgentOrchestrator/web`.
- The workflow is the owner's API export (`LTX 2.5 Image to Video.json`, untracked, read-only). It uses core ComfyUI nodes only.
- Model files (sizes are exact, all `Lightricks/LTX-2.5` on Hugging Face, about 37 GB in total):

  | File | Folder | Bytes | Repo path |
  |---|---|---|---|
  | ltx-2.5-22b-distilled-transformer-nvfp4.safetensors | diffusion_models | 18721548408 | diffusion_models/ |
  | gemma4-12b-with-proj-ltx-2.5-comfy-int8-convrot.safetensors | text_encoders | 15372969374 | text_encoders/ |
  | ltx-2.5-video-vae-bf16.safetensors | vae | 1472223346 | vae/ |
  | ltx-2.5-audio-vae-bf16.safetensors | vae | 364866540 | vae/ |
  | ltx-2.5-latent-spatial-upscaler-x2-bf16-1.0.safetensors | latent_upscale_models | 995778752 | latent_upscale_models/ |

- ComfyUI's official Windows package: release v0.49.0, `ComfyUI_windows_portable_nvidia.7z`, 2061674932 bytes (Python and
  PyTorch included). Windows' own `tar.exe` (bsdtar 3.8.9, libarchive) is expected to read 7z; verify before relying on it.
- Comfy Desktop on the owner's PC runs ComfyUI 0.42.0 from its own venv (Python 3.12, torch cu130, sageattention, triton-windows)
  with a model-paths YAML under `%APPDATA%\Comfy Desktop\instance-model-paths\`, base path its models folder, and serves on
  port 8000 while Desktop is open.
- The owner's GPU memory is enough to run the workflow (tested in Comfy Desktop), so no memory-saving fallbacks are needed.

## Approaches (how ComfyUI gets onto a PC)

1. **The tab installs it — picked.** Use Comfy Desktop's ComfyUI where it's installed; otherwise a button downloads the pinned
   official package into the app's data folder. Models are checked and downloaded from the tab. The app download stays small,
   and the pin keeps ComfyUI updates from breaking the workflow.
2. **Ship ComfyUI in the app's download.** Ruled out: GitHub's 2 GB per-file cap, PyTorch with CUDA alone is about 3 GB, and
   every app update would re-handle multi-GB packages.
3. **Only use an existing ComfyUI.** Least work, but every other PC needs Comfy Desktop first, and Desktop's own updates could
   break the workflow. Its reuse of an existing install is folded into approach 1.

## The owner's decisions

- D1. Approach 1, reusing Comfy Desktop's install when found.
- D2. Unload the chat's models like image generation does; reload them when the video is done.
- D3. ComfyUI is shut down after the video is saved, before the chat's models reload, with a small delay after it exits.
- D4. Videos show inline in Chat and Code chats, and in the Video Generation tab's gallery.
- D5. The Video Generation tab looks nearly identical to the Images tab.
- D6. Every current purpose that can generate images gets `generate_video` by default.
- D7. A startup-arguments section, so users can turn on Sage Attention or other ComfyUI flags.
- D8. The web app is in scope as a full version.
- D9. Prompt enhance is left out (accepted with the build summary).
- D10. A Hugging Face token box in the tab (see "Settled after the builder check").

## How it works

### Finding or installing ComfyUI (the "video engine")

- **Comfy Desktop found:** read Desktop's config to find its ComfyUI folder (`main.py`), its venv's `python.exe` and its
  model-paths YAML. The app uses those files to start its own headless server; it never touches Desktop's settings.
- **Another existing ComfyUI:** a "Use another ComfyUI folder…" browse accepts a folder with `main.py` and a usable Python
  (a portable install's `python_embeded`, or a `.venv`). *(My call: covers manual and portable installs at little cost.)*
- **Nothing found:** "Install video engine" downloads the pinned package (progress, resumable where the downloader allows),
  checks its size, extracts it into `<DataRoot>\video-engine\`, and records the result. The app moves the pin only after testing.
- **Models:** the checklist shows each file with its size and a tick when present (in the engine's model folders, including
  Desktop's YAML paths). "Download missing" fetches the rest with the app's existing Hugging Face downloader, into a folder
  the user picks (default: the engine's `models` folder), then writes an extra-model-paths YAML that points ComfyUI there.
- Generate stays disabled, with the reason shown, until an engine and all five files are present.

### Startup arguments (D7)

- A "Startup arguments" text box in the tab's Advanced section, saved in settings, passed to ComfyUI before the app's own
  flags. The app's own flags (`--listen 127.0.0.1`, a free `--port`, `--extra-model-paths-config`, input/output folders,
  `--disable-auto-launch`) come last, so a conflicting user flag can't break the app's connection.
- *(My call:)* when the engine's Python already has `sageattention` (true for Desktop's venv), the box starts as
  `--use-sage-attention`; the user can edit it. An "Add Sage Attention" button pip-installs pinned `triton-windows` and
  `sageattention` into an app-installed engine's Python and adds the flag. If Triton can't be made to work in the portable
  package's embedded Python, the button is dropped from this build and the doc/changelog say so.
- If ComfyUI fails to start, the status row shows the last lines of its output (the usual cause: a bad flag).

### Making one video

1. **Fill the workflow.** The app ships a cleaned copy of the export (blank prompt, placeholder image name) the way
   `prompts/purposes.json` ships, and fills it by node id:
   - `398:376` Prompt ← prompt; `398:373` Negative Prompt ← negative.
   - `395` Load First Frame ← the uploaded first frame's name.
   - `398:362` Duration ← seconds; `398:361` Frame Rate ← fps.
   - `398:339` and `398:338` RandomNoise ← the seed (random when none is given; the seed used is saved with the video).
   - `75` SaveVideo `filename_prefix` ← an app prefix.
   - **Prompt enhance removed:** delete `398:393`, `398:380`, `398:383`, `398:382`, `398:381`; set `398:364.text` to
     `["398:376", 0]`. (ComfyUI validates every ancestor's combo inputs, so leaving the branch would require the Gemma file.)
   - **Text to video (no first frame):** set `398:363` Switch to Text to Video ← true and replace `395` with a core
     `EmptyImage` at the chosen aspect's size, so the size chain (`413:409` → `413:412` → Width/Height) still works.
   - Size follows the first frame (scaled to about 1 megapixel by `413:409`, then the latent upscaler doubles it).
2. **Free the GPU (D2).** The same path a picture takes: `FreeGpuForImageAsync` / `PaintForChatAsync` /
   `RestoreAfterImageAsync` in `MainWindow.ImageGen.cs`. Whatever a picture pushes off the GPU (the local chat server, Strata,
   Basalt, a shared chat model), a video pushes off too, and it comes back the same way. A loaded image model is stopped
   as well. In a chat turn, the engine calls `unload_models()` before `launcher_call("video", …)`, like `generate_image`.
3. **Start ComfyUI** (unless one is already serving, below), wait for `GET /system_stats`, upload the first frame with
   `POST /upload/image`, queue with `POST /prompt`, follow progress over `/ws`, then fetch the result through
   `/history/<id>` and `/view` into `<DataRoot>\videos\` with its settings (prompt, seed, duration, fps, first frame).
4. **Shut down and wait (D3).** After the last queued video is saved, the app's ComfyUI process (tracked by pid, never
   matched by name) is stopped, the app waits for it to exit, then waits a short delay (*my call: 3 seconds, one constant*)
   before restoring what step 2 pushed off and, in a chat turn, answering the engine so it reloads the chat model.
- **Comfy Desktop already serving** (Desktop open, its server answering): the job goes to Desktop's server, so two ComfyUIs
  never compete for the GPU. The app can't shut that server down (anti-goal), so it calls `POST /free` (unload models, free
  memory) instead, then the same delay. *(My call; it only applies while Desktop is open.)*
- **Cancel:** `POST /interrupt`, then the same shutdown. **App exit:** the app's ComfyUI process is stopped with it.
- **Pictures and videos never run at once:** a video waits for a running picture job, and pictures wait for a running video.
- Errors from `/prompt` (`node_errors`) or execution (`execution_error`) show in the status row or return to the chat as an
  `ERROR:` tool result; an out-of-memory error says so. No automatic retry.

### The tab (D5)

Same skeleton and styles as `BuildImagesPage`:

- **Header:** "Video Generation" title left, the model badge right ("LTX 2.5"). The Connection pill shows this PC only.
- **Left card sections:** a band (status notes and links: engine, models); **Model** (LTX 2.5; the engine line with Install
  / Use another folder; the model checklist with Download missing); **Prompts** (positive and negative, like Images);
  **Parameters** (first frame drop zone with Browse and Clear, Duration in seconds, Frame rate, Aspect for text to video);
  **Advanced** (collapsible: Seed, Startup arguments, Add Sage Attention, "Chats can make videos"); **Generate** (the same
  queue row as Images: Generate, queue count, Cancel).
- **Right column:** the stage (the selected or newest video playing in a `MediaElement`, with play/pause and a scrubber),
  the progress bar, status row, VRAM hint and the gallery (thumbnails; click plays it on the stage; context menu: Open,
  Show in folder, Use settings, Delete).
- **Defaults:** 10 s, 24 fps, random seed, 16:9 for text to video. Duration range 1–20 s *(my call; the tool caps it too)*.
- "Chats can make videos" *(my call, on by default)* lets a user turn the tool off without a new composer chip.

### Chats (D2, D4, D6)

- **Engine:** `video_gen_extras(request)` beside `image_gen_extras`: the `generate_video(prompt, image="", duration=None,
  negative="", seed=None, aspect="")` tool, its handler and a short system note. It is offered when the request carries
  `video_gen` (the launcher sends it when the engine and models are ready and "Chats can make videos" is on), on both
  surfaces (`orchestrator.py` ~5094 chat, ~6896 code), through `purpose_extras` like `generate_image`. `image` must be the
  full path of an existing picture (an attachment's or a generated picture's path).
- **Purposes:** add `generate_video` to `drop_chat` and `drop_code` wherever `generate_image` is listed (Coding, Web
  Development, Program Development, Code Review); Default, General Communications, Research and Images keep it. The
  Images purpose's role text gains one sentence about `generate_video`. A test pins the rule: for every purpose,
  `generate_video` is dropped exactly where `generate_image` is.
- **Labels:** `TOOL_PLAIN`/`TOOL_JOBS` entries; the launcher's step row ("Making a video", `MainWindow.CallStep.cs`) and
  tool-name lists (`MainWindow.Extras.cs`).
- **In the chat:** the video shows inline with a player the way a `generate_image` picture shows, is saved with the
  conversation the same way, and plays again when the chat is reopened. A progress line shows while it renders.

### Web app (D8)

- A Video Generation page (`web/js/videos.js`, a nav entry, styles following the approved web concept and the existing web
  Images page): setup status with Install, Use-another-folder is desktop-only, Download missing and Add Sage Attention;
  the form; queue; progress; gallery; playback with `<video>`.
- Routes beside `/api/images*` (`MainWindow.WebApp.cs` ~446): `GET /api/videos` (form settings, setup state, gallery),
  `GET /api/videos/status`, `POST /api/videos/generate`, `POST /api/videos/cancel`, `POST /api/videos/unqueue`,
  `POST /api/videos/setup` (install engine, download models, add Sage Attention), and `GET /api/videos/file?path=` serving
  MP4 **with HTTP Range (206) support** (iOS Safari will not play a `<video>` without it). A first frame from the phone
  uploads the way the web Images page sends a start picture.
- Web chats show chat videos with `<video>`, served through the same file route.

## Settled after the builder check

- **Comfy Desktop's ComfyUI (0.42.0) runs this workflow:** the owner built and ran it there. Desktop's install comes first
  (D1); the pinned package is for PCs without one. Both are tested: the real end-to-end uses Desktop's install, and the
  pinned install is tried once on the owner's PC in a scratch data folder, pointed at the existing model folder.
- **Not set up, or "Chats can make videos" off:** the launcher sends no `video_gen`, so the tool is simply not offered
  (as `generate_image` is absent with no image model). *(My call.)*
- **One video queue** shared by the tab, the web page and chat turns (as the web Images page shares the desktop queue);
  a chat's video runs next. Picture jobs and video jobs wait for each other. *(My call.)*
- **One gallery:** `<DataRoot>\videos\`, shared by desktop and web, kept until deleted. A phone's first frame follows the
  web Images page's upload limits. *(My call.)*
- **Sage Attention pins:** the versions Desktop runs (`sageattention` 1.0.6, `triton-windows` 3.6.x); startup flags are not
  validated before launch: a bad one shows ComfyUI's last output lines. *(My call.)*
- **Hugging Face access:** `Lightricks/LTX-2.5` is gated (a download without a token returns 401). The app's downloader
  (`ModelHubDownload.cs` `HubDownloader`) only reads `HF_TOKEN` / `HUGGING_FACE_HUB_TOKEN` and reports "Hugging Face
  refused the download (gated model or token needed)".
- **D10 (the owner): a token box in the tab.** When a model download is refused, the Model section shows a link to the
  licence page (`https://huggingface.co/Lightricks/LTX-2.5`, accept the terms, approved automatically) and a "Hugging Face
  token" box (masked). The token is saved with `ApiKeys.Save("HF_TOKEN", "Hugging Face", token)` (DPAPI, `keys.json`), which
  also puts it in the process environment, so `HubDownloader.EnvToken()` hands it to every download: video models, Images
  and Model Hub. The web page has the same box. The token is never shown back or logged.
- **Pins:** model revision `69ecadd4932572caf956135d41cbcdbd697aa442` of `Lightricks/LTX-2.5`; the package
  `https://github.com/Comfy-Org/ComfyUI/releases/download/v0.49.0/ComfyUI_windows_portable_nvidia.7z`, 2061674932 bytes,
  `sha256:e9b0c0ca2cb171082f814489e106e377aaa20034aa3a9acb3ffd32667e95405d`. `HubDownloader` with `folder:` set to the
  models folder keeps the repo's subfolders, which are already ComfyUI's folder names.

## What's left to the builder

- Reading Comfy Desktop's config files (the owner's PC is the reference case) and the shape of the Python path check.
- The progress mapping across the workflow's two samplers; thumbnails for the gallery (first frame or ComfyUI's preview).
- Where the cleaned workflow lives so it ships with the app; the settings fields' names.
- Verifying: `tar.exe` extracts the 7z; the pinned package runs this workflow (else pin the newest one that does); its torch
  build runs the NVFP4 model; `SaveVideo` output plays in WPF's `MediaElement` and in Safari.
- Tests: self-tests for workflow filling and stripping, the model checklist, argument assembly and Desktop detection (on a
  fake config); a web-route smoke like `MainWindow.WebImages.cs`'s, with a fake ComfyUI; one real end-to-end on the owner's
  PC (a 10-second video from a picture in the tab and from a chat, confirming ComfyUI exits before the chat model reloads).
