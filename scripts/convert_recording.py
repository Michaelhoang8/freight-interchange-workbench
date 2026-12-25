"""Convert the genuine Playwright capture without changing its content."""
from pathlib import Path
import subprocess
import imageio_ffmpeg

root = Path(__file__).resolve().parents[1]
source = root / ".runtime/media/operator-walkthrough.webm"
subprocess.run([imageio_ffmpeg.get_ffmpeg_exe(), "-y", "-i", str(source), "-c:v", "libx264",
                "-crf", "22", "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(source.with_suffix(".mp4"))],
               check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
print("Converted actual operator walkthrough to MP4.")
