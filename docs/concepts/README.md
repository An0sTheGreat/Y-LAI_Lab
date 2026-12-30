# Concepts

Clickable design concepts for Agent Orchestrator. Open the HTML files in a browser; none of them is a working app.

- `tts-tab-concept.html`: the Text to Speech tab, in the newest style, approved by the user. The other concepts follow its look.
- `desktop/`: the full desktop concept, one page per tab. To open it, open `desktop/index.html` in a browser (routes are `#chat`, `#tts`, `#settings`, and so on; the six theme swatches are in the top bar).
- `web-code-chat-concept.html`: **approved by the user on 2026-12-07** as the phone app's reference look (phone and iPad, both orientations): plain code and chat screens in portrait, a collapsible and resizable Files / Browser / Terminal column in landscape, the collapsible 216 px iPad sidebar whose header line meets every page's header line, the Projects setting, the to-do card over the message box, the full-screen Browser, Geist, themed scroll bars, iOS-style liquid switches and motion. Added and approved the same day: the shorter message box (one line of controls on an iPad; camera, mic and send beside the text on a phone), the sliders options button, and the PC's name as the switcher with a rename pencil. Later phone app screens follow it.
- `video-gen-left-column-concept.html`: a proposed overhaul of the Video Generation tab's left column (not yet approved): Source as one line that opens to the model, text encoder, engine and files; the negative prompt folded into the prompt box; a first-frame box that takes a dropped picture or a click to browse; Shot, Look (Mode with its sliders under Fine-tune), Options as switches, Advanced folded, and Generate always in view. A switcher shows the ready, primary-PC and setup-needed states.
- `web-app-full-concept.html`: every phone web app screen (20, with sample content) on a phone and an iPad, each in portrait and landscape, and a large screen (Remote mode on a PC, or a desktop browser), in the approved `web-code-chat-concept` look. On a large screen Video Generation is two columns like the desktop tab: the form (source line, prompt with the folded negative, first frame, Shot with the VRAM meter, Look with Fast / Balanced / Quality / Ultra, Options, Advanced, Generate always in view) beside the viewer and gallery. On phones and iPads a Generation / Gallery switch in the header swaps the form for the thumbnails. Nothing on a phone scrolls sideways. Not yet approved. For layout and formatting checks only: nothing is sent anywhere.
- `ylai-icons/`: the Y-LAI Lab icon explorations and the chosen icon (`ylai-icon.ico` and its sizes).
- `../../launcher/AgentOrchestrator/web/`: the live phone web app, built from the user's original `web-app-concept`.
- `../superpowers/specs/2026-11-25-mobile-web-app-design.md`: says the web app was "built so it could one day replace the desktop's", and records that the user then chose a separate web app over one web UI for both.

## Direction under discussion

A WPF frame (sidebar, title bar, tray, dialogs) would host web pages for the occasional tabs: Text to Speech, Images, Model Hub, Skills, Learning, and Memory & Knowledge. Each page's web view is created when the tab opens and closed when it is left, so memory is only paid while one is open. The phone app could reuse those same pages. Not decided.

## Rule for building a tab from its concept (the user's, 2026-11-29)

A concept decides how a tab looks and is laid out. It doesn't decide what the tab contains. When a tab is built as a web
page, it keeps every feature, setting, option and rule the app has today, including anything the concept leaves out or
shows only as a sample. If the concept and the app disagree on content, the app wins; if they disagree on look, the
concept wins. A setting is only dropped when the user says so.
