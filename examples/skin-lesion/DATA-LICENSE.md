# Data license

The photos in `images/` and the masks in `ground-truth/` come from the **ISIC Archive** (International Skin Imaging
Collaboration, https://www.isic-archive.com): 15 dermoscopy photos of the **ISIC 2018 challenge, task 1 (lesion
boundary segmentation), validation set**, with the challenge's ground truth masks of that set.

All of them are released under **CC0 1.0** (public domain dedication):
https://creativecommons.org/publicdomain/zero/1.0/ - every photo was checked to be CC-0 when it was downloaded
(`selection.csv`: license and attribution as the archive lists them). This applies to the data only. The VisionNodes
project file, `prepare_data.py` and the text files in this folder are part of VisionNodes and fall under its license
([LICENSE.md](../../LICENSE.md)).

As the challenge asks, its sources are cited:

> Noel Codella, Veronica Rotemberg, Philipp Tschandl, M. Emre Celebi, Stephen Dusza, David Gutman, Brian Helba,
> Aadi Kalloo, Konstantinos Liopyris, Michael Marchetti, Harald Kittler, Allan Halpern: "Skin Lesion Analysis Toward
> Melanoma Detection 2018: A Challenge Hosted by the International Skin Imaging Collaboration (ISIC)", 2018;
> https://arxiv.org/abs/1902.03368

> Tschandl, P., Rosendahl, C. & Kittler, H. The HAM10000 dataset, a large collection of multi-source dermatoscopic
> images of common pigmented skin lesions. Sci. Data 5, 180161 (2018). doi:10.1038/sdata.2018.161

## What was changed

`prepare_data.py` repeats every step (`python prepare_data.py`; about 5.6 MB are downloaded):

* Only 15 of the 100 validation lesions: CC-0 photos only, chosen for different diagnoses, sizes and difficulties
  (`selection.csv`).
* The photos were shrunk so that the longer side is 640 pixels (area interpolation) and saved again as JPEG
  (quality 92). The originals are up to 6700 x 4500 pixels.
* The masks were shrunk the same way with nearest-neighbour interpolation, so they stay 0 (skin) / 255 (lesion).
  Their names are unchanged: `<photo>_segmentation.png`.
