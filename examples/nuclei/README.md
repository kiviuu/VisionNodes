# Example: counting cell nuclei

A classic microscopy task: find and count every cell nucleus in fluorescence images, split the ones that touch,
measure them and turn the result into a training data set.

The data: 20 images of U2OS cell nuclei (Hoechst stain) from the public image set BBBC039, with hand-made ground
truth masks. The images are **16-bit** (values up to about 4000 of 65535), so they look almost black in an ordinary
viewer; VisionNodes stretches them to 8 bits when it loads them. License and source: [DATA-LICENSE.md](DATA-LICENSE.md).

<p align="center">
  <img src="nuclei-docs-images/single-output.png" width="48%" alt="A fluorescence image with every found nucleus outlined in its own colour" />
  <img src="nuclei-docs-images/single-output-numbers.png" width="48%" alt="The same nuclei, numbered like the rows of the Object features table" />
  <br />
  <em>The result on the first image: 143 nuclei, each in its own colour; with <b>Numbers</b> on in Label overlay, the row numbers of the table.</em>
</p>

## Open it

**File > Open project...** and choose `nuclei.vnproj` in this folder. The paths in the project are relative, so the
folder can be moved or copied anywhere.

## The pipeline

| Frame | Nodes | What happens |
| --- | --- | --- |
| 1. Load | Image folder, Grayscale, Gaussian blur | Every image of `images/`; **16-bit images: Stretch** maps the 0.5 - 99.5 percentile to 0 - 255, then a light blur (sigma 1) removes the pixel noise. |
| 2. Nuclei mask | Otsu threshold, Morphology (open), Fill holes, Remove small objects | Otsu separates the bright nuclei from the dark background; the clean-up removes specks and closes holes. |
| 3. Split touching nuclei | Distance transform, Threshold, Connected components, Watershed | Pixels at least 6 px from the background are the "sure" centres - one seed per nucleus. Watershed grows the seeds back to the full mask, so nuclei that touch become separate objects. |
| 4. Results | Label overlay, Output, Object features, Dataset | The nuclei drawn over the image, a table with one row per nucleus, and a YOLO data set with the outline of every nucleus. |

![The pipeline in four frames: Load, Nuclei mask, Split touching nuclei, Results](nuclei-docs-images/graph.png)

*The project in the editor: every node shows its result, numbers (Otsu's threshold, the largest distance, the count)
and its time.*

## Things to try

* **Preview #** on the Image folder node: browse the images. Image 2 is the hard one - large clumps of nuclei that
  the seeds cannot split.
* **Threshold** (frame 3): the seed distance. Lower splits less (touching nuclei stay one object), higher loses the
  small nuclei. Watch the count on Object features.
* **16-bit images** on the Image folder node: switch to **Divide** to see why 16-bit images need stretching.
* **Batch > Run on image folder...** (Ctrl+B): writes `results/` (the overlays, `measurements.csv` with the count per
  image, `objects.csv` with every nucleus) and `dataset/` (YOLO polygons, split into train / val).
* **Review annotations...** on the Dataset node: correct what the pipeline got wrong before the batch run writes
  the data set.
* **File > Export to Python...** (Ctrl+Shift+E): the same pipeline as a standalone script.

<p align="center">
  <img src="nuclei-docs-images/review-annotations.png" alt="The review window: boxes around the nuclei of image 5, one box enlarged by hand" />
  <br />
  <em>Review annotations: a box corrected by hand (top left, marked with *) before the data set is written.</em>
</p>

## How good is it?

Compared with the ground truth in `ground-truth/` (a nucleus counts as found when the found object and the true one
overlap with an IoU of at least 0.5), on all 20 images:

| Nuclei in the ground truth | Found correctly | Found, but wrong | Missed | Precision | Recall | F1 |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2264 | 1667 | 171 | 597 | 0.91 | 0.74 | 0.81 |

The parameters were tuned on these same images (a handful of combinations, the best F1 kept), so this is not an
independent test. Most of the misses are nuclei in dense clumps that get one seed for several nuclei - the limit of
a seeds-from-distance watershed. What is found is mostly right; a trained model (e.g. from the data set this
project writes) can do better on the clumps.

## Files

| Path | Content |
| --- | --- |
| `nuclei.vnproj` | The project |
| `images/` | 20 images, 16-bit grayscale PNG, 696 x 520 |
| `ground-truth/` | The true nuclei of each image (format described in [DATA-LICENSE.md](DATA-LICENSE.md)) |
| `results/`, `dataset/` | Written by a batch run (ignored by git) |
