"""Joins a video's shots into one MP4 (the launcher's Video Generation shots, MainWindow.VideoShots.cs).

Usage: <python with PyAV> video_join.py [--twos] [--overlap N] <out.mp4> <fps> <shot1.mp4> [<shot2.mp4> ...]

Each shot after the first starts on the previous shot's last frame, so its first video frame and the matching 1/fps s of
its sound are dropped. The sound crossfades for 40 ms at each join. --overlap N: each later shot opens by re-rendering the
previous shot's last N frames (MiniMax H3's overlapping shots): those N frames are dropped (N1,N2,...: one per later shot, 0 a cut), and the sound crossfades across
all of them, the previous shot's music fading into the same music carried on. --twos: anime timing "on 2s", every other frame of the
result held for two frames (12 drawings a second in a 24 fps file), the frame count and the sound unchanged; one shot is
just retimed. Run with the video engine's Python: ComfyUI ships PyAV.
"""
from __future__ import annotations

import sys
from fractions import Fraction

import av
import numpy as np

CROSSFADE_S = 0.040


def _sound(path: str, rate: int, frames: int, fps: int) -> np.ndarray:
    """The shot's sound as float32 (2, n) at rate, n exactly its video's length (silence where it has none)."""
    want = round(frames * rate / fps)
    parts: list[np.ndarray] = []
    with av.open(path) as f:
        if f.streams.audio:
            resampler = av.AudioResampler(format="fltp", layout="stereo", rate=rate)
            for frame in f.decode(audio=0):
                parts += [r.to_ndarray() for r in resampler.resample(frame)]
            parts += [r.to_ndarray() for r in resampler.resample(None)]
    pcm = np.concatenate(parts, axis=1).astype(np.float32) if parts else np.zeros((2, 0), np.float32)
    return np.pad(pcm[:, :want], ((0, 0), (0, max(0, want - pcm.shape[1]))))


def _rate(shots: list[str]) -> int | None:
    """The first shot's sound rate; None when no shot has sound."""
    for path in shots:
        with av.open(path) as f:
            if f.streams.audio:
                return f.streams.audio[0].rate or 48000
    return None


def join(out: str, fps: int, shots: list[str], twos: bool = False, overlap: int | list[int] = 1) -> None:
    """overlap: the frames each later shot repeats, or a list of them, one per later shot (0: a cut, nothing repeated)."""
    rate = _rate(shots)
    overlaps = overlap if isinstance(overlap, list) else [overlap] * max(0, len(shots) - 1)
    with av.open(out, "w") as target:
        video = target.add_stream("libx264", rate=fps, options={"crf": "18"})
        video.pix_fmt = "yuv420p"
        audio = target.add_stream("aac", rate=rate, layout="stereo") if rate else None
        size: tuple[int, int] | None = None
        index = 0
        held = None  # on 2s: the frame shown again at the next odd index
        sound = np.zeros((2, 0), np.float32)
        for k, path in enumerate(shots):
            frames = 0
            overlap = overlaps[k - 1] if k else 0
            drop = round(rate * overlap / fps) if rate else 0
            fade = (min(round(rate * CROSSFADE_S), drop) if overlap == 1 else drop) if rate else 0
            with av.open(path) as f:
                for n, frame in enumerate(f.decode(video=0)):
                    frames += 1
                    if k > 0 and n < overlap:
                        continue  # the previous shot's last frame(s) again
                    if size is None:
                        size = (frame.width, frame.height)
                        video.width, video.height = size
                    picture = frame.reformat(width=size[0], height=size[1], format="yuv420p")
                    if twos and index % 2:
                        picture = held
                    held = picture  # the encoder copies a frame when it takes it: a held one can go in twice
                    picture.pts, picture.time_base = index, Fraction(1, fps)
                    index += 1
                    for packet in video.encode(picture):
                        target.mux(packet)
            if rate:
                pcm = _sound(path, rate, frames, fps)
                if k == 0:
                    sound = pcm
                else:  # overlap `fade` samples and drop the rest of the repeated frame's sound
                    pcm = pcm[:, drop - fade:]
                    if fade:
                        ramp = np.linspace(0.0, 1.0, fade, dtype=np.float32)
                        sound[:, sound.shape[1] - fade:] = sound[:, sound.shape[1] - fade:] * (1 - ramp) + pcm[:, :fade] * ramp
                    sound = np.concatenate([sound, pcm[:, fade:]], axis=1)
        for packet in video.encode():
            target.mux(packet)
        if audio:
            step = audio.codec_context.frame_size or 1024
            for start in range(0, sound.shape[1], step):
                chunk = av.AudioFrame.from_ndarray(np.ascontiguousarray(sound[:, start:start + step]), format="fltp", layout="stereo")
                chunk.sample_rate, chunk.pts, chunk.time_base = rate, start, Fraction(1, rate)
                for packet in audio.encode(chunk):
                    target.mux(packet)
            for packet in audio.encode():
                target.mux(packet)


if __name__ == "__main__":
    try:
        args = sys.argv[1:]
        twos = args[:1] == ["--twos"]
        args = args[1:] if twos else args
        overlap = [int(x) for x in args[1].split(",")] if args[:1] == ["--overlap"] and "," in args[1] else int(args[1]) if args[:1] == ["--overlap"] else 1
        args = args[2:] if args[:1] == ["--overlap"] else args
        join(args[0], int(args[1]), args[2:], twos, overlap)
    except Exception as error:  # the launcher shows the line
        print(f"{type(error).__name__}: {error}", file=sys.stderr)
        sys.exit(1)
