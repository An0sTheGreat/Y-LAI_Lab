"""engine/video_join.py: run with a Python that has PyAV (the video engine's, e.g. Comfy Desktop's .venv); skipped elsewhere."""
import sys
import tempfile
import unittest
from fractions import Fraction
from pathlib import Path

try:
    import av
    import numpy as np
except ImportError:  # the engine's own Python has no PyAV
    av = None

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))


def clip(path: Path, frames: int, audio: bool = True, fps: int = 24) -> Path:
    with av.open(str(path), "w") as out:
        v = out.add_stream("libx264", rate=fps)
        v.width, v.height, v.pix_fmt = 64, 64, "yuv420p"
        a = out.add_stream("aac", rate=48000, layout="stereo") if audio else None
        for i in range(frames):
            img = np.full((64, 64, 3), (i * 9) % 256, dtype=np.uint8)
            for p in v.encode(av.VideoFrame.from_ndarray(img, format="rgb24")):
                out.mux(p)
        for p in v.encode():
            out.mux(p)
        if a:
            n = int(48000 * frames / fps)
            t = np.arange(n) / 48000
            tone = (0.2 * np.sin(2 * np.pi * 440 * t)).astype(np.float32)
            frame = av.AudioFrame.from_ndarray(np.stack([tone, tone]), format="fltp", layout="stereo")
            frame.sample_rate, frame.pts, frame.time_base = 48000, 0, Fraction(1, 48000)
            for p in a.encode(frame):
                out.mux(p)
            for p in a.encode():
                out.mux(p)
    return path


def probe(path: Path) -> tuple[int, float | None]:
    """The video's decoded frame count and the audio's duration in seconds (None without audio)."""
    with av.open(str(path)) as f:
        frames = sum(1 for _ in f.decode(video=0))
    with av.open(str(path)) as f:
        if not f.streams.audio:
            return frames, None
        samples = sum(fr.samples for fr in f.decode(audio=0))
        return frames, samples / f.streams.audio[0].rate


@unittest.skipIf(av is None, "needs PyAV")
class VideoJoinTests(unittest.TestCase):
    def setUp(self):
        import video_join
        self.join = video_join.join
        self.dir = Path(tempfile.mkdtemp())

    def test_join_drops_the_repeated_frames(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25)), str(clip(self.dir / "b.mp4", 25))])
        frames, audio = probe(out)
        self.assertEqual(frames, 49)
        self.assertAlmostEqual(audio, 49 / 24, delta=0.05)

    def test_join_handles_missing_audio(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25, audio=False)), str(clip(self.dir / "b.mp4", 25))])
        frames, audio = probe(out)
        self.assertEqual(frames, 49)
        self.assertIsNotNone(audio)
        self.assertAlmostEqual(audio, 49 / 24, delta=0.05)

    def test_join_three_shots(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / f"{n}.mp4", 25)) for n in "abc"])
        self.assertEqual(probe(out)[0], 73)

    def test_join_without_any_audio_writes_video_only(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25, audio=False)), str(clip(self.dir / "b.mp4", 25, audio=False))])
        self.assertEqual(probe(out), (49, None))


if __name__ == "__main__":
    unittest.main()
