"""
Prepares the data of the fire example from the D-Fire data set (CC0):
https://github.com/gaia-solutions-on-demand/DFireDataset

    pip install numpy opencv-python
    python prepare_data.py path/to/D-Fire.zip            (or the unpacked folder with train/ and test/)

Writes next to this script:

    data/train/images/WEB01234.jpg        pictures for the training data set (from D-Fire's train split)
    data/train/truth/WEB01234_fire.png    the hand-made fire boxes as a 16-bit label map (box n = value n)
    data/train/truth/WEB01234_smoke.png   the smoke boxes
    data/train/truth/WEB01234_all.png     both (for scoring a detector that finds both)
    data/test/...                         the same for unseen pictures (from D-Fire's test split)
    data/selection.csv                    which D-Fire file each picture is

The pictures are a balanced, reproducible choice (same --seed = same files): a quarter each with fire only, smoke
only, fire and smoke, neither. Files named PublicDataset* are left out: D-Fire took them from other collections
whose own terms apply (see DATA-LICENSE.md). The JPEG files are copied byte for byte.
"""
import argparse
import csv
import random
import sys
import zipfile
from pathlib import Path

import cv2
import numpy as np

SMOKE, FIRE = 0, 1  # D-Fire's class numbers
CATEGORIES = ("fire", "smoke", "both", "none")


class Source:
    """D-Fire as a zip file or an unpacked folder: split/images/*.jpg and split/labels/*.txt."""

    def __init__(self, path):
        self.zip = zipfile.ZipFile(path) if Path(path).is_file() else None
        self.root = Path(path)
        if self.zip:
            names = self.zip.namelist()
            # The zip may hold the splits at its top or inside one folder.
            prefix = next((n[: -len("train/labels/")] for n in names if n.endswith("train/labels/")), "")
            self.prefix = prefix
            self.files = set(names)
        else:
            self.prefix = ""

    def labels(self, split):
        if self.zip:
            start = f"{self.prefix}{split}/labels/"
            return sorted(n[len(start):-4] for n in self.files if n.startswith(start) and n.endswith(".txt"))
        return sorted(p.stem for p in (self.root / split / "labels").glob("*.txt"))

    def read(self, split, kind, stem, extension):
        if self.zip:
            return self.zip.read(f"{self.prefix}{split}/{kind}/{stem}{extension}")
        return (self.root / split / kind / f"{stem}{extension}").read_bytes()


def boxes_of(text):
    """YOLO lines 'class x_center y_center width height' (0..1) -> [(class, xc, yc, w, h)]."""
    boxes = []
    for line in text.splitlines():
        parts = line.split()
        if len(parts) == 5:
            boxes.append((int(parts[0]), *map(float, parts[1:])))
    return boxes


def category(boxes):
    classes = {c for c, *_ in boxes}
    if classes == {FIRE}:
        return "fire"
    if classes == {SMOKE}:
        return "smoke"
    if classes == {FIRE, SMOKE}:
        return "both"
    return "none" if not classes else None


def label_map(boxes, width, height):
    """
    The boxes as a 16-bit label map, box n (1, 2...) = value n. The largest box is drawn first, so a small box
    inside a large one stays whole; Ground truth reads it with Objects = Values (a box cut in two by a smaller one
    is still one object).
    """
    labels = np.zeros((height, width), np.uint16)
    pixel_boxes = []
    for _, xc, yc, w, h in boxes:
        x0 = min(max(int(round((xc - w / 2) * width)), 0), width)
        y0 = min(max(int(round((yc - h / 2) * height)), 0), height)
        x1 = min(max(int(round((xc + w / 2) * width)), 0), width)
        y1 = min(max(int(round((yc + h / 2) * height)), 0), height)
        if x1 > x0 and y1 > y0:
            pixel_boxes.append((x0, y0, x1, y1))
    pixel_boxes.sort(key=lambda b: -(b[2] - b[0]) * (b[3] - b[1]))
    for value, (x0, y0, x1, y1) in enumerate(pixel_boxes, start=1):
        labels[y0:y1, x0:x1] = value
    return labels


def write_png(path, image):
    ok, encoded = cv2.imencode(".png", image)
    if not ok:
        raise RuntimeError(f"cannot encode {path}")
    path.write_bytes(encoded.tobytes())  # not cv2.imwrite: that cannot write non-ASCII paths on Windows


def prepare(source, split, count, seed, out, rows):
    by_category = {c: [] for c in CATEGORIES}
    for stem in source.labels(split):
        if stem.startswith("PublicDataset"):
            continue
        c = category(boxes_of(source.read(split, "labels", stem, ".txt").decode("utf-8")))
        if c:
            by_category[c].append(stem)
    random.seed(f"{seed}-{split}")
    chosen = []
    for c in CATEGORIES:
        n = count // 4 + (1 if CATEGORIES.index(c) < count % 4 else 0)
        if len(by_category[c]) < n:
            sys.exit(f"{split}: only {len(by_category[c])} pictures with '{c}', {n} wanted")
        chosen += [(stem, c) for stem in random.sample(by_category[c], n)]

    images, truth = out / split / "images", out / split / "truth"
    images.mkdir(parents=True, exist_ok=True)
    truth.mkdir(parents=True, exist_ok=True)
    for i, (stem, c) in enumerate(sorted(chosen), start=1):
        jpeg = source.read(split, "images", stem, ".jpg")
        picture = cv2.imdecode(np.frombuffer(jpeg, np.uint8), cv2.IMREAD_COLOR)
        if picture is None:
            sys.exit(f"{split}/{stem}.jpg cannot be read")
        height, width = picture.shape[:2]
        boxes = boxes_of(source.read(split, "labels", stem, ".txt").decode("utf-8"))
        (images / f"{stem}.jpg").write_bytes(jpeg)
        write_png(truth / f"{stem}_fire.png", label_map([b for b in boxes if b[0] == FIRE], width, height))
        write_png(truth / f"{stem}_smoke.png", label_map([b for b in boxes if b[0] == SMOKE], width, height))
        write_png(truth / f"{stem}_all.png", label_map(boxes, width, height))
        rows.append({"split": split, "file": f"{stem}.jpg", "category": c,
                     "fire_boxes": sum(b[0] == FIRE for b in boxes), "smoke_boxes": sum(b[0] == SMOKE for b in boxes),
                     "d_fire_file": f"{split}/images/{stem}.jpg"})
        if i % 100 == 0 or i == len(chosen):
            print(f"{split}: {i} / {len(chosen)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("dfire", help="D-Fire.zip or the unpacked folder (with train/ and test/)")
    parser.add_argument("--train", type=int, default=1200, help="pictures for training (default 1200)")
    parser.add_argument("--test", type=int, default=200, help="unseen pictures for scoring (default 200)")
    parser.add_argument("--seed", type=int, default=1, help="another seed = another choice of pictures")
    parser.add_argument("--out", default=str(Path(__file__).resolve().parent / "data"), help="default: data/ next to this script")
    args = parser.parse_args()

    out = Path(args.out)
    if out.exists() and any(out.iterdir()):
        sys.exit(f"{out} is not empty: delete it first (it is written fresh, so that no old pictures stay).")
    source = Source(args.dfire)
    rows = []
    prepare(source, "train", args.train, args.seed, out, rows)
    prepare(source, "test", args.test, args.seed, out, rows)
    with open(out / "selection.csv", "w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    print(f"Done: {out}")


if __name__ == "__main__":
    main()
