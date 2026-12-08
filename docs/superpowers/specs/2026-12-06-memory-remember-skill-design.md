# Memory as a "remember" skill — design (short)

## Why
The owner: memory "isn't really working that well anymore". Today the engine saves automatically after every Chat turn by
asking the model to pull facts out of the user's last message alone, so "remember that" never sees what "that" is,
small models often return no usable JSON or save trivia, and nothing tells the user what was kept. Recall is a keyword
search on any 3+ letter word, so unrelated items come back and decisions rarely do.

## Goals
- Memory is saved only when the user asks, in words such as "remember this", "commit to memory", "don't forget",
  "keep in mind", "note that", "save this", "from now on".
- The saved memory is written from the user's request plus the relevant conversation, as one clear standalone sentence.
- Every saved memory reaches the model on every turn (within a budget), so "from now on…" always applies.
- The user sees what was saved.

## Non-goals / anti-goals
- No automatic memory: a turn without a request saves nothing.
- Memory never reaches a hosted model (MEMORY_LOCAL_ONLY and the memory_used guard stay as they are).
- No "forget this" phrase, no Code-tab memory (Code has no memory today): follow-ups.
- Keep `orchestrator.py`'s prompt and tool changes small (an unmerged branch reworks them).

## Approaches (the owner picked C)
- A. A `remember` tool only: any wording, but small local models may skip the call and nothing is saved.
- B. Engine phrase match only: one extra model call on matching turns, works on any model, misses other wordings.
- **C. Both:** the model has the `remember` tool; when a trigger phrase matches and the model did not call it that
  turn, the engine runs B's save step as a backstop.

## Decisions
- Saving (the owner): C. Automatic extraction after every turn is removed (`extract_memory`, `EXTRACT_PROMPT`,
  `memory_extract`).
- Recall (the owner): all live memories, newest first, every kind, go into the system prompt as one block up to a
  budget (`memory_block_chars` raised from 1500 to 3000). The per-message RELEVANT MEMORY keyword search is
  removed. The `memory` search tool stays for items beyond the budget.
- Existing memories are kept untouched (the owner can clear old auto-saved ones on the Memory page).

## Builder's calls
- `remember(kind, text)` tool, kind one of fact | preference | decision | wording; its description lists the trigger
  phrases and says to write one standalone sentence from the request plus the conversation. Its result says what was
  saved (or that it was already remembered).
- Trigger phrases live in `memory.py` as one case-insensitive regex (`wants_remembered(text)`), also covering
  "remember that/to", "don't let me forget", "make a note", "for future reference", "always … from now on".
- Backstop: one quiet model call with the last few turns (up to ~6 messages) and `memory.REMEMBER_PROMPT`, reply
  parsed with the existing `parse_extracted`; it runs where extraction ran (after the reply, before "suggesting").
- Each save emits `notice` ("Saved to memory: …", an existing launcher toast) and `memory_saved` (existing PC sync),
  and marks the chat memory-used. Voice calls get both the tool and the backstop.
- No launcher change needed; launcher build and `--self-test` prove nothing broke.
