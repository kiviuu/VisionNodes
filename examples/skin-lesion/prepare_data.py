"""Rebuilds images/ and ground-truth/ of the skin lesion example from the ISIC Archive.

The data is already in the repository: this script only documents (and repeats) how it was made.

    python prepare_data.py                      # downloads about 5.6 MB
    python prepare_data.py --downloads DIR      # reuses files already in DIR (gt.zip, ISIC_*.jpg), downloads the rest

What it does:
  1. Downloads the ISIC 2018 challenge, task 1, VALIDATION ground truth (100 lesion masks, 0.76 MB).
  2. Downloads 15 of the matching photos one by one through the ISIC Archive API - all CC-0.
  3. Shrinks both so that the longer side is 640 pixels (photos: area interpolation, JPEG quality 92;
     masks: nearest neighbour, so they stay 0 / 255) and writes selection.csv (id, license, attribution, diagnosis).

Needs Python 3 with numpy and opencv-python.
"""
import argparse
import csv
import io
import json
import os
import sys
import urllib.parse
import urllib.request
import zipfile

import cv2
import numpy as np

GROUND_TRUTH = "https://isic-archive.s3.amazonaws.com/challenges/2018/ISIC2018_Task1_Validation_GroundTruth.zip"
API = "https://api.isic-archive.com/api/v2/images/{}/"
# Picked from the 100 validation lesions: only CC-0 photos, different diagnoses, sizes and difficulties.
IDS = ["ISIC_0012255", "ISIC_0012623", "ISIC_0020999", "ISIC_0021158", "ISIC_0021449", "ISIC_0021816", "ISIC_0022029",
       "ISIC_0022221", "ISIC_0023508", "ISIC_0023831", "ISIC_0023936", "ISIC_0036098", "ISIC_0036174", "ISIC_0036240",
       "ISIC_0036306"]
LONGER_SIDE = 640
ALLOWED_HOSTS = {"isic-archive.s3.amazonaws.com", "isic-archive.s3.us-east-1.amazonaws.com"}


def fetch(url, cache):
    """The bytes of `url` - from the cache file when it exists."""
    if cache and os.path.exists(cache):
        with open(cache, "rb") as file:
            return file.read()
    with urllib.request.urlopen(url, timeout=120) as response:
        data = response.read()
    if cache:
        with open(cache, "wb") as file:
            file.write(data)
    return data


def shrink(image, interpolation):
    scale = LONGER_SIDE / max(image.shape[:2])
    if scale >= 1:
        return image
    size = (round(image.shape[1] * scale), round(image.shape[0] * scale))
    return cv2.resize(image, size, interpolation=interpolation)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--downloads", help="a folder for the downloaded files (reused when they are there already)")
    args = parser.parse_args()
    here = os.path.dirname(os.path.abspath(__file__))
    downloads = args.downloads
    if downloads:
        os.makedirs(downloads, exist_ok=True)
    os.makedirs(os.path.join(here, "images"), exist_ok=True)
    os.makedirs(os.path.join(here, "ground-truth"), exist_ok=True)

    archive = zipfile.ZipFile(io.BytesIO(fetch(GROUND_TRUTH, downloads and os.path.join(downloads, "gt.zip"))))
    masks = {os.path.basename(name): name for name in archive.namelist() if name.endswith("_segmentation.png")}

    rows = []
    for isic_id in IDS:
        info = json.loads(fetch(API.format(isic_id), downloads and os.path.join(downloads, isic_id + ".json")))
        if info["copyright_license"] != "CC-0":
            sys.exit(f"{isic_id} is not CC-0 any more ({info['copyright_license']}): pick another one.")
        url = info["files"]["full"]["url"]
        if urllib.parse.urlparse(url).hostname not in ALLOWED_HOSTS:
            sys.exit(f"Unexpected download address for {isic_id}: {url}")
        photo = cv2.imdecode(np.frombuffer(fetch(url, downloads and os.path.join(downloads, isic_id + ".jpg")), np.uint8),
                             cv2.IMREAD_COLOR)
        mask = cv2.imdecode(np.frombuffer(archive.read(masks[isic_id + "_segmentation.png"]), np.uint8), cv2.IMREAD_GRAYSCALE)
        if photo is None or mask is None or photo.shape[:2] != mask.shape[:2]:
            sys.exit(f"{isic_id}: the photo or its mask could not be read, or they differ in size.")
        photo = shrink(photo, cv2.INTER_AREA)
        mask = cv2.resize(mask, (photo.shape[1], photo.shape[0]), interpolation=cv2.INTER_NEAREST)
        cv2.imwrite(os.path.join(here, "images", isic_id + ".jpg"), photo, [cv2.IMWRITE_JPEG_QUALITY, 92])
        cv2.imwrite(os.path.join(here, "ground-truth", isic_id + "_segmentation.png"), np.where(mask > 127, 255, 0).astype(np.uint8))
        clinical = info.get("metadata", {}).get("clinical", {})
        diagnosis = clinical.get("diagnosis_3") or clinical.get("diagnosis_2") or clinical.get("diagnosis_1") or ""
        rows.append([isic_id, info["copyright_license"], info.get("attribution", ""), diagnosis])
        print(isic_id, photo.shape[1], "x", photo.shape[0])

    with open(os.path.join(here, "selection.csv"), "w", newline="", encoding="utf-8") as file:
        writer = csv.writer(file)
        writer.writerow(["id", "license", "attribution", "diagnosis"])
        writer.writerows(rows)


if __name__ == "__main__":
    main()
