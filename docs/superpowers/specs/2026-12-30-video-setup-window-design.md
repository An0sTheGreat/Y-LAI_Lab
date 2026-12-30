# Video tab: one-window setup for new users

## Why
A new user has to find the Source section, install ComfyUI, download each model's files and maybe add Sage Attention, all
from separate buttons. The owner wants one place: pick the model, press one button, review what is needed, download it.

## What the user sees
- **Setup card** at the top of the Video tab while this PC can't render the picked model (no ComfyUI, or files missing) and
  videos don't render on a primary PC: "Set up video generation", a model picker (LTX 2.5, LTX 2.5 uncensored, MiniMax H3; the
  same setting as the Source picker) and **Download all required files**.
- **The setup window** (the app's themed DialogShell) lists only what is still needed, each row with its size and its own button:
  - ComfyUI (the pinned portable package), only when no engine is installed or chosen;
  - each missing model file of the picked model and encoder (and H3's reference build when Split is on);
  - Sage Attention, marked optional, with a tick box (off by default), only when ComfyUI lacks it.
  Anything already installed is not listed, so a later model shows only its own files.
- The foot shows the total size and the free space on the target drive, a progress bar and status line, and **Download all**
  and **Cancel**. Download all runs ComfyUI, then the files, then Sage Attention if ticked, stopping at the first failure.
  Cancel stops what is running and closes; the × closes and leaves a running step going (the tab shows its progress).
- A model file can't download before ComfyUI is there (its folder is ComfyUI's): its button waits, Download all orders it.
- A gated file Hugging Face refuses shows the licence link and a token box in the window; saving the token tries again.
- **Phone:** the same list as a sheet from the Videos page's setup card, with the same per-item buttons, Download all and Cancel.

## Approaches
1. **A window over the existing steps (picked).** The install, download and Sage steps exist (VideoSetup, RunVideoSetupAsync);
   the window lists what VideoSetup reports missing and calls them, plus a one-file download. Least new code; one runner.
2. A new download manager with parallel per-file queues: more control, but a second runner beside the tab's, and the hub
   downloader already resumes and reports.
3. A wizard of pages (engine, then models, then extras): more clicks for the same steps.

## Left to the builder
Row layout and wording within the app's look; how progress maps to rows (one bar for the running step is enough).
