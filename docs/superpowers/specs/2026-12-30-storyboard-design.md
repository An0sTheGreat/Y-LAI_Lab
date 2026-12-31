# Storyboard: shot pictures from a chat for H3 split videos

## Intent
Split H3 videos lose camera angles. Cut shots (2026-12-30) are now drawn fresh, with the last frame as <Picture 2>. A storyboard picture
made for each cut shot gives the model the framing the shot should open on. The owner pastes a video prompt into a chat and gets those
pictures. The Video tab then renders that prompt with the same shots and pictures.

## Decisions (owner)
- Pictures only for the cut shots, not one per beat: a render uses at most one extra picture a shot, and shot 1 is the first frame.
- A picture is a shot reference (<Picture 2>), never the shot's start frame.
- A tool, not a skill alone: the chat runs the real shot planner, so the beats match the video's. The skill `image-video-beat-references`
  (AppData\Roaming\Y-LAI Lab\skills) tells the chat when to call it.

## Approaches considered
1. Skill only: the chat model copies the planner's rules. It drifts from the code and isn't the chosen planner. Rejected.
2. Tool returns the beats; the chat writes and paints each picture with generate_image. That needs a link from each picture to its shot. Rejected.
3. **Chosen:** a `storyboard` tool plans and paints in one call. Each cut shot's picture is its framing sentence plus the look and cast,
   painted from those words (painting on the first frame kept its layout, so every still looked alike). The plan and pictures are saved together.

## Design
- Engine `storyboard(prompt, image, duration)`. It is offered when chats can make videos with MiniMax H3, Split shots is on, and Image Gen
  is on. It plans with h3="reference" and board=True: a cut shot's prompt names <Picture 2> as the shot's opening framing, and the shot
  carries a "picture" prompt. Each cut shot is painted from text through the launcher's "image" event; the last lets the launcher reload the chat model. A
  "storyboard" event then saves {prompt, seconds, shots[seconds, prompt, cut, picture path]}.
- Launcher: the save goes to Videos\storyboards (a sidecar and a shots file, the same shape as a video's). When a split H3 video is
  queued, a storyboard for the same prompt and length is used first, even with Plan the shots again on. A cut shot with a picture
  uploads that picture as the image feeding <Picture 2>; a missing picture falls back to the last frame.
- Saved shots.json keeps "cut" and "picture", so reusing a video's plan keeps them.

## Left out (later)
A shot-picture strip on the Video tab, the phone app, and choosing pictures by hand. The link between chat and Video tab is the same
prompt text and length.
