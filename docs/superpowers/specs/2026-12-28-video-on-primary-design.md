# Videos rendered on the primary PC — design

Approved by the owner 2026-12-28 ("Build it").

## Why

A connected (synced) PC uses the primary PC's picture models over the share link, but video generation only works with a
ComfyUI and LTX 2.5 models on the PC itself. On a connected PC without them, chats get no generate_video tool and the model
improvised (installing ffmpeg, making stills); the Img/Video Gen popover's VRAM estimate also used the connected PC's own
9 GB card. Goal: a connected PC renders videos on the primary PC, exactly as it already makes pictures there.

## Goals

- The primary PC serves two new share routes (same key and listener as `/images/generate`, ImageShare.Server):
  - `GET /videos/info` → `{ready, reason, totalGb, fixedGb, perMpFrameGb, maxSeconds}`: the primary's VideoReady and its
    GPU total (LauncherLogic.GpuMemoryBytes) and VideoGen's VRAM constants.
  - `POST /videos/generate` with a job `{prompt, negative, seconds, fps, seed, aspect, megapixels, firstFrame?, firstFrameName?}`
    (firstFrame: the picture's bytes, base64). It runs on the primary's own video queue (so it never overlaps the
    primary's own videos or pictures; the queue already frees and restores the primary's GPU), streams the same NDJSON
    progress lines as pictures (`{"progress","status"}`, the queue's real step text and percent), and ends with
    `{"video": base64 mp4, "seed", "width", "height"}` or `{"error","status"}`. The primary keeps no copy: the render goes to a
    temp folder that is deleted, and it is not added to the primary's Videos gallery. A dropped connection cancels that job
    only. Not ready → 409 with VideoReady's reason. The body may be larger than MaxBody (a first frame): use the larger limit
    the skills/sync routes use.
- The connected PC picks where videos render: setting `VideoGen.RenderOn` = `"auto"` (default) | `"this"` | `"primary"`.
  Auto: this PC when VideoReady, else the primary PC when connected (`_settings.ShareHost` non-empty) and its
  `/videos/info` says ready. The info is fetched when the Video Generation tab or the Img/Video Gen popover opens and when the
  connection changes, cached, never on every keystroke.
- On a connected PC rendering on the primary:
  - Chats get generate_video (MainWindow.Extras.cs gates on the chosen source being ready, not only local VideoReady).
  - The video queue renders each job on the primary instead of starting ComfyUI: no local GPU freeing, no ComfyUI start; the
    job's frame is sent with it; progress shows on the tab, the chat's "Making a video" card and the web app as now
    (prefixed "Primary PC: " like pictures). The mp4 is saved in this PC's videos folder with the usual .json sidecar
    (prompt, negative, seconds, fps, seed, firstFrame), shown in the gallery, inline in the chat, and on the web app, and the
    chat result is VideoGen.ChatResult as today. Cancel cancels the request.
  - The VRAM estimate (tab, popover, web app) uses the primary's totalGb.
  - The Video Generation tab says where it renders ("Renders on the primary PC (<host>)"); Generate works without local
    setup. When both this PC and the primary can render, a "Render on: This PC / Primary PC" choice shows; otherwise none.
- A primary on an older app (404 on `/videos/info` or `/videos/generate`): "Update the primary PC's app to make videos there."
  Unreachable / wrong key: the existing ImageShare.ErrorText / CannotReach wording.

## Non-goals

- No change to local rendering, the workflow, or the VRAM constants.
- No video model choice (LTX 2.5 only, as today). No streaming of partial video. No upload of the video back to the primary.

## Constraints

- Follow the picture-share code's shape (ImageShare.cs routes and client, MainWindow.Share.cs handlers, heartbeat streaming).
- The share key and Tailscale identity rules are unchanged; the HF token never travels.
- Public repo: no personal details in code, comments or tests.
- Tests: ImageShare.SelfTest-style loopback tests for the routes and client; the video smoke (`--video-smoke`, FakeComfy)
  for the primary handler and the connected queue against a fake primary. Each fix pinned by a test that fails without it.

## Approaches

1. Share route on the primary, connected queue calls it (chosen): mirrors pictures, reuses the primary's queue and GPU
   handling, one place renders.
2. Remote ComfyUI: expose the primary's ComfyUI port to the connected PC. Rejected: bypasses the primary's queue and GPU
   freeing, and ComfyUI starts/stops per run.
3. Hand the whole chat turn to the primary. Rejected: the connected PC's chat, files and tools must stay local.

## Left to the builder

Exact record/field names, how the queue marks a share job (flag on QueuedVideo, temp out folder), the info cache's shape,
and the tab's layout details, within the rules above.
