"""Upscales a finished video to 1080p with Real-ESRGAN's anime video model (the launcher's "Upscale to 1080p", MainWindow.VideoShots.cs).

Usage: <python with PyAV> video_upscale.py <realesrgan-ncnn-vulkan.exe> <in.mp4> <out.mp4> [<height>]  (1080, 1440 for 2K, 2160 for 4K)

The frames go to PNGs in a temporary folder, realesrgan-ncnn-vulkan (Vulkan, small tiles so it fits beside a loaded model) enlarges
them 2, 3 or 4 times (model_scale) with realesr-animevideov3, and they are encoded again at <height> (default 1080) on the shorter side, the sound kept. Run with
the video engine's Python: ComfyUI ships PyAV and Pillow.
"""
from __future__ import annotations

import subprocess
import sys
import tempfile
from fractions import Fraction
from pathlib import Path

import av
import numpy as np

from video_join import _sound

MODEL = "realesr-animevideov3"


def model_scale(source_short: int, short: int) -> int:
    """The smallest of realesr-animevideov3's x2, x3 and x4 that takes the shorter side to `short` (x4 when none does)."""
    return next((s for s in (2, 3) if source_short * s >= short), 4)


def target_size(width: int, height: int, short: int) -> tuple[int, int]:
    """(w, h) with the shorter side `short`, the aspect kept, both even (yuv420p)."""
    scale = short / min(width, height)
    return round(width * scale / 2) * 2, round(height * scale / 2) * 2


def upscale(exe: str, src: str, out: str, short: int = 1080, run=subprocess.run) -> None:
    with tempfile.TemporaryDirectory(prefix="yl-upscale-") as tmp:
        frames_in, frames_out = Path(tmp, "in"), Path(tmp, "out")
        frames_in.mkdir()
        frames_out.mkdir()
        with av.open(src) as f:
            stream = f.streams.video[0]
            fps = stream.average_rate or Fraction(24)
            count = 0
            for frame in f.decode(video=0):
                frame.to_image().save(frames_in / f"{count:06d}.png")
                count += 1
            rate = f.streams.audio[0].rate if f.streams.audio else None
            scale = model_scale(min(stream.width, stream.height), short)
        if not count:
            raise ValueError("the video has no frames")
        done = run([exe, "-i", str(frames_in), "-o", str(frames_out), "-n", MODEL, "-s", str(scale), "-f", "png", "-t", "256"],
                   capture_output=True, text=True)
        if done.returncode != 0:
            raise RuntimeError("Real-ESRGAN failed: " + (done.stderr or done.stdout or "").strip()[-300:])
        pictures = sorted(frames_out.glob("*.png"))
        if len(pictures) != count:
            raise RuntimeError(f"Real-ESRGAN made {len(pictures)} of {count} frames")
        from PIL import Image
        with av.open(out, "w") as target:
            video = target.add_stream("libx264", rate=fps, options={"crf": "18"})
            video.pix_fmt = "yuv420p"
            with Image.open(pictures[0]) as first:
                video.width, video.height = target_size(*first.size, short)
            audio = target.add_stream("aac", rate=rate, layout="stereo") if rate else None
            for n, path in enumerate(pictures):
                with Image.open(path) as img:
                    picture = av.VideoFrame.from_image(img.convert("RGB").resize((video.width, video.height), Image.LANCZOS))
                picture.pts, picture.time_base = n, 1 / fps
                for packet in video.encode(picture.reformat(format="yuv420p")):
                    target.mux(packet)
            for packet in video.encode():
                target.mux(packet)
            if audio:
                sound = _sound(src, rate, count, float(fps))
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
        upscale(args[0], args[1], args[2], int(args[3]) if len(args) > 3 else 1080)
    except Exception as error:  # the launcher shows the line
        print(f"{type(error).__name__}: {error}", file=sys.stderr)
        sys.exit(1)
