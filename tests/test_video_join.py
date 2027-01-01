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

    def test_level_brings_quiet_sound_up_and_leaves_the_picture(self):
        import video_join
        quiet = np.zeros((2, 48000), np.float32)
        quiet[:, 24000:] = 0.01 * np.sin(2 * np.pi * 440 * np.arange(24000) / 48000)  # half silence, half a tone at -43 dB
        loud = video_join.leveled(quiet, 48000)
        rms = 20 * np.log10(np.sqrt(np.mean(loud[:, 24000:] ** 2)))
        self.assertAlmostEqual(rms, video_join.LOUDNESS_DB, delta=1)  # the silence isn't counted (but for the block it shares)
        self.assertEqual(float(np.abs(loud[:, :24000]).max()), 0.0)
        spiky = quiet.copy()
        spiky[:, 30000] = 0.9
        self.assertLessEqual(float(np.abs(video_join.leveled(spiky, 48000)).max()), 1.0)  # a bang is rounded off, not clipped
        self.assertIsNone(video_join.leveled(loud, 48000))  # already at level
        self.assertIsNone(video_join.leveled(np.zeros((2, 48000), np.float32), 48000))
        src, out = clip(self.dir / "a.mp4", 25), self.dir / "out.mp4"
        with av.open(str(src)) as f:
            before = [bytes(p) for p in f.demux(video=0) if p.size]
        video_join.level(str(src), str(out))  # the clip's tone is at -17 dB: nothing to do
        self.assertFalse(out.exists())
        video_join.level(str(src), str(out), target=-10)
        with av.open(str(out)) as f:
            self.assertEqual([bytes(p) for p in f.demux(video=0) if p.size], before)  # the picture is copied, not encoded again
        self.assertEqual(probe(out)[0], 25)
        self.assertAlmostEqual(probe(out)[1], 25 / 24, delta=0.05)

    def test_join_drops_the_repeated_frames(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25)), str(clip(self.dir / "b.mp4", 25))])
        frames, audio = probe(out)
        self.assertEqual(frames, 49)
        self.assertAlmostEqual(audio, 49 / 24, delta=0.05)

    def test_join_overlapping_shots_drops_the_overlap_and_crossfades_across_it(self):
        # H3's overlapping shots: each later shot opens by re-rendering the previous one's last 22 frames, which are dropped
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 50)), str(clip(self.dir / "b.mp4", 50))], overlap=22)
        frames, audio = probe(out)
        self.assertEqual(frames, 78)
        self.assertAlmostEqual(audio, 78 / 24, delta=0.05)

    def test_join_fades_the_sound_around_a_cut_so_it_does_not_click(self):
        import video_join
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 24)), str(clip(self.dir / "b.mp4", 24))], overlap=[0])
        sound = video_join._sound(str(out), 48000, 48, 24)
        self.assertLess(float(np.abs(sound[:, 47950:48050]).max()), 0.03)  # the tone is at 0.2
        self.assertGreater(float(np.abs(sound[:, 46000:47000]).max()), 0.15)

    def test_join_a_cut_shot_keeps_all_its_frames(self):
        # a cut shot (H3's, drawn fresh) repeats nothing: 0 frames dropped there, the overlap still dropped at the other join
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / f"{n}.mp4", 50)) for n in "abc"], overlap=[0, 22])
        frames, audio = probe(out)
        self.assertEqual(frames, 128)
        self.assertAlmostEqual(audio, 128 / 24, delta=0.05)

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

    def test_twos_holds_every_other_frame(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25))], twos=True)
        frames, audio = probe(out)
        self.assertEqual(frames, 25)
        self.assertAlmostEqual(audio, 25 / 24, delta=0.05)
        with av.open(str(out)) as f:
            gray = [float(fr.to_ndarray(format="gray").mean()) for fr in f.decode(video=0)]
        for k in range(1, 24, 2):  # drawing k is drawing k-1 held; the next drawing is new
            self.assertAlmostEqual(gray[k], gray[k - 1], delta=2, msg=f"frame {k}")
            self.assertGreater(gray[k + 1] - gray[k], 10, msg=f"frame {k + 1}")

    def test_twos_after_a_join_counts_the_joined_frames(self):
        out = self.dir / "out.mp4"
        self.join(str(out), 24, [str(clip(self.dir / "a.mp4", 25)), str(clip(self.dir / "b.mp4", 25))], twos=True)
        with av.open(str(out)) as f:
            gray = [float(fr.to_ndarray(format="gray").mean()) for fr in f.decode(video=0)]
        self.assertEqual(len(gray), 49)
        self.assertAlmostEqual(gray[25], gray[24], delta=2)  # the second shot's first new frame is held from the join's frame 24


if __name__ == "__main__":
    unittest.main()
