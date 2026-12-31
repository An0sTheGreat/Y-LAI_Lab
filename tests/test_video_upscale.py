"""engine/video_upscale.py: run with a Python that has PyAV and Pillow (the video engine's); skipped elsewhere. Real-ESRGAN is faked."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from test_video_join import av, clip, probe  # noqa: E402

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))


def fake_esrgan(args, **_):
    """realesrgan-ncnn-vulkan -i <in> -o <out> ... -s 2: each PNG at twice its size."""
    from PIL import Image
    src, dst = Path(args[args.index("-i") + 1]), Path(args[args.index("-o") + 1])
    for p in src.glob("*.png"):
        with Image.open(p) as img:
            img.resize((img.width * 2, img.height * 2)).save(dst / p.name)
    return type("Done", (), {"returncode": 0, "stderr": "", "stdout": ""})()


@unittest.skipIf(av is None, "needs PyAV")
class VideoUpscaleTests(unittest.TestCase):
    def test_upscale_keeps_every_frame_and_the_sound_at_the_new_size(self):
        import video_upscale
        d = Path(tempfile.mkdtemp())
        src, out = clip(d / "in.mp4", 12), d / "out.mp4"
        video_upscale.upscale("esrgan.exe", str(src), str(out), short=128, run=fake_esrgan)
        frames, seconds = probe(out)
        self.assertEqual(frames, 12)
        self.assertAlmostEqual(seconds, 0.5, delta=0.05)
        with av.open(str(out)) as f:
            self.assertEqual((f.streams.video[0].width, f.streams.video[0].height), (128, 128))

    def test_the_model_scale_is_the_smallest_that_reaches_the_size(self):
        import video_upscale
        self.assertEqual([video_upscale.model_scale(576, h) for h in (1080, 1440, 2160)], [2, 3, 4])
        self.assertEqual(video_upscale.model_scale(1080, 2160), 2)
        self.assertEqual(video_upscale.model_scale(360, 2160), 4)  # more than 4x: the 4x model, then resized

    def test_target_size_keeps_the_aspect_on_the_short_side(self):
        import video_upscale
        self.assertEqual(video_upscale.target_size(1088, 576, 1080), (2040, 1080))
        self.assertEqual(video_upscale.target_size(576, 1024, 1080), (1080, 1920))

    def test_a_failed_upscaler_says_why(self):
        import video_upscale
        d = Path(tempfile.mkdtemp())
        src = clip(d / "in.mp4", 3)
        fail = lambda args, **_: type("Done", (), {"returncode": 1, "stderr": "vkCreateInstance failed", "stdout": ""})()
        with self.assertRaisesRegex(RuntimeError, "vkCreateInstance"):
            video_upscale.upscale("esrgan.exe", str(src), str(d / "out.mp4"), run=fail)
