# Phone app: build the approved concept (design)

**Look reference (approved by the owner 2026-12-07):** `docs/concepts/web-code-chat-concept.html`. The concept decides look and
layout only; every existing feature, setting and screen of the phone app stays (`docs/concepts/README.md`, the rule for building
from a concept). The owner: "all of my requested changes to the UI should be retained across all currently available features" —
apply each rule below to every screen it touches, not only the ones the concept draws (20 views: chats, chat, code, images,
skills, settings and its pages, system, browser, memory, knowledge, usage, voice, about, agents, remote API...).

## Requirements

1. **Geist everywhere.** `web/assets/fonts/Geist-Variable.woff2` and `GeistMono-Variable.woff2` (already copied, OFL at
   `web/assets/Geist-OFL.txt`) replace Inter and JetBrains Mono in the web app; the Inter/JetBrains TTFs leave `web/assets/fonts`.
   `--font`/`--display` = Geist, `--mono` = Geist Mono. The About page's font credit names Geist.
2. **Themed scroll bars** on every scrolling area: thin, dark (#4a4a4a thumb, transparent track), rounded, no arrow buttons.
   Today they are hidden (`styles.css` ~202); make them visible and themed instead. Small scrollers that hide theirs on purpose
   (chip rows, tab strips) may stay hidden.
3. **No line above the message box** (`.composer` border-top), every screen size.
4. **Switches (`.switch`) are iOS-style:** 51x31 track, 27px white knob with shadow, accent track when on. Only the switch
   animates (no press effect on the row/card around it). Held: the knob stretches (34x25). Flipped: a 0.26s "liquid" move — it
   stretches toward its destination, arrives, squashes against the end and bounces back — the knob always stays at least 1px
   inside the pill. Exact keyframes: the concept's `dropOn`/`dropOff` and `.sw` rules (copy them). The animation plays only on a
   flip, not on first paint. Every switch in the app (index.html and the js that creates them) gets this.
5. **Motion:** iOS curve `cubic-bezier(.32,.72,0,1)` for things that slide (drawer, sheets, sidebar, workspace column: ~.4s);
   menus/popovers fade and scale in with a spring (`cubic-bezier(.34,1.36,.64,1)`, ~.3s); buttons (icon buttons, chips, send)
   scale to .94 while pressed; rows and cards do not. A new screen slides in (opacity + 14px, .38s).
6. **iPad sidebar (pinned, `body.pinned`):** 216px wide (was 290), collapsible: a sidebar button at the right of its header
   collapses it (slides away, .4s iOS curve) and the same icon appears at the left of every screen's header to bring it back;
   remembered (localStorage). Smaller screens keep the slide-over drawer; a phone in landscape keeps its rail. A long account
   email ends in an ellipsis.
7. **Header cross (pinned):** every screen's header bottom line sits exactly on the sidebar header's bottom line (keep the
   sidebar's height; make all screen headers match it) — a perfect + where they meet, on every screen, sidebar open or not.
8. **Chat and Code screens, portrait:** a plain chat — no segment bar. Files, Browser, Terminal (and Run, in a project) are items
   in the header's ⋯ menu and open in a bottom sheet with a segment bar to switch between them. Standard chats get the same
   Files, Browser and Terminal as code chats.
9. **Chat and Code screens, landscape (phone landscape and iPad/pinned):** the conversation, plus a right **workspace column**
   with tabs Files | Browser | Terminal (| Run in a project). It starts collapsed; a panel button in the header toggles it
   (.4s). Its left edge has an upright grab bar (4x54px pill, centred vertically; 66px while hovered or dragged) to resize it by
   dragging: minimum = its first size (300px on a phone, 330px on an iPad), maximum 60% of the screen; width remembered.
   Terminal is its own tab (out of Files).
10. **Task strip** (Task / TASK TIME / TURN) shows only in a project conversation while Projects is on; a plain code chat shows
    its folder and state ("Downloads · Ready") under the title instead.
11. **Projects setting** on the phone, as on the PC: a switch in Settings (same wording as the desktop: "New Project, the
    Projects section and the project controls (PROJECT.md, Start project). Off: just Chat and Code; your projects are kept and
    come back when it is on."). It reads/writes the PC's `AppSettings.Projects`. Off hides New Project, the Projects section and
    the project controls on the phone.
12. **To-do card in Chat and Code** (as the desktop): just above the message box, joined to it; the model's latest `todo` list.
    A centred grab bar (36x4 pill) folds it to the current item and unfolds it, with a quick smooth slide (.4s iOS curve, no
    bounce). Open: no count. Folded: "2 of 4" at the end of the current item's line. Chat turns' to-dos (stored today as
    `conv.Todo` but never drawn on the phone) are drawn too, live and on reload.
13. **Browser:** the PC page fills the whole area edge to edge like Safari (no small centred rectangle), on every screen size;
    the PC tab's viewport is sized to match the phone's page area where the PC side supports it. A picture shown in the browser
    keeps its aspect ratio and fits (contain). Tabs and the address share one line. Phone portrait: Keyboard, Follow the model,
    reload and ⋯ in a bar under the page. Phone landscape and iPad: they sit at the right of the Browser header so the page
    reaches the bottom. Keyboard opens a tray (type field + Type, keys) that slides open. ⋯ holds the two switches (Follow the
    model; Let the model use mouse and keyboard). A tap ring shows where a tap clicks. Fix the broken shot ("The shown tab" alt
    text showing instead of the page). In the workspace column / sheet it shows compact with a button to open it full screen.

## Non-goals
The desktop app's look (another session; it takes Geist separately). New features beyond those listed.

## Approaches
1. **Picked: restyle the existing app in place**, task by task, keeping its ids and APIs where possible (tests and smokes pin
   them). 2. Rebuild screens from the concept's markup — rejected: it would drop features the concept never drew.
