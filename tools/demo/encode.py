"""Turns what the demo project has recorded into the pictures in docs/assets. Run by record.sh; needs Pillow."""
import json
import pathlib
import sys

from PIL import Image

STILLS = ("recording", "edited", "herdr", "settings", "zen")
CLIPS = {"clip": "demo", "herdr-clip": "demo-herdr", "zen-clip": "demo-zen"}


def still(source: pathlib.Path, target: pathlib.Path) -> None:
    with Image.open(source) as image:
        image.save(target, "PNG", optimize=True)
    print(f"{target.name}: {image.width}x{image.height}, {target.stat().st_size // 1024} KB")


def clip(source: pathlib.Path, target: pathlib.Path) -> None:
    """A looping WebP: GitHub shows one in a README, where it plays no video. Each frame stays as long as it did."""
    reel = json.loads((source / "frames.json").read_text())
    images, durations = [], []
    ends = [frame["t"] for frame in reel["frames"][1:]] + [reel["end"]]
    for frame, end in zip(reel["frames"], ends):
        with Image.open(source / frame["file"]) as image:
            image = image.convert("RGB")
        length = max(1, round((end - frame["t"]) * 1000))
        if images and images[-1].tobytes() == image.tobytes():
            durations[-1] += length
        else:
            images.append(image)
            durations.append(length)

    # For whoever has asked for no motion: how it ends.
    images[-1].save(target.with_name(f"{target.stem}-still.webp"), "WEBP", quality=85, method=6)
    images[0].save(target, "WEBP", save_all=True, append_images=images[1:], duration=durations, loop=0,
                   quality=82, method=4, minimize_size=True)
    print(f"{target.name}: {images[0].width}x{images[0].height}, {len(images)} frames, {sum(durations) / 1000:.1f} s, "
          f"{target.stat().st_size // 1024} KB")


def main(recorded: pathlib.Path, assets: pathlib.Path) -> None:
    for name in STILLS:
        still(recorded / f"{name}.png", assets / f"{name}.png")
    for source, name in CLIPS.items():
        clip(recorded / source, assets / f"{name}.webp")


main(pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]))
