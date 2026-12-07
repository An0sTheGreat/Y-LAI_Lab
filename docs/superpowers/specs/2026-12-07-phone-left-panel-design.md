# Phone app: chats in the left panel, desktop-style (design)

Approved by the owner on 2026-12-07 ("Correct - build it").

## Why

The phone web app has a separate Chats page; the desktop app keeps every conversation in its left sidebar. the owner wants
the phone's left panel to look almost like the desktop's (his screenshot of the desktop sidebar is the reference), and the
app to open to a new chat.

## The left panel (`#drawer`), top to bottom

1. **Top:** the collapse arrow (`.navhide`, large screens) and the PC switcher (today's PCS list): the current PC as
   "★ NAME · primary" when it is the primary, the other PCs to switch to. Stands where the desktop has Local/Synced/Remote
   (the phone has no mode switch).
2. **New** (a new chat) and **Search** (today's `#sheet-search`). No New Project: projects start only on the PC.
3. **MODEL CONTROL:** Model Settings (`view-models`), Remote API (`view-remoteapi`), Unload all models, Start Strata,
   Start Basalt (moved up from the panel's foot; same buttons, same behaviour).
4. **CREATOR SUITE:** Images (`view-images`).
5. **INTELLIGENCE LAB:** Skills (`view-skills`), Memory (`view-memory`), Knowledge (`view-knowledge`), System Monitoring
   (`view-system`).
6. **CHAT:** Chat-kind groups (their chats indented under them) then Chat-kind chats in no group; a **+** on the heading
   starts a new chat.
7. **CODE:** the same for Code chats; **+** starts a new code chat (today's new code chat flow: pick a folder).
8. **PROJECTS:** + New Project's conversations (today's `projectChats`), or "No projects yet"; hidden when Projects is
   off in Settings.
9. **ARCHIVED:** folded, with its count, as on today's Chats page.
10. **Foot:** profile picture, name and lifetime tokens, with the Settings gear (like the desktop's bottom row).

Section headings (MODEL CONTROL, CREATOR SUITE, INTELLIGENCE LAB, CHAT, CODE, PROJECTS) fold with a chevron like the
desktop's; each fold state is kept in localStorage. Rows keep today's behaviour: long press for the chat menu
(`askDeleteChat`) and the group menu (`#sheet-projmenu`), the live "replying" dot, the open chat highlighted. The list
reloads as the Chats page does today (on load, after changes, when the page is shown again).

Left out until the phone has the feature: Model Hub, Text to Speech, Learning, the call button, New Project.

## The Chats page goes

`view-chats` and its All/Chat/Code filter are removed: the CHAT and CODE sections replace the filter. Everything the
page did (groups, recents, project chats, archived, search, group menu, long-press menus, new chat in a group) lives in
the panel. Images and Skills no longer need to be reached through Settings (their Settings rows may stay).

## Opening and navigation

- The app opens to a new, empty chat (the router's root is the new chat, not `chats`).
- Phones and small screens: the chat header's back arrow opens the panel (there is no list page to go back to); the
  right-swipe that opened the drawer from Chats opens it from the root chat.
- Large screens (pinned panel): the list is always beside the chat.

## New chat on large screens in landscape

On a pinned (iPad/computer) screen, an empty new chat shows "Start a conversation" and the line
"Ask anything; the model can hand parts off to other workers when needed." centred, with the full message box (the
landscape full box) centred under it; once the first message is sent, the box returns to the bottom. Geist, not the
desktop's serif. Phones and portrait keep the box at the bottom as today.

## Constraints

- The approved concept (`docs/concepts/web-code-chat-concept.html`) still decides the look: Geist, 216 px pinned
  sidebar, the 61 px header cross, iOS motion, themed scroll bars.
- Every existing feature stays reachable (the owner's rule): nothing on the Chats page or in the drawer may be lost.
- Projects off hides PROJECTS (the server already leaves project conversations out).
