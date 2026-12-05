# Data license

The pictures and boxes this example uses come from **D-Fire**, an image data set for fire and smoke detection by
GAIA (Solutions on Demand):
https://github.com/gaia-solutions-on-demand/DFireDataset

They are **not part of this repository**: `prepare_data.py` takes them from D-Fire (download: `D-Fire.zip`, about
3 GB, linked from the page above) and writes them into `data/`, which git ignores.

D-Fire is released under **CC0 1.0** (public domain dedication): https://creativecommons.org/publicdomain/zero/1.0/
This applies to the data only. The VisionNodes project file, `prepare_data.py` and the text files in this folder are
part of VisionNodes and fall under its license ([LICENSE.md](../../LICENSE.md)).

**Left out:** D-Fire's files named `PublicDataset*` come from other collections (HPWREN, the FESB Wildfire Observers
project, FireNet); D-Fire says that they remain under the terms of their original providers. `prepare_data.py` never
selects them.

As the authors ask, the data set's paper is cited:

> P. V. A. B. de Venâncio, A. C. Lisboa, A. V. Barbosa: *An automatic fire detection system based on deep
> convolutional neural networks for low-power, resource-constrained devices.* Neural Computing and Applications, 2022.
> https://doi.org/10.1007/s00521-022-07467-z

## What prepare_data.py does with it

* It chooses **1200** pictures of D-Fire's `train` split and **200** of its `test` split (both can be changed with
  `--train` and `--test`): a quarter each with fire only, smoke only, fire and smoke, and neither. The choice is
  random but reproducible: the same `--seed` (default 1) gives the same files. `data/selection.csv` lists every
  picture with its D-Fire file and the number of boxes.
* The pictures are copied byte for byte (JPEG, mostly 1280 x 720).
* The boxes (D-Fire: YOLO text files, class 0 = smoke, 1 = fire) are drawn as **16-bit label maps** - one PNG per
  picture and class (`_fire`, `_smoke`) plus one with both (`_all`). Box n gets the value n; the largest box is drawn
  first, so a small box inside a large one stays whole. The Ground truth nodes read them with **Objects: Values**.

Written back by the Dataset node, the boxes are D-Fire's own: on the 1200 training pictures every box overlaps its
original with an IoU of at least 0.95 (98.9 % of them 0.99 or more) - the small differences come from whole pixels
and from boxes that partly cover each other.
