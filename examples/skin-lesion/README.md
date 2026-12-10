# Example: outlining a skin lesion

The first step of every skin cancer analysis: find the border of the lesion in a dermoscopy photo. This project does
it three ways side by side - a classic threshold, a snake and a level set - and scores each against hand-drawn ground
truth, so you can see what active contours add, and where.

The data: 15 dermoscopy photos (nevi, melanomas, a seborrheic keratosis...) of the ISIC 2018 challenge with the
challenge's lesion masks, public domain (CC0), shrunk to 640 pixels. License and source: [DATA-LICENSE.md](DATA-LICENSE.md).

<p align="center">
  <img src="skin-lesion-docs-images/single-output.png" width="60%" alt="A brown lesion on pink skin: a ragged red outline from the threshold and a smooth green outline from the snake" />
  <br />
  <em>ISIC_0022221: Otsu's outline (red) is the snake's start; the snake (green) smooths it into one closed curve.</em>
</p>

## Open it

**File > Open project...** and choose `skin-lesion.vnproj` in this folder. The paths in the project are relative, so
the folder can be moved or copied anywhere. The same pipeline is a built-in template too: **Templates > Insert >
Skin lesion outline (active contours)** - for your own photos.

![The skin lesion project in the editor: five frames, the Output's outlines in the preview](skin-lesion-docs-images/full-window.png)

## The pipeline

![The pipeline in five frames: Load and clean, Otsu on the saturation, Snake, Level set, Score](skin-lesion-docs-images/graph.png)

| Frame | Nodes | What happens |
| --- | --- | --- |
| 1. Load and clean | Image folder, Resize, Grayscale, Morphology (black-hat), Threshold, Morphology (dilate), Inpaint, Median blur | The photo to at most 640 px (every radius here is in pixels; your own photos may be 12 MP). Hairs are thin dark lines: a black-hat finds them, inpainting fills them in from the skin around. A median smooths the skin's texture. |
| 2. Classic: Otsu on the saturation | Color space (HSV), Split channels, Gaussian blur, Otsu threshold, Fill holes, Morphology (open), Connected components, Select labels | A lesion is more saturated than skin, and saturation hardly changes with the lighting - on gray, Otsu often splits the skin into a lit and a shaded half instead. Of everything the threshold finds, only the object **nearest to the middle** is kept: the photo shows one lesion, and the rest are specks and saturated patches of skin, often at the photo's edges. |
| 3. Snake | Active contour | Starts from that object and settles on its edge as one smooth, closed curve. |
| 4. Level set (Chan-Vese) | Level set, Connected components, Select labels | Starts from an ellipse in the middle of the saturation - no threshold at all. It splits the photo into two classes, so it keeps the stains too: again only the object nearest to the middle. |
| 5. Score | Ground truth, 3 x Connected components, 3 x Evaluate segmentation, Output | Each result against the true mask: Dice, area difference, Hausdorff distance... **Evaluate #1 = Otsu, #2 = snake, #3 = level set.** |

## Things to try

* **Preview #** on the Image folder node: browse the photos. 8 (ISIC_0022221) is the one above.
* Select an **Evaluate segmentation** node and look at its numbers - or the **Comparison** output (green = found and
  true, red = found but wrong, blue = missed).
* On Otsu's **Select labels**, switch **Selection** to **All**: everything the threshold found comes back, and in
  Evaluate #1 **Wrong** jumps and **Precision** and **F1** drop - each speck counts as a whole wrong object. On photo
  11 (ISIC_0023936, a small lesion) try **Largest** as well: a saturated area at the edge is bigger than the lesion
  and wins; **Nearest to centre** finds the lesion.
* On the **Active contour** node: the **Force field** output shows what pulls the curve. Raise **Alpha** (0.001) to
  0.01 and watch it shrink: the lesions' soft edges pull too weakly against the elasticity.
* On the **Level set** node: **Pick** on, draw a box around the lesion - the level set starts from your box.
* **Batch > Run on image folder...** (Ctrl+B): `results/` gets the snake's outline per photo and `measurements.csv`
  every score of every photo - open it in a spreadsheet and compare the methods.
* **Batch > Parameter sweep...**: e.g. the snake's Alpha against its Sigma, ranked by Evaluate #2's Dice.
* **File > Export to Python...** (Ctrl+Shift+E): the same pipeline as a standalone script; the snake and the level
  set compute the same pixels there.

## How good is it?

<p align="center">
  <img src="skin-lesion-docs-images/preview.png" alt="The Score frame with three Evaluate segmentation nodes - snake, level set, Otsu from the top - each with one object found; in the preview the Otsu object in red and the snake in green" />
  <br />
  <em>The Score frame on ISIC_0022221: one object per method, each against the same ground truth. In the preview the
  Output - Otsu's object (red) and the snake (green).</em>
</p>

All 15 photos, against the ground truth:

| | Dice, mean | Dice, median | Hausdorff 95 %, median |
| --- | ---: | ---: | ---: |
| Otsu on the saturation, every object kept | 0.70 | 0.81 | 164 px |
| **Otsu on the saturation** (the object nearest to the middle) | 0.76 | 0.92 | 48 px |
| **Snake** (from that object) | 0.73 | 0.87 | 33 px |
| **Level set** (Chan-Vese from the middle, the object nearest to it) | 0.66 | 0.83 | 70 px |

* **Keeping one object is the biggest single step.** Without it Otsu also marks specks and patches of saturated skin
  (redness, a darker corner), often at the edges of the photo. They barely change the Dice, but the outline's
  worst points lie hundreds of pixels off - the Hausdorff distance shows it, 164 px instead of 48 - and each speck is
  a wrong object for F1 and Precision. The small lesion of ISIC_0023936 goes from Dice 0.12 to 0.96.
* **Why the middle, not the largest, and not "drop what touches the border"?** The largest object is sometimes a
  saturated area at the edge (ISIC_0023936 again). And 3 of the 15 lesions touch the border themselves, 2 more merge
  with a stain there - dropping border objects would delete them.
* **The snake adds less once the threshold keeps one object** - keeping one object was most of what it did. What is
  left: one smooth curve, with the smallest Hausdorff distance (33 px against 48), but a slightly lower Dice, as it
  cuts across the lesion's ragged parts. On ISIC_0036306 it slips inwards (Dice 0.63 against Otsu's 0.80).
* **Chan-Vese started FROM the Otsu mask would add nothing**: Otsu already minimizes the same two-class variance
  that Chan-Vese does (without the length term). That is why the level set here starts from the middle instead - a
  second, independent method.
* **Where they fail** (Dice below 0.3): a red, saturated patch the threshold merges with the lesion into one object
  (3, ISIC_0020999 - picking an object cannot cut it loose); a large lesion with pale, unsaturated parts, of which
  only the dark spots are found (9, ISIC_0023508). Otsu and the snake fail on these two; the level set also on two
  small lesions (1, ISIC_0012255 and 11, ISIC_0023936), where its two classes do not separate the lesion from the skin.
  Classic methods reach their limit there; a trained model does better.

The parameters were tuned on these same photos (a few variants, the best kept), so this is not an independent test.

## Files

| Path | Content |
| --- | --- |
| `skin-lesion.vnproj` | The project |
| `images/` | 15 dermoscopy photos, JPEG, 640 px on the longer side |
| `ground-truth/` | The lesion mask of each photo (`<photo>_segmentation.png`, 0 = skin, 255 = lesion) |
| `selection.csv` | The chosen photos: ISIC id, license, attribution, diagnosis |
| `prepare_data.py` | How the data was made from the ISIC Archive (repeats it; not needed to use the example) |
| `results/` | Written by a batch run (ignored by git) |
