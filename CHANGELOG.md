# Changelog

What changed in each published version, newest first. The in-app updater shows the sections you missed. Each heading starts
with the first 7 characters of the commit the publish was built from (the commit named in "Publish the launcher built from
<sha>"), then the date: `## 1a2b3c4 — 2026-12-04`. Below it, short plain-language bullets under `### Desktop App` and
`### Web App` (the phone app), leaving out a heading with nothing under it. The updates window shows the two parts; older
sections without the headings show as they are.

## Next publish
### Desktop App
- The Storyboard counts only its shots: four shots and their ending picture say "of 4", not "of 5".

### Web App
- The Storyboard counts only its shots: four shots and their ending picture say "of 4", not "of 5".

## fc541d9 — 2027-01-01
### Desktop App
- The Storyboard keeps its shots on the page while their pictures are checked. Before, turning the page then hid them.
- A shot that is painted again because of a fault says so, and which try it is.
- A storyboard whose start picture was deleted opens and is saved again. Before, nothing you did on the Storyboard was kept after a restart.
- Cancel during such a repaint keeps the best picture so far, with the words it was painted from.
- The check no longer repaints a shot for how fire or energy burns, or for a sword that just touches it.

## 87d3888 — 2027-01-01
### Desktop App
- The Storyboard has a "How it works" button: a short guide to its steps, and to what makes a good video, such as writing "Cut to" where you want a new shot. It opens by itself the first time you go there.
- Super-handoff can continue the work in a new chat: it asks first, then starts the new chat with the handoff while you stay in this one.
- A shot you rewrite while the stills are being painted keeps your change. Before, its old description came back.
- When a picture still has a fault, the blue text beside it has a "Fix this" button that puts the fault in the change box for you.
- The Storyboard keeps the style of your first picture better: the writer describes its lines, shadows, contrast and wear, so later shots and empty landscapes don't turn soft.
- Lightning, fire and magic are described as burning energy, and something big above a person gets its own part of the picture, so it isn't a metal ball that is cut off at the top.
- When a picture is painted again because of a fault, its description is reworded as a whole. Before, the correction was added at the end and could contradict the rest.
- Krea 2's LoRA gets its trigger word also when the prompt already has the LoRA's tag.

## b13c316 — 2027-01-01
### Desktop App
- The Storyboard's Writer and the Video tab's Shot planner list Claude Opus 5.6 and Sonnet 5.6.

## a9d6141 — 2027-01-01
### Desktop App
- The local API for your apps can now use an agent set to Start with Basalt or Strata: requests go to that server while it runs, and say to start it in the app when it doesn't.
- The chat box shows a Basalt agent's own effort levels (such as Mistral 5 Nano's) before its model is loaded.

## d4b4338 — 2027-01-01
### Desktop App
- A film started from a chat has the whole graphics card: the model that plans its shots now leaves before the render, so the film starts and the chat answers sooner.

## 071520e — 2027-01-01
### Desktop App
- One sentence is now enough for a film. With MiniMax H3 and "Direct longer videos" on (it was "Split long videos into shots"), Generate writes a small story with its shots and camera moves, paints a picture for each shot, looks at every picture and repaints a faulty one, and renders it all in one pass. It works with a local shot planner that has vision, so nothing leaves your PC.
- Every character gets a picture of their own first, and each shot is painted from it, so faces and clothes stay the same from any side and with two people in the shot. They are on the Storyboard tab: drop your own picture on one to put a real design in the film.
- Chats that make videos use the same director: ask for a film in your own words.
- The Storyboard tab shows the film's shots, so you can change one and film it again. The storyboard you had before comes back with "Back to my storyboard".
- "Paint the stills" checks its pictures too, and repaints one with a wrong person, a missing object, an extra arm or the wrong framing. What it couldn't fix is written on the shot's card.
- A video with very quiet sound is brought to a normal level.
- When ComfyUI crashes during a video, it is started again and the video goes on by itself.
- A storyboard of up to 20 s now renders as one video instead of shot by shot, so the people, the place and the light stay the same throughout. Cuts land where your idea has them, and only there.
- A longer storyboard, or one at a Quality your graphics card can't hold for its whole length, is filmed in parts that meet at a cut. So a 20 s film at Quality 1.0 MP comes out at 1344x768 on a 16 GB card, in about twice the time.
- The Storyboard writer sees your picture (Claude, or a local model with vision) and plans the whole scene at once. A camera that follows, whips or pulls back stays in one shot.
- Characters you show in the first frame keep their looks in every shot too. Painting characters from a picture needs Krea 2 and a character reference (435 MB), which the Storyboard page offers to download when it is missing.
- The line under Quality shows the size a film really gets on your graphics card, and in how many parts it is made.
- A storyboard has one more picture: the one the video ends on.
- To change a shot of a storyboard written before this update, write the shots again first.
### Web App
- Generate on the phone makes a film from one sentence too, with MiniMax H3 and "Direct longer videos" on.
- The line under Quality shows the size a film really gets, and in how many parts it is made.
- The phone's Storyboard shows the ending picture as a card of its own.

## 14f95b1 — 2026-12-31
### Desktop App
- A Strata agent running DeepSeek-V4.1 or Muse Glimmer now offers its effort levels in the chat box: DeepSeek Off to Max, Muse Glimmer Low to Extra high.
- A big model on this PC (Strata or Basalt) no longer fails with "no reply from the model in 120s" while it reads a long first prompt: it gets the whole timeout, as the app's own llama-server does.
### Web App
- The phone app's shot cards have the "Picture at" list too, so you can see and change when each shot's picture happens.

## a45155c — 2026-12-31
### Desktop App
- A storyboard picture can now happen partway into its shot: the video runs into it instead of opening frozen on it. The writer picks the time for each shot, and each shot card has a "Picture at" list to change it.

## b04b7c8 — 2026-12-31
### Desktop App
- A picture you drop or pick for a storyboard shot or a video's first frame is now copied into the app's own pictures folder, so deleting or moving your file no longer drops it from the video.
### Web App
- Storyboard pictures sent from the phone are kept in the same pictures folder.

## 30a245c — 2026-12-31
### Desktop App
- Claude can be the writer in Storyboard and the shot planner in Video Generation: pick a model, then its effort. It uses your own Claude Code sign-in and plan, so Claude Code must be installed and signed in.
- Writing shots is quicker: the same background sound in two shots is no longer mistaken for a repeated action and sent back to the writer.
### Web App
- The writer and shot planner lists include the Claude models; their effort follows the desktop's setting.

## d67201b — 2026-12-31
### Desktop App
- Storyboard videos: each shot now starts on its own still, instead of flashing the first picture before jumping to it.
- Storyboard stills are now written as the moment each shot opens, before its action happens. Write and paint the shots again to get them.
- Storyboard keeps every camera direction: where your idea sends the camera to a second place, that becomes its own shot (5 s more, for videos of 20 s or less) instead of being crammed into one.

## 1a72b1d — 2026-12-31
### Desktop App
- Video Generation shows a sent storyboard's stills, labelled by shot, and locks the settings that would drop it (prompt, duration, first frame, model and shots).
- **Reset** on Video Generation takes the storyboard off the tab and unlocks them. The Storyboard tab keeps its board.
### Web App
- Use your own picture for any shot: tap Use my picture under its still, or drop one on it.
- Video Generation shows a storyboard sent from Storyboard: its stills by shot, with the prompt, length, first frame and the settings it needs locked until you tap Reset, as on the PC.

## 5e20a96 — 2026-12-31
### Desktop App
- Basalt 0.12 support: the Uncensored switch uses Basalt 0.12's new adapter flag (0.12 removed the old control-vector flags). It needs Basalt 0.12 or newer.
- Storyboard is saved as you work and comes back after a restart. Jobs still waiting in the queue are not kept.
- Drop your own picture onto a shot's thumbnail to use it as that shot's still.
- Storyboard's writer now puts the framing and the action first in each still's prompt, so the pictures follow the shot more closely.
### Web App
- New **Storyboard** screen in the menu, just above Video Generation: the same board as the PC's Storyboard tab, so you can start it on one and carry on on the other. Write the shots, paint the stills, queue repaints, camera changes and rewrites, tap a still to see it full screen, then send it to Video Generation.
- On an iPad on its side or a computer it shows the two halves with four shots a page; on a phone, one column with every shot.
- Start from your own picture straight from the phone; the shape follows the picture.
- Model Settings for a worker that runs on the primary PC's shared model now reads and saves its load settings (reasoning budget, context length and the rest) on the primary PC. Before, a change made on the phone never reached it.

## f6ab94e — 2026-12-31
### Desktop App
- Storyboard is laid out in two halves: your idea and what the writer wrote on the left, four shots a page on the right, with arrows for more.
- Paint, repaint, camera changes and rewrites now queue up, so you can keep working while pictures paint.
- Click any still to see it full screen in the app, with arrows through the others.
- New choices for the stills' shape and resolution, and video lengths of 25 and 30 seconds.

## 158ccab — 2026-12-31
### Desktop App
- New **Storyboard** tab, just above Video Generation. Say what should happen in your own words and pick a chat model to write it: it writes the look (or uses your picture's original prompt), the shots and a camera for each. Change a camera or ask for a change, paint the stills with your Images page model, then send it all to Video Generation.
- Storyboard is no longer a chat tool.

## 34bf3ad — 2026-12-31
### Desktop App
- Model Settings: DeepSeek-V4.1 is listed by name and starts with its own family's settings in Strata.

## f15e3d2 — 2026-12-31
### Desktop App
- Storyboard: stills are now painted 16:9, the video's shape, even with Auto Aspect off. On a tall 9:16 canvas the image model stacked three frames into one picture.
- Storyboard: the shot planner now writes a short prompt of its own for each still, meant to stop a close-up painting the character twice. Ask for the storyboard again to repaint saved stills.

## 5537045 — 2026-12-31
### Desktop App
- Storyboard: the stills now show each cut's own camera angle (they were painted over the first frame, so they all looked alike), and the chat no longer stops with "Cannot reach 127.0.0.1:8080" while the chat model reloads after the pictures. You no longer need to attach a first frame to the chat.
- The chat's Img/Video Gen menu explains how to use a storyboard.
- Split videos: a plan whose shot lengths can't add up is asked for again instead of quietly becoming one shot.

## 690e644 — 2026-12-31
### Desktop App
- Strata: a model picked in the Model row (such as Muse-Glimmer) no longer fails with "Strata stopped while starting" once it is ready.
- Storyboard: paste an H3 video prompt in a chat with a first frame and ask for a storyboard. The chat plans the shots and paints a still for each camera cut; rendering the same prompt on the Video tab (MiniMax H3, Split shots) then uses those shots and stills.

## 033363d — 2026-12-31
### Desktop App
- Strata: starting a model picked in the Model row (such as Muse-Glimmer) no longer fails with "The saved launch ... belongs to qwen3.8-flash-next"; each picked model keeps its own saved launch. Muse-Glimmer and DeepSeek never get the Qwen speed projection, even with Projection on.
- Video Generation: **Upscale finished videos** now has an **Upscale size** of 1080p, 2K or 4K, and a gallery video's right-click menu has **Upscale to → 1080p / 2K / 4K**. Copies are saved as "-1080p", "-2k" or "-4k" beside the original.
- Split H3 videos: a shot that opens with a camera cut is drawn fresh from your picture, so cuts to a side view or a close-up now happen.
### Web App
- The Videos page has the same Upscale size picker, and its upscale switch is now saved.

## 34b223f — 2026-12-31
### Desktop App
- Model Settings' Strata Model list now shows models installed since the app started, and Muse-Glimmer and DeepSeek-V4.1 start in Strata with their own family.
- Video gallery: right-click a finished video for **Upscale to 1080p**, which saves a "-1080p" copy and keeps the original (it offers to download the upscaler first if it's missing). The upscaler's download is now checked against its checksum.
- Split videos: the shot planner no longer rejects plans for hyphenated names, spoken lines or camera moves, and after its retries a usable plan is rendered instead of failing the video.
### Web App
- The video view has an Upscale button (⤢) next to Download and Delete.

## 7c7bdc8 — 2026-12-31
### Desktop App
- New **Deleted files go to** setting in General: Recycle Bin (the default) or Delete permanently, which overwrites pictures first so they can't be recovered. Every delete below follows it.
- After a split video is joined, its shot clips and last frames are deleted; only the small shot plan stays, so the same prompt can reuse it.
- Deleting a video also deletes its shots folder and its first frame, unless another video or a queued one still uses that frame.
- Deleting a chat also deletes the pictures and videos only that chat used; anything another chat shows stays.
- ComfyUI's own working folders are emptied each time the app starts its ComfyUI (Comfy Desktop's folders are never touched), and leftover shots folders and unused first frames are cleared once at startup.
### Web App
- The Deleted files go to setting is on the Settings page, and the delete confirmations say whether files go to the Recycle Bin or are gone for good.

## 5db1c2b — 2026-12-31
### Desktop App
- Video Generation: a new **Upscale to 1080p** option sharpens each finished video with Real-ESRGAN's anime model. The setup window installs the upscaler (about 45 MB); if an upscale fails, the video is kept as rendered.
- In a one-clip MiniMax H3 video, each shot now gets the time its spoken lines need, taken from the quieter shots, so a line isn't cut off by the next shot.
### Web App
- The Videos page has the Upscale to 1080p switch too.

## 7caa946 — 2026-12-30
### Engine
- In a one-clip MiniMax H3 video, the planner times each shot by what it holds (its spoken lines and actions) instead of splitting the length evenly. Seconds your prompt gives a clip are kept when its lines fit; otherwise that clip gets longer, so a line isn't cut off by the next shot.

## e89d556 — 2026-12-30
### Desktop App
- New users get a "Set up video generation" card at the top of the Video tab: pick the model, then "Download all required files" opens a window listing only what this PC still needs (ComfyUI, the model's files, optional Sage Attention), each with its own button, plus the total size, free space, Download all and Cancel. Anything already installed isn't listed.
### Web App
- The same setup card and list on the phone's Videos page.

## 9ffe972 — 2026-12-30
### Engine
- With Split off, MiniMax H3 keeps your clips: the planner writes each camera setup as one of H3's own numbered shots ("[Shot 2] At 00:05, the camera cuts to…") in one prompt, so H3 makes the cuts itself. Before, it kept only the first clip.
- With Split off, LTX 2.5's prompt is rewritten in the form its guide gives: one present-tense paragraph, each cut named ("A hard cut transitions to…"), dialogue in quotes.
### Desktop App
- New "Use the shot planner" switch in the Video tab's Options: off, the prompt goes to the model exactly as typed, as one clip (Split turns off with it). A synced PC's choice goes to the primary too.
### Web App
- The same "Use the shot planner" switch on the phone's Videos page.

## 945fb2c — 2026-12-30
### Engine
- Three false refusals of the shot plan are gone: dialogue the prompt itself trails off in ("this far... but", quoted or not), the music line every shot carries, and the characters' looks named in each action. A cut-off refusal now quotes what it caught.
### Desktop App
- A synced PC stays on the primary PC after a video fails there (a shot plan, ComfyUI); only a primary that doesn't answer moves videos to this PC. A video started while the primary's last answer was a failure asks it again first.

## 23455fd — 2026-12-30
### Engine
- The shot planner no longer refuses a plan whose dialogue trails off ("this far... but"): an ellipsis inside quotes isn't a cut-off prompt. It failed the duel prompt's plan four times.
### Desktop App
- A synced PC's video is planned on the primary PC, as the primary's own are: its split, its H3 prompt, and the shot-by-shot progress. Before, it was rendered as one unplanned shot.
- The Video tab's gallery shows each video's picture (the same thumbnail Windows Explorer shows) in place of the video icon.
- A video rendered on the primary PC from a synced PC shows its render time on its gallery tile there too.

## 93fa7f2 — 2026-12-30
### Engine
- The shot planner gets three more tries at a plan that can't be used, each time shown the sentences that were wrong. If the plan still can't be used, the video fails, and it is never rendered as one long shot (H3 crashed on a 15 s one).
### Web App
- A failed video shows a red card with the reason where the progress shows, until you close it with ✕ or start a new video.
- The progress card has a progress bar in the accent color along its bottom, from start to finish of the whole render, every shot included.

## cc18eae — 2026-12-30
### Engine
- The shot planner hands motion across cuts: a later shot opens on the last frame in one short clause and starts moving at once, and a motion still going at a cut (a projectile in flight) carries on from where it is, never from its start. A plan whose later shot starts the last one's motion again, in new words, is asked for again.
- MiniMax H3 prompts name the main character <Subject 1> however the action calls him ("the rugged warrior in the tattered red cloak"), open the description with "Style and setting:", and the planner adds no character voice (a grunt, a shout) the prompt doesn't ask for.

## ccd245d — 2026-12-30
### Desktop App
- ComfyUI stays open for 5 minutes after a video from the Video Generation tab or the phone, so the next video skips the start and the model loads (about 1.5 minutes). Unload all models closes it, and so does anything else that needs the GPU: a picture, a local chat model, Strata or Basalt, or a planner on this PC. A chat's video still hands the GPU back at once.
- The phone's Video Generation page keeps the first frame: the last one used shows again after a reload or an app update and is used until you replace or clear it. The desktop tab and the phone share it, as they share the prompt.
- The shot planner no longer puts a pose from the prompt ("grips his sword") in a character's look, which made it ask again on every plan.

## 2f0e04e — 2026-12-30
### Desktop App
- MiniMax H3 prompts are written in H3's own format from MiniMax's prompt guides. Split videos get the reference build's six sections, with the character as <Subject 1> from the first frame. Single videos get the first-frame build's instruction line and three fields. The planner now runs for single H3 videos too, writes 200–350 words per shot, gives camera moves as type, amplitude and speed, and adds a music field only when the prompt names music. The gallery keeps the prompt as typed, and a regenerate reuses the rewrite while "Plan the shots again" is off.

## af62925 — 2026-12-30
### Desktop App
- Video shots: each shot describes only what is in its frame. Characters and key objects get one description each, repeated word for word in every shot that shows them, and are left out of shots that don't. This stops the "behind the camera" wording that made a shot replay the throw.
- Video renders log each phase's time (GPU freed, ComfyUI started, each shot, the join, the whole video), and the app's own ComfyUI server writes its output to video-engine\run\comfyui.log in the app's data folder.

## 801bb28 — 2026-12-30
### Desktop App
- MiniMax H3 split videos: Balanced and Quality now run the reference build's own turbo LoRA on the shots after the first, instead of a LoRA made for the other build.
- Shots after the first take only the character's look from the first frame, so they no longer cut back to its pose.

## 06da759 — 2026-12-30
### Desktop App
- Video: regenerating with the same prompt and duration reuses the last video's shot plan, so only the seed changes. Turn on "Plan the shots again" under Options for a fresh plan.
- Image and video gallery thumbnails show how long each took to make, from the server starting to the file saved, at their lower left.
### Web App
- The same "Plan the shots again" switch under Video's Options, and the time to make on every image and video thumbnail.

## 305ca1f — 2026-12-30
### Desktop App
- Video: shot planning is asked again when its plan leaves out a beat of the prompt (a thrown orb went missing, so the next shot made up a second one) or puts a pose in the description every shot opens with.
- When the camera turns away from the character, the shot now says he is behind the camera, and MiniMax H3's character reference holds only while he is in view.

## 285bea2 — 2026-12-30
### Web App
- Video Generation on phones and iPads has a Generation / Gallery switch in the header. Generation is the form with your video under it (beside it on a wide screen), and Generate stays at the bottom of the screen. Gallery shows your videos as thumbnails: tap one to open it above them, tap it again to close it.
- On a computer, Video Generation keeps the desktop's two columns: the form on the left with Generate always in view, the video and the gallery on the right.
- The prompt box starts taller. Shot now reads Duration and Frame rate, with Aspect on its own row, and the Shot planner only shows while Split is on.
- Nothing scrolls sideways on a phone any more, in portrait or landscape.

## 628cabe — 2026-12-30
### Desktop App
- MiniMax H3 split shots overlap: each shot after the first opens with the last 0.9 s of the shot before, its picture and its sound, and carries on from there. The joined video drops the repeat and blends the sound across it, so music and motion carry over the cut instead of restarting. This needs H3's reference build; each later shot renders 0.7 s longer, and ends up 0.2 s shorter.
- Shot planning no longer adds "No music." to every shot, and doesn't ask for music either; music the prompt names is still kept the same in every shot.

## e022163 — 2026-12-30
### Desktop App
- MiniMax H3 split shots with the reference build: shots after the first no longer copy the last shot's end frame pixel for pixel. That frame goes to H3 as a second reference picture, the scene to continue, next to your first frame as the character, so a soft or broken end frame isn't carried into every shot after it. The first shot still starts exactly on your first frame.
- MiniMax H3 shots are planned at 5 to 6 seconds (LTX stays 3 to 6), so a 15 s video is three shots and each has time for its camera move.
- Four video modes: Fast, Balanced, Quality and Ultra, in the Video tab, the chat menu and the web app. MiniMax H3, on its usual model and on split shots' reference build: Fast a 4-step turbo LoRA at 4 steps, Balanced and Quality the 8-step turbo LoRA at 8 and 12 steps, Ultra 20 steps without a LoRA. H3 now needs the fl2v 4-step turbo LoRA too (2 GB; Download missing gets it). LTX: Balanced is first frame strength 0.85 and compression 13 %; Ultra is the same as Quality.

## 96a0af8 — 2026-12-29
### Desktop App
- Shot planning: each shot now ends on what the next one needs (the character large enough to keep his face, and an effect or projectile still in view), with one camera move per shot and no cut inside it. That replaces "end on a clear view of the character", which made a zoomed-out shot jump to a close-up with a new face. Every shot's sound now says "No music." unless your prompt names music, so the soundtrack doesn't change at each cut.
- MiniMax H3 split shots can keep the character: with "Split long videos into shots" on, the model checklist adds H3's reference build (about 21 GB, plus its 4-step Fast LoRA, 2 GB), and Download gets them. Once they're there, every shot of an H3 video with a first frame shows your first frame as the character reference, and starts from the last shot's end frame. That model takes the place of H3's usual one for split shots, so it doesn't add to the memory used. Without them, shots chain as before.

## 3fef3d2 — 2026-12-29
### Desktop App
- The Video Generation tab has a Shot planner picker under "Split long videos into shots": the model that splits a long video into shots, for the tab, the phone and chats. It's the Lead unless you pick another worker; before, it was whichever worker the chat used.
- The chat's Img/Video Gen menu has the video options too: Split long videos into shots, Anime timing, Fast or Quality, and Frame rate. Its VRAM line counts one shot at a time when a video is split, as the tab does. The settings are the same ones the tab and the phone use.
- A chat's video tool now names the model it uses (MiniMax H3 too), not always LTX 2.5.
- Shot planning: the planner writes the look (style, the character's appearance, the setting) once, and the app opens every shot with it, so the character is described the same way each time. Each shot describes only its own beats from where the last one ended, so the sword isn't raised or the spell charged again. Shots end on a clear view of the character, for the next shot to continue from, and they keep the same background sound. A plan with a cut-off shot ("...") or a repeated action is sent back to the planner once; a second bad plan renders as one shot.
### Web App
- The chat options sheet has the same video options and VRAM line, and the Video screen has the Shot planner picker.
- Fixed: generating from the Video screen with MiniMax H3 picked rendered with LTX 2.5.
- With MiniMax H3 picked, the Video screen shows its licence note and its steps ("Turbo LoRA · 8 steps" or "20 steps") and hides the negative prompt and Fine-tune, which H3 doesn't use, as the desktop does.

## cf9d42c — 2026-12-29
### Desktop App
- Multi-reply: Settings > Basalt has "Replies at once". In Multi, up to 5 chats reply side by side on Basalt instead of one at a time; Single (the default) works as before. Tools answer the reply that asked, pictures and videos wait until their reply is the only one running, and Stop, closing the app, the sidebar and the phone know every running reply.
- Closing the app keeps the text of a reply still running in a chat you switched away from, and saves it while it streams.
- New video model: MiniMax H3, in the Video Generation tab's model picker and the chat's video settings. It makes text-to-video and first-frame videos with sound at 24 fps, with its own Qwen3-VL text encoder. Fast uses its 8-step turbo LoRA and Quality runs 20 steps. It has no negative prompt. Its licence doesn't allow use in the US, EU, UK or South Korea; the tab says so. Its VRAM meter has its own estimate: on a 16 GB card about 10 s at 1.0 MP is the limit.

## 23242fc — 2026-12-29
### Desktop App
- The official LTX 2.5 now renders in one full-size pass, like the Uncensored merge, instead of a half-size pass that was upscaled and refined. Hair and fine lines in motion should smear less. Neither model needs the latent upscaler file now.
- The Video Generation tab's settings column is regrouped and calmer. The model, text encoder, engine and model files fold into one status line, which opens by itself when something is missing. The negative prompt folds into the prompt box. Duration and frame rate have − and + buttons, Aspect is three buttons, and the VRAM estimate is a coloured bar. Fast/Quality shows its two values on one line, with the sliders under Fine-tune. Split into shots and Anime timing are switches. Generate stays at the bottom while the column scrolls.
- The first-frame box shows the picture's thumbnail, with Replace and ✕. You can drop a picture on it (or anywhere on the page) or click it to browse. It lights up while a picture is dragged over the page.

### Web App
- The Video screen has the desktop tab's new grouping, and its settings: video model, text encoder, Split into shots, Anime timing, and Fast/Quality with its two sliders. The first-frame box takes a dropped picture or a tap to browse.
- On an iPad or a computer, the Video screen matches the desktop: the settings on the left, the video on the right with the gallery under it.

## c78d445 — 2026-12-29
### Desktop App
- Video Generation has a new option, "Split long videos into shots" (off by default). With it on, a video of 10 s or more, or one with more than 3 beats, is split by the chat model into 3 to 6 s shots. Each shot starts from the last frame of the one before, and the shots are joined into one smooth video, sound included. Videos can be up to 30 s with the option on.
- The shots of a joined video are kept in a folder beside it, with each shot's prompt.
- The LTX 2.5 Uncensored merge now renders with its own settings, as its makers' example workflow does: one full-size pass, the euler sampler on the simple schedule, 8 steps. The official LTX 2.5 keeps its own two-pass schedule. The merge no longer needs the latent upscaler file.
- New Text encoder picker below the video model on the Video Generation tab. It starts on the model's recommended encoder, marked "(recommended)", and goes back to it when you change the model.
- New "Anime timing (on 2s)" option, on the Video Generation tab and in the chat's video settings (off by default). It holds every other frame for two, like hand-drawn anime: 12 drawings a second in a 24 fps video, with the sound unchanged. It applies to the finished video, after the shots are joined.

### Web App
- With the shots option on, the phone app's videos can also be up to 30 s.

## 9c446c2 — 2026-12-29
### Desktop App
- Video Generation has a Mode toggle: Fast (the original settings) or Quality, which keeps the first frame's character and style for longer. Picking one sets the two new sliders, First frame strength and Compression, and you can adjust both yourself.

## 4c954eb — 2026-12-29
### Desktop App
- Updates: Strata, Basalt and Pi release notes show formatted (headings, bullets, bold) instead of raw HTML and Markdown, without the logos and badges, so they are much shorter.
- Updates: every engine's version and date lines are in the theme's text colour instead of black.

## 9343be1 — 2026-12-29
### Web App
- The chat options sheet has a Video Gen section: the video model, Quality (megapixels), Duration (seconds) and Chats can make videos, the same settings as the desktop.
- Image Gen's model dropdown groups This PC and Primary PC models, like the desktop.
- Every Effort level stays inside its card: two even rows in portrait, one row in landscape.

## 959cc5e — 2026-12-28
### Desktop App
- The chat box's image/video menu picks the image model from a dropdown, like the video model.
- The Video Generation tab lists a model's files only when some are missing, in red; with everything there the list is hidden.

## 386c592 — 2026-12-28
### Desktop App
- Video generation can use LTX 2.5 Uncensored, a community merge: pick the model on the Video Generation tab or in the chat box's image/video menu. Download missing fetches its files.

## d12962e — 2026-12-28
### Desktop App
- After an in-app update the app opens its window, so you can see it has updated and is ready, instead of restarting hidden in the tray.

## 6f4dd0b — 2026-12-28
### Desktop App
- A worker set to Run on the primary PC from a connected PC runs locally on the primary itself (Remote mode, the primary's own chats), instead of calling itself as an API with no key; the connected PC still runs it on the primary.
- Chat videos and the Video Generation tab have a volume button: hover for a vertical volume slider, click to mute. The level and mute are remembered for every video, and after restarts and updates.
- After the primary PC makes a video or picture for another PC, Strata or Basalt comes back on the primary, and that PC's next chat message waits for it instead of failing with "Basalt is not running on the primary PC".

### Web App
- The Video Generation screen shows the selected video on a stage with a strip of thumbnails below, as Images does.
- A video or picture in a chat no longer flickers or moves the scroll while the model keeps working.

## f2a1432 — 2026-12-28
### Desktop App
- A connected PC can make videos with the primary PC's ComfyUI and LTX models, as it already does pictures: chats get generate_video, the Video Generation tab renders there, and the VRAM estimate uses the primary's card. When both PCs can render, a Render on choice picks one. The primary keeps no copy of another PC's video. Both PCs need this update.
- A picture in the model's reply opens full screen and stays open when clicked; it used to close as soon as the mouse button was let go.
- A chat asked for a video it can't make (video generation off or not set up) says so, instead of installing tools to fake one.
- When the model updates its to-do list without marks the app can read, the todo tool now tells it how to mark them, so it fixes the list itself instead of leaving items unchecked; more status words count as done or in progress.

### Web App
- The Video Generation screen says when videos render on the primary PC.

## f31bf91 — 2026-12-28
### Desktop App
- The to-do list over the message box now checks items off, and slides away once all are done, whichever way the model marks them ("- [x]", "[✓]", "✅", or a list with statuses such as completed and in progress).

## e898159 — 2026-12-26
### Desktop App
- A picture made in a chat shows once: when the model's reply links or names the picture it just made, it isn't shown a second time.
### Web App
- The same in the phone app's chats.

## d66fb8b — 2026-12-24
### Web App
- Videos can be saved to your phone: a Download button on each video in Video Generation and under each video in a chat.

## ada5f50 — 2026-12-21
### Desktop App
- Video Generation has a Quality slider (0.25 to 2.0 MP) showing the size it makes and an estimate of the VRAM it needs, red when it is likely to run out (measured on a 16 GB card: 2.0 MP works up to about 13 seconds); the chat's Image Gen chip is now Img/Video Gen, with the video settings (Chats can make videos, Quality, Duration) in a second column.
### Web App
- The Video page has the same Quality slider with its size and VRAM estimate.

## 3fa8aaa — 2026-12-21
### Desktop App
- Video models moved to another drive and linked from their old folder count as installed again, so chats are offered generate_video.

## 69986cb — 2026-12-21
### Desktop App
- New Video Generation tab: makes short videos with LTX 2.5 through ComfyUI. It uses Comfy Desktop if you have it, or installs ComfyUI for you, and downloads the models.
- The tab has a Hugging Face token box for the model downloads and a box for ComfyUI's startup arguments, with a button to add Sage Attention.
- The video model file is made for RTX 50-series cards.
- Chats can make videos with generate_video: the chat model steps off the GPU while the video renders and comes back after.
- While a video renders, the chat shows a card in the video's shape with ComfyUI's current step (Load Diffusion Model, Step 3/8…) and its percent; the player takes its place. The tab shows the steps too and puts each new video on its stage.

### Web App
- A Video Generation page, and videos made in a chat play in the web chat.
- The same step-by-step card in web chats while a video renders.

## 09312fc — 2026-12-21
### Desktop App
- Load models opens a card like Strata's and Basalt's, just below the title bar.
- LEAD, VOICE, IMPLEMENTER and REVIEWER can be renamed: Model settings has a Name box for them. They keep their jobs; type the old name to get it back.

## 0094ffd — 2026-12-21
### Desktop App
- Load models is now a pill like Strata and Basalt, with a dot: green while a model is loaded, pulsing amber while one loads, grey when none is.

## 60c616b — 2026-12-20
### Desktop App
- Pictures in a chat or Code chat have an "Edit this" button: it attaches the picture to your next message and starts it with "Edit this picture: ", so you only type the change.

## 623cb02 — 2026-12-20
### Desktop App
- The Effort picker now offers the levels more models take: GGUFs whose chat template names its own levels (Muse Glimmer: low to xhigh), new custom workers before their first run, and Basalt packs without a template (Mistral 5 Nano: low, high, max).
- Asking a chat for another version of a picture now makes a new picture with a revised prompt and a new seed, instead of editing the last one. It edits a picture only when you attach one or ask it to edit or keep a specific picture.

## e8ac890 — 2026-12-20
### Desktop App
- Image Gen with a start image now runs the number of steps you set: 8 steps at Strength 0.35 run 8, not 3. An 8-step model like Krea 2 Turbo stays at 8 when editing.
- Image Gen no longer fails with "Not enough GPU memory… even with Low VRAM" when the card is only just short: it tries once more with part of the model in RAM (a little slower), and keeps doing that for that model until the app restarts.

## 995eb94 — 2026-12-20
### Desktop App
- Basalt models with vision built in (Mistral 5 Nano, Muse Glimmer) can now read pictures: the Vision switch was greyed out for them and they started text only.

## d98a726 — 2026-12-19
### Desktop App
- The model picker no longer lists llama.cpp's vocabulary test files (ggml-vocab-…) or DFlash drafter files: neither is a model you can run.

## dd1b49e — 2026-12-18
### Desktop App
- Pictures the model places in a chat or Code chat reply open full size when clicked, like uploads and Image Gen pictures.

## 67c3535 — 2026-12-18
### Desktop App
- On a connected PC, a chat on the primary's Basalt no longer stops with "the reply hit the output limit" after the primary PC restarted: it knows Basalt's real context size again instead of assuming 32k.

## 59ea3fd — 2026-12-18
### Desktop App
- A chat on Basalt or Strata keeps working after it makes a picture: the model starts again before the chat goes on, instead of the next step failing with "Basalt is not running". Plain chats now carry on after a picture too, so the model may add a line about it.
### Web App
- With the PC's app closed or crashed, the phone app opens its saved copy instead of a blank white screen.
- The Images gallery loads far faster: each square is a small thumbnail (about 200× smaller than the picture), the newest first, and pictures are kept on the phone, so going back to the gallery loads instantly. The PC makes each thumbnail once and keeps it.
- Drop files or pictures anywhere on the Chat screen, or paste a copied picture or files into the message box, to attach them. In Remote mode this sends files from the PC you're on to the PC the chat runs on.

## 82c980a — 2026-12-17
### Desktop App
- Ready for Basalt 0.8.0: the q4_0 K/V choice is gone (0.8.0 refuses it), and a preset saved with it runs as nvfp4, the same format.
- A Basalt 0.8.0 release sets up its Python packages on first start from its pyproject.toml (it no longer has requirements.txt).
- A finished to-do list goes away: when its last item is checked, the check shows a moment, then the card slides shut over the message box.

### Web App
- A finished to-do list goes away: when its last item is checked, the check shows a moment, then the card slides shut.

## a624247 — 2026-12-17
### Web App
- The app checks for its update before the sign-in screen, so a new sign-in screen (like Choose a PC) shows without signing in first.

## a51ff61 — 2026-12-17
### Desktop App
- The Repeat guard switch in the model picker is a toggle switch, like View thinking's, right after its label.
- "+N more" under a reply's changed files expands to show every file, each opening in the editor.
- Deleting a chat deletes the browser screenshots its replies saved. Generated pictures stay on disk.

### Web App
- With more than one PC, the sign-in screen starts with Choose a PC: each PC with its online state, then that PC's own PIN or password.
- A reopened reply's browser screenshots fold into one "N screenshots from its steps" row of small thumbnails instead of filling the reply.
- Deleting a chat deletes its screenshots too.

## f994bfb — 2026-12-17
### Desktop App
- Cells copied from Excel (or Google Sheets, or a table on a web page) paste into the message box as a table the model can read, instead of an empty picture.
- A skill started with /name stays available for the rest of the conversation, so "continue" or "go ahead" no longer loses it.
- The model picker has a Repeat guard switch (hover it for what it does). Off, a model may repeat the same tool call without being warned or stopped.

### Web App
- Cells copied from a spreadsheet paste into the message box as a table.
- The model picker has the Repeat guard switch too.

## 8474ac7 — 2026-12-17
### Web App
- Files: "Copy as path" in the right-click menu (a long press on a phone), or Ctrl+Shift+C, copies the chosen items' full paths in quotes, one a line.
- Files: typing letters jumps to the file or folder whose name starts with them, as in Windows Explorer; the same letter again steps to the next one.

## e4c547d — 2026-12-16
### Desktop App
- A picture dragged onto the Images page sets its real width, height and aspect ratio, including pictures made in chat with Auto Aspect. A picture without saved settings sets its own size.
- The gallery's "Use these settings" loads a picture at its real size too.

### Web App
- The Images tab has a Quant picker for this PC's image models, with the same choices as the desktop. A quant that isn't downloaded yet downloads when you generate.
- "Use these settings" loads a picture at its real size.

## 63d6867 — 2026-12-16
### Web App
- Code blocks in replies wrap to the screen's width, so long commands show in full, and each block has its own copy button that copies just that block.

## fc5adf4 — 2026-12-14
### Desktop App
- **Older versions can't install this update by themselves.** To keep automatic updates, download `Y-LAI-Lab.exe` from the newest app release (https://github.com/An0sTheGreat/Y-LAI_Lab/releases), close the app, and replace `dist\Y-LAI Lab.exe` with it. Updates install by themselves again from then on.
- Updates download the new app from its GitHub release instead of Git LFS, and bring the rest of the app to the same version.

## 7be6b80 — 2026-12-12
### Desktop App
- Share models: llama-server no longer starts with the app; it starts the first time another PC uses a model (that first request waits a few seconds). Other PCs see the model list, with each model's context size, before then.

## 2a10411 — 2026-12-12
### Desktop App
- Share models: the shared llama-server stops after an hour in which no other PC used a model, and starts again by itself when one does (the first request waits a few seconds for it). Other PCs still see the model list while it is stopped.

## 0b5cad3 — 2026-12-11
### Desktop App
- The release zip's Basalt now starts: the app finds Basalt's full release layout (bin, serve, tools, data) in components\Basalt, and the first start installs Basalt's Python packages into its own .venv (a one-time download, shown on the Basalt pill). It needs Python 3.12 or newer.

## 23d7ba0 — 2026-12-11
### Memory
- Memory & Knowledge > Memory has a Use memory in chats switch: off, chats neither see nor save memories, and your items are kept. Each PC has its own switch.
- Each memory has Turn off / Turn on: an off memory stays in the list and can be edited, but no model sees it. The setting syncs between PCs with the memory. The web app's Memory page has both.
- On a phone, a memory's Turn off, Edit and Delete buttons drop below its text instead of running off the edge.

## c0e938a — 2026-12-11
### Web App
- An agent's model page now works like the desktop's Model Settings: agent tabs, a presets bar with Revert and Save, Start with Basalt or Strata with their own settings (pick the .basalt model, Vision, Context and the engine rows; each change saves as Custom), the chat system prompt, and Settings in Sampling / Output / Other columns with Advanced. On a phone the same sections stack, with Revert and Save at the bottom.
- The model list shows only models still on the PC, and an agent whose saved model is gone says so.

## 3441378 — 2026-12-11
### Desktop App
- Image models no longer have to live on the system drive: Settings > System has Image model folders (add several places to load image models from) and Image downloads (choose where image models download, or Reset to the default). The Images page's button now reads Add folder… and adds to the list.

## 5a13ba2 — 2026-12-11
### Desktop App
- FLUX.3 Image Klein now downloads its Q8_0 model and Q8_0 text encoder (about 10.4 GB) instead of Q4: sharper pictures, still fits a 16 GB card.

## 0bbeb3f — 2026-12-10
### Desktop App
- Basalt's Drafter list shows only the drafters the pack holds (your Qwen4 packs: DFlash 2; Flash Next: MTP), so a choice can no longer stop Basalt from starting.
- Relaxed drafting now starts: it passed a value Basalt refuses.

## 7bc96fb — 2026-12-10
### Desktop App
- The Basalt pill and Model Settings offer Table I/O (SSD or RAM) and Drafter for Qwen4-35B-A3B packs, and Learn expert placement and Relaxed drafting for Flash Next.
- Inkling 2 starts in Basalt with int8 K/V by default (was fp8), as Basalt 0.7.3's community preset runs it. A saved preset keeps its own K/V.

## 4ef1884 — 2026-12-10
### Desktop App
- A model run in Basalt (such as Inkling 2) offers the effort levels its own chat template takes, read from the Basalt pack: Off through Max for Inkling 2.
- Loading a model from the chat box's picker (or Load models) loads the role's current model, a Basalt or Strata one through Basalt or Strata, not an old model file that may be gone.
- With Full access on, Research mode first looks at this PC (runs commands and reads files) and then researches the web around what it found.
- Every command a model runs now has a time limit the model picks for it (about 15 s for a --help or version check, minutes for a build), so one that never exits can't hold up a reply.
- The picker and To menus open while a reply runs, and a workflow can be picked then; a change applies from the next message.
### Web App
- Loading a model from the picker loads the role's current model (a Basalt pack through Basalt), as on the desktop.
- With Full access on, Research mode first looks at this PC (runs commands and reads files) and then researches the web around what it found.
- A workflow can be picked in the chat box while a reply runs; it applies from the next message.

## 1cf08ba — 2026-12-10
### Web App
- Links in replies are tappable everywhere: a link inside bold or italic text (a shopping list's **[product](link) — $price**) and a bare web address both open the page, as on the desktop.

## 3f46cba — 2026-12-10
### Desktop App
- Updates are checked as soon as the app starts (then every 6 hours), so a new version shows right away.
- Opening the app while it sits in the tray (the taskbar or Start menu) brings that window back instead of starting a second copy.
- Typing / in the message box: Tab cycles through the list, writing each skill into the box (Shift+Tab goes back); Enter picks it.
- Synced and Remote can be switched while a reply is running; the reply carries on. Local still waits, since it restarts the app.
- In Remote mode the Local / Synced / Remote switch sits at the left, next to the PC's name, above the chat title.
### Web App
- Typing / lists the skills and commands; Tab writes the next one into the box (Shift+Tab the one before) and Enter picks it.
- A picture opened full screen from a chat or Images now fits the screen instead of being cut off.
- On an iPad and in Remote mode, View thinking is a labelled switch, as on the desktop.

## 1324fba — 2026-12-10
### Desktop App
- Profile has the same layout as the web app's: picture, name and credit in one row, usage across, the year of activity centred, and your PCs in two columns, all without scrolling.

## e0968bb — 2026-12-10
### Desktop App
- Renaming this PC in Tailscale no longer cuts off the phone app and Remote mode: within 5 minutes the phone app answers at the new name.

## aa01c0f — 2026-12-10
### Web App
- File browser: double-tap or double-click opens pictures full screen and text files in the editor; thumbnails have a size control; Hidden items has its own button.
- On an iPad and in Remote mode, Settings opens as a window like the desktop app's, with its sections down the left.
- Profile: tap your name at the foot of the menu for your picture, name, OpenRouter credit, usage, a year of token activity and your PCs; a window on an iPad and in Remote mode, a card on a phone.

## 7d5fc07 — 2026-12-09
### Desktop App
- Chats now compact by the loaded model's own token count (Basalt, Strata and others), so a long chat compacts before it fills the context instead of being refused.
### Web App
- The file browser can show hidden files (Sort > Hidden items).
- The web app sign-in now survives a refresh, and asks again only after an hour of not using the app.

## c0a2985 — 2026-12-09
### Desktop App
- In Remote mode, the Terminal, Editor and Browser buttons open the primary's terminal, files and browser in its web app.
- Settings has a new Security tab: the web app sign-in switch, its password and PIN, and Full access (moved from System).
### Web App
- On a large screen, the terminal is a real terminal window: type straight into it, with colours, history and the keys you'd expect.
- Files is now an Explorer-style file browser: Details, List and Thumbnails views, rename, move, copy, delete to the Recycle Bin, edit text files, upload by dragging files in, and download files or zipped folders.
- An optional sign-in for the web app, with a password or a 4-8 digit PIN, asked once each time it opens.
- Full access can be changed from the web app only while its sign-in is on.

## 9f86220 — 2026-12-09
### Desktop App
- Remote mode now shows the primary's web app inside the app: chats, code, Images, Skills, Memory, Basalt and Strata, files, browser and terminal, all on the primary. Switching back to Synced or Local closes it and frees its memory.

## 79eef86 — 2026-12-09
### Desktop App
- A long chat on a Basalt model no longer stops with "exceeded the model's context length": Basalt fits the reply into the room left, and the app compacts sooner when it runs short.
- Settings > Connections has a Remote mode switch: off hides Remote from the mode switch on this PC.

## 53295ba — 2026-12-09
### Desktop App
- Custom agents set to Start with Basalt or Strata are no longer greyed out as "no model assigned" in the Lead and Partner lists, and now take part in chats and runs.
- Sync no longer lets a PC that was offline for a while overwrite newer settings on the primary. Each agent's Start with and each Basalt or Strata preset now syncs on its own. A synced PC waits until it has the primary's latest settings before it sends its own changes.
- Remote mode: the mode switch's third position. On another PC, the sidebar lists the primary's chats and code chats, and opening or starting one runs it on the primary, in this PC's own chat and Code views and live alongside the phone. Nothing is stored or run on this PC. Switching between Synced and Remote needs no restart.
- Slash commands work when sent from another PC or the phone: the answer comes back to the sender instead of showing only at the PC.
### Web App
- The / list shows the PC's own commands, and a command's answer shows in the chat.

## a3e3dbc — 2026-12-09
### Desktop App
- The Updates window no longer offers the version you already run.
- Pi's updates show each version's release notes, from its GitHub releases.

## 1c1e970 — 2026-12-08
### Desktop App
- The message box's Vision switch follows the Lead's own vision setting (including a Basalt or Strata start's), so pictures reach a Lead that can see them.
- Starting Basalt soon after stopping it waits a few seconds for the last run's RAM to come back, so the model no longer starts slow until restarted.

## 271dcce — 2026-12-08
### Desktop App
- The model picker sits just above the message box, as wide as it, like the phone app's; on a new chat the two are centred together.
- Picking a workflow at the top of the picker keeps it open, showing that workflow's columns.

## 518a630 — 2026-12-08
### Web App
- On an iPad, swipe right and pull to refresh work again (they were off whenever the sidebar was pinned); a swipe right also brings back a slid-away sidebar.

## c2e7a8c — 2026-12-08
### Web App
- The phone app's model picker has a Load button on each agent in the Lead column (not on API agents), to load its model before the first message.

## 2c2bbbe — 2026-12-08
### Desktop App
- The chat box's model picker has a new layout: the workflow as one bar (Lead, Tandem, Lead + Review, Tri-Model; Tri-Model only with projects on), then a column for each role with every agent in it, a badge saying what runs each one (Basalt, Strata, llama.cpp or API), purpose chips, and Model settings at the bottom.
- Any agent can play any role: pick another agent in the Reviewer or Implementer column and projects use it for that role, while the role's own settings stay as they were.
- Each agent shows its Basalt or Strata preset when it is set to start with one, instead of a model it no longer uses.
### Web App
- The phone app's model picker has the same layout: the workflow bar, a column per role (stacked on a narrow screen), engine badges and purpose chips.

## 51301d2 — 2026-12-08
### Desktop App
- The chat box's model picker now has the Workflow choices at the top (Lead + Reviewer, Lead + Implementer + Reviewer, Lead only, Tandem), with Automatic swaps under Tandem; they are no longer in Settings.
- In Tandem you can pick the same agent as Lead and Partner: the Lead then works alone, and the chip reads "<agent> only".

## 96ed6d9 — 2026-12-08
### Desktop App
- The server stats panel is now a real console, like the Terminal page: each running server gets its own header strip and console with larger text, coloured by speed.
- Drag the panel's top edge to resize it; the height is kept when you close it and the next time the app opens.

## 1a15ca6 — 2026-12-08
### Desktop App
- Basalt's Vision switch is off and locked for a model file without a vision projector, and says so; it comes back when you pick a model that can read pictures.
- Starting such a model with vision on (a preset, the phone or another PC) now starts it text only with a note, instead of Basalt failing with "no model passed its checks".

## 9f95323 — 2026-12-08
### Desktop App
- The status bar's gauge and eye buttons are larger and easier to see; the bar keeps its height.

## 89a303e — 2026-12-08
### Desktop App
- New gauge button in the status bar, left of the eye: it lifts a panel with live Basalt and Strata stats (speed while it writes, the average, the last replies with cache hits, and any alerts). Both show side by side when both run; click the gauge again to lower it.

## e99ab9c — 2026-12-08
### Desktop App
- Fixed: the Basalt and Flash Next Fast agents came back after you removed them. A removed one now stays removed; starting the server still works.
- Basalt and Strata presets are listed and saved in alphanumeric order, sizes as numbers (64K before 128K).

## a02fac1 — 2026-12-08
### Desktop App
- With Start with Basalt or Strata on, the Model presets band's Preset menu saves your own server presets: Save to, Save as preset…, and an overwrite and a delete button on each of yours. They show in the title-bar pills too.
- The thinking budget now shows for an agent on Strata as well, and is sent to it with each request.
- Fixed: a context size typed in Model settings that is not one of the server's listed sizes was replaced by the default when Basalt or Strata started.

## 4e8ab56 — 2026-12-08
### Desktop App
- Start with Basalt / Start with Strata now hides the agent's own model, its Context length and the MODEL header: the server's settings take their place.
- The Model presets band names the server, and its Preset button lists that server's presets and Custom while Start with is on.
- Strata's engine settings show in up to three columns (two on smaller windows); Basalt's in two.
- The server's Context slider moves to any size in 1,024 steps, with a box for an exact number.
- System prompt (Chat) and Settings fold from their headers; the app remembers which are folded.
- The thinking budget now shows for an agent on Basalt and is sent to Basalt with each request.

## cc4b90c — 2026-12-08
### Web App
- Fixed: quitting a second copy of the app (or turning the phone app off in it) no longer takes the phone app offline for the copy still running. The app turns Tailscale Serve off only if it still points at its own phone app.

## db1359c — 2026-12-08
### Desktop App
- Start with Basalt / Start with Strata in an agent's Model settings now has a folding Basalt settings or Strata settings section, below Context length, with every setting the server's pill has: model, vision, context and the engine rows. A preset fills them; changing any of them (context too) makes it Custom.
- While Start with is on, the settings only the app's own llama-server uses are hidden. Top K, Min P and Repetition penalty now reach Basalt and Strata.
- In Tandem, Chat shows a Lead Context card with a Partner Context card below it when the Partner has its own context and has replied.
- Fixed: an agent started on a Strata preset could launch Strata with the wrong preset name; settings it left behind are repaired.

### Web App
- In Tandem, the chat header has a context ring each for the Lead and the Partner, and the context popover shows both cards.

## 2141435 — 2026-12-08
### Desktop App
- The README has fresh pictures (Tandem, Start with Basalt, the Basalt pill) and an Install section: the release or the source, each by hand or with your AI coding agent.
- The repository history was rewritten again, to drop old screenshots. A copy cloned before this update cannot update in place: run `git fetch` then `git reset --hard origin/master` in its folder, or download the release again.

## fccd66a — 2026-12-08
### Desktop App
- Version 1.0.0, the first release on GitHub Releases: a ready-to-run zip that also carries Strata and Basalt. The app finds them in its components folder with no setup.
- The repository history was rewritten to remove personal details. A copy cloned before 2026-12-08 cannot update in place: clone it again, or run `git fetch` then `git reset --hard origin/master` in its folder.

### Web App
- A project run started from the phone in Tandem is refused with a note to pick another workflow, as on the desktop.

## 3034ea6 — 2026-12-08
### Desktop App
- Tandem is now a workflow: Settings > Models & Agents > Workflow > Tandem (Lead + Partner), with Automatic swaps under it. When the Lead gets stuck, its Partner takes over until the problem is fixed, then hands back. Tandem has no project runs, so Start project is hidden.
- A new PARTNER agent with its own model settings; in Tandem the agents read LEAD > PARTNER > VOICE. The Tandem section on each agent's page is gone.
- Every agent's Model settings have Start with Basalt and Start with Strata: pick a preset or Custom, and that agent runs on that server, which starts (or restarts) with those settings before its turn.
- In Tandem, the chat box picker has two columns, Lead and Partner, with "Next message: Partner" and one purpose for both. The button reads "Lead ⇄ Partner".
- The Updates window's release notes now use the theme's text colour.
- The local API's /v1/images/generations and the images tool for Claude take a start picture (image to image) with a strength.

### Web App
- Settings > Agents has the Tandem workflow and Automatic swaps.
- Agent pages have Start with Basalt and Start with Strata, with the preset (Custom is set up on the PC).
- In Tandem, the options menu's Send to shows the Lead and Partner columns.

## 8982299 — 2026-12-08
### Desktop App
- Tandem mode: on any agent's page you can pair it with a partner agent. When the agent gets stuck (a check keeps failing after its edits, it repeats itself, or it runs out of steps), the partner takes over the task, and once the problem is fixed the first agent carries on.
- Any agent can be either side: local, Basalt, Strata or online. When both sides are Basalt, you pick a fast pack and a deep pack (for example Qwen4 and Flash Next), and Basalt swaps between them.
- Automatic swaps are on by default. Turn them off and the chat only tells you when the agent looks stuck.
- The chat shows a line when it hands over and when it hands back.
- The To: menu has "Next message: <partner>" to send just your next message to the partner.

### Web App
- The phone's agent settings have the same Tandem rows.
- The options menu has the one-message hand-over, and the chat shows the hand-over lines.

## b3f7766 — 2026-12-07
### Desktop App
- The Basalt menu has an Uncensored switch for Flash Next: it removes the model's refusals while it runs, using the refusal-direction file in your models folder. It shows only for a Flash Next pack when that file is there, and presets remember it.

### Web App
- The phone's Basalt sheet has the same Uncensored switch.

## 313f22a — 2026-12-07
### Desktop App
- The update icon at the bottom of the left bar now lights up when anything has an update: the app, Strata, Basalt, llama.cpp or Pi. The number on it says how many.
- The updates window lists each one with what you have and what's newest, and the full notes for every release in between. The app's own notes are split into Desktop App and Web App.
- Each item has its own Update button. If that program is running, the app asks before stopping it, and No leaves it running. Basalt's button opens its rebuild guide.
- While Strata updates, Strata can't be started; the Strata pill shows "Strata updating…".
- The Strata pill's settings are in two columns, and there is a Model picker: choose any model Strata has installed, or keep the preset's own. Presets remember the model.
- Settings shows the Strata version that's actually installed.

### Web App
- Settings > About lists the available updates (to read; updating is done on the PC).
- The Strata sheet has the same Model picker.

## 9b8d334 — 2026-12-07
- The app is now called Y-LAI Lab: the window, the tray, the phone app and the program file (Y-LAI Lab.exe). Your old shortcuts and taskbar pins still open it.
- Your data moves to the Y-LAI Lab folder by itself on first start, with nothing to redo; the old folder name still leads to it. Start with Windows follows the new name.
- Windows may ask once to let Y-LAI Lab through the firewall, because the program's name changed. Allow it so your other PCs and the phone can connect.
- The PC app uses the Geist font for text and titles, and Geist Mono for code and numbers.
- When a worker's purpose has turned off a tool your message needs (making pictures, the browser), the model asks, and you can turn it on for this message or for the whole conversation. Tools you turned on show as chips you can remove.
- The worker menu (To: …) has a Purpose picker, as the phone has.

## 02f0896 — 2026-12-07
- A new worker purpose, Images: the worker makes and edits pictures with your image model (an attached photo included) instead of trying to install software or download models.
- The phone app's options menu (the sliders button) has a Purpose row: change what the chat's worker is for without opening its settings.

## 5c8d01c — 2026-12-07
- A photo taken with the phone held upright shows the right way up in the chat, on the PC and to the model.
- Your sent message on the phone shows only what you typed, with the photo underneath; tap the photo for full screen.
- While a model works, the phone stays responsive: Stop, the message box and the header's buttons take a tap at once.
- Reopening the phone app mid-reply shows all the thinking and work so far, instead of only the latest part.

## 8fc346e — 2026-12-07
- On an iPad or a computer, the phone app's Images page is laid out like the desktop's: the settings on the left with the prompt filling the height and sliders for Steps and Guidance, the picture large on the right with 100%, Fit and Full size, and the gallery as a strip underneath. Held upright, the picture, the gallery and the settings stack. Phones are unchanged.

## 84bb712 — 2026-12-07
- The phone app's message box is shorter: on an iPad or a computer every control sits on one line with the mic and send; on a phone the camera, mic and send sit beside the text, and Research moves into the options sheet.
- The message box's + is now a sliders button, since it opens all the options, not only attachments.
- The phone app's PC switcher is the PC's name (★ for the primary). Each PC has a pencil to rename it on that phone or iPad.
- Settings has a cog icon on the phone, and the panel's foot shows your profile name and picture from the PC.

## 1fcc48c — 2026-12-07
- A picture you attach on the phone shows as a thumbnail, as on the PC, dimmed until it has uploaded.
- On an iPad or a computer, attachments line up with the centred message box.

## 2f594e2 — 2026-12-07
- On a phone, the camera button sits in the message box, left of the microphone and send.
- Every dropdown in the phone app uses the dark theme, including the list that opens.

## 382b282 — 2026-12-07
- The phone app's chats and code chats live in the left panel, as on the PC, grouped and foldable, with your lifetime tokens at its foot. The app opens to a new empty chat.
- On an iPad or a computer in landscape, a new chat shows "Start a conversation" with the message box centred; phones and portrait keep the box at the bottom.
- The phone's PC switcher marks the primary PC with a ★.
- A Camera button beside Photos takes a picture with the phone's camera and attaches it to the chat.
- The phone's back gesture on an open chat opens the panel and keeps the chat, as the header's back arrow does.
- A picture from an earlier message can still be opened by the model later in the chat: its path stays in the message and the model opens it when needed.

## ae06226 — 2026-12-07
- The phone app has a new look: Geist type throughout, themed scroll bars, no line above the message box, and smooth iOS-style switches.
- On an iPad or a computer in landscape, the phone app's sidebar is narrower and can be hidden, and the header lines meet the sidebar's as one straight line.
- Chats and code chats on the phone share one Files, Browser and Terminal panel: a sheet in portrait, or a column beside the chat in landscape that you can widen by dragging its handle.
- The to-do list sits above the message box in both Chat and Code and folds away with its centred bar. Code chats show the task and its times only in a project.
- The phone's Browser fills the screen like a Safari page, shows where you tap, and keeps Keyboard and the ⋯ switches in the header in landscape. A picture opens at its own shape.
- Settings on the phone can turn Projects on or off, as on the PC.
- With Full access on, a chat's Files on the phone browses your home folder and every drive (never System32, .git folders or api_key.txt).
- Fixed on the phone: the browser picture, read-aloud and dictation were blocked; the browser's ⋯ switches could not be turned on; and the panel kept polling the PC after its sheet closed.

## aa8c717 — 2026-12-07
- Pictures a chat makes (a chart, a plot) show in the conversation where they belong, on the PC and the phone; several sit side by side with captions. A copy is kept, so it still shows if the original moves.
- Headings and titles use the same sans font as the rest of the app, on the PC and the phone.
- On an iPad or a computer in landscape, the phone app always shows the full chat box.
- Strata, Basalt and models on your own PCs now get your memory (they were treated as hosted models).

## 21a1099 — 2026-12-07
- Starting Strata or Basalt from the phone app picks its worker in Chat and Code, as the PC's button does.

## 5bff7fc — 2026-12-07
- The phone app's Start Strata and Start Basalt sheets match the PC popovers: pick, save and delete presets, and every Engine setting (for Basalt: KV, KV resident, draft tokens, one at a time, RAM reserve, RAM for experts and VRAM reserve).
- The phone's sheets fill as they open, so a quick tap no longer shows an empty model list.

## 701fc9f — 2026-12-06
- The app comes with a Strata worker ("Flash Next Fast") and a Basalt worker, made at start when this PC (or the primary) has the engine and no worker points at it yet.
- Starting Strata or Basalt from its button picks its worker in the Chat and Code message boxes, and shows it in Chat's worker list.
- On the primary PC the Strata worker follows the running Strata's port and model, as the Basalt worker does.

## c0acb57 — 2026-12-06
- Start Basalt shows every engine setting a preset carries: KV, KV resident, draft tokens, one at a time, RAM reserve, RAM for experts and VRAM reserve. Saving a preset keeps exactly what is shown, and each model starts from its own defaults on Custom.
- With the RAM reserve off, Basalt always gets a cap on the RAM it takes for experts (35 GB unless you pick one).
- Start Strata has an Engine section: KV, drafting, MTP, parallel, KV resident, VRAM reserve, draft tokens and confidence, expert cache, prefill, PCIe share, threads, prompt-cache spread and more, each "Preset default" until you set it. Presets save them all.
- Load models lists only workers with a model of their own, and the chat's worker picker has a Load button beside each worker.

## c9e732a — 2026-12-06
- Start Basalt has KV and KV resident rows: KV lists only the formats the chosen model accepts (no fp8 for Flash Next or Qwen4, which refused it), and KV resident defaults to 32K for them so long chats keep room.
- q4_0, k8v4 and k8v5 KV formats now reach Basalt instead of turning into int8.

## 6f2cc35 — 2026-12-06
- Profile opens as a pop-up window, like Settings.
- The Strata and Basalt popovers open just under the title bar.
- Context in both popovers is a slider that locks to each size, with a tick at every size.
- Save your own Strata and Basalt presets ("Save as preset…" beside Start) and delete them; Strata gets presets too.
- A new Code conversation starts on the worker you last picked, not always the lead.
- Basalt presets can keep VRAM free for the desktop (VramReserve, passed as --vram-reserve-mib).

## a23205a — 2026-12-06
- Start Basalt: the Preset dropdown lists each model once; pick one and a Context Preset slider snaps between its saved contexts.
- The Strata and Basalt popovers have the Model Settings look: small-capitals headers, lines between rows, large values.
- Profile opens as a full page: picture, name, credit, usage stats, a year of token activity and your PCs.

## 6fe7658 — 2026-12-06
- Send now on a message that is still "Steering…" stops the reply and sends it next, as Enter does mid-reply.
- In Code, the model crunches images and data with a Python script instead of slow PowerShell loops, and sets a timeout on long commands.
- A layout glitch in a long reply no longer opens dozens of error windows: it is only logged, and only one error window shows at a time.

## 727b351 — 2026-12-06
- Memory saves only when you ask: say "remember this", "don't forget", "keep in mind", "from now on" and the like, and the model saves it from the conversation. A "Saved to memory" notice shows each save. Nothing is saved automatically after every turn any more.
- Every memory goes to the model on each message (up to about 3,000 characters), instead of a keyword search picking some.
- Workers have a Purpose (General Communications, Research, Coding, Web Development, Program Development, Default) that tunes their prompt, tools and settings. A new custom worker asks what it's for first, and Model Settings has a Purpose dropdown in the Model Presets header, now one row with the Preset dropdown and Revert, Save and lock on the right.
- Custom workers start with the Lead prompt. Prompts are shorter with the hard rules first, and the prompt and tools stay the same between turns so the model can reuse them.
- In Code, the project's checks run by themselves after edits (up to two rounds).
- "Drop files here" goes away when a dragged file leaves the window without being dropped.

## cafaca4 — 2026-12-06
- Several pictures asked for in a chat are made in one go: Strata or Basalt comes back 10 seconds after the last picture, not between them.
- After a batch of pictures, the next request for more makes them all again instead of one per reply.
- Settings shows the Strata and Basalt versions in use above the app's version.
- Basalt presets can keep part of the conversation memory on the GPU, cap the RAM used for experts, and turn the RAM guard off.

## dc50893 — 2026-12-05
- In-app updates: when a newer version is published, an update icon appears left of the call button. Click it to see what changed, then Update to close, update and reopen the app in the tray.
- If an update can't finish, the app reopens on the version it had and shows why.
- "Quit" from the command line now closes the copy it was run from, even when another copy is open.

## 0bb461b — 2026-12-05
- A picture made on the Images page (or by an app) no longer unloads the image model or restarts Strata or Basalt. A chat's own picture still brings them back afterwards.
- Long Basalt chats on Flash Next no longer run out of GPU memory: older tool results are trimmed a step at a time, so Basalt can reuse the conversation instead of re-reading all of it.
- Basalt presets have a RAM reserve setting, and there is a "Flash Next | 128K" preset.

## 3fe9521 — 2026-12-05
- "Thought for N seconds" counts up live while the model thinks.
- The reply footer ends with how long the turn took, after the Task tokens.
