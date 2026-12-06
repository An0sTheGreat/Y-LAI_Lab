# Changelog

What changed in each published version, newest first. The in-app updater shows the sections you missed. Each heading starts
with the first 7 characters of the commit the publish was built from (the commit named in "Publish the launcher built from
<sha>"), then the date: `## 1a2b3c4 — 2026-12-04`. Below it, short plain-language bullets.

## fe8ad22 — 2026-12-06
- Several pictures asked for in a chat are made in one go: Strata or Basalt comes back 10 seconds after the last picture, not between them.
- After a batch of pictures, the next request for more makes them all again instead of one per reply.
- Settings shows the Strata and Basalt versions in use above the app's version.
- Basalt presets can keep part of the conversation memory on the GPU, cap the RAM used for experts, and turn the RAM guard off.

## f81a43e — 2026-12-05
- In-app updates: when a newer version is published, an update icon appears left of the call button. Click it to see what changed, then Update to close, update and reopen the app in the tray.
- If an update can't finish, the app reopens on the version it had and shows why.
- "Quit" from the command line now closes the copy it was run from, even when another copy is open.

## be7cfd4 — 2026-12-05
- A picture made on the Images page (or by an app) no longer unloads the image model or restarts Strata or Basalt. A chat's own picture still brings them back afterwards.
- Long Basalt chats on Flash Next no longer run out of GPU memory: older tool results are trimmed a step at a time, so Basalt can reuse the conversation instead of re-reading all of it.
- Basalt presets have a RAM reserve setting, and there is a "Flash Next | 128K" preset.

## b02ef47 — 2026-12-05
- "Thought for N seconds" counts up live while the model thinks.
- The reply footer ends with how long the turn took, after the Task tokens.
