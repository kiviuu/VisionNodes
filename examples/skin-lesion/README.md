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

## The pipeline

| Frame | Nodes | What happens |
| --- | --- | --- |
| 1. Load and clean | Image folder, Resize, Grayscale, Morphology (black-hat), Threshold, Morphology (dilate), Inpaint, Median blur | The photo to at most 640 px (every radius here is in pixels; your own photos may be 12 MP). Hairs are thin dark lines: a black-hat finds them, inpainting fills them in from the skin around. A median smooths the skin's texture. |
| 2. Classic: Otsu on the saturation | Color space (HSV), Split channels, Gaussian blur, Otsu threshold, Fill holes, Morphology (open) | A lesion is more saturated than skin, and saturation hardly changes with the lighting - on gray, Otsu often splits the skin into a lit and a shaded half instead. |
| 3. Active contours | Active contour, Level set | The **snake** starts from the Otsu mask's largest object and settles on its edge as one smooth, closed curve. The **level set** (Chan-Vese) starts from an ellipse in the middle of the saturation - no threshold at all. |
| 4. Score | Ground truth, 3 x Connected components, 3 x Evaluate segmentation, Output | Each result against the true mask: Dice, area difference, Hausdorff distance... **Evaluate #1 = Otsu, #2 = snake, #3 = level set.** |

## Things to try

* **Preview #** on the Image folder node: browse the photos. 8 (ISIC_0022221) is the one above; 11 (ISIC_0023936),
  a small lesion, defeats all three.
* Select an **Evaluate segmentation** node and look at its numbers - or the **Comparison** output (green = found and
  true, red = found but wrong, blue = missed).
* On the **Active contour** node: the **Force field** output shows what pulls the curve. Raise **Alpha** (0.001) to
  0.01 and watch it shrink: the lesions' soft edges pull too weakly against the elasticity.
* On the **Level set** node: **Pick** on, draw a box around the lesion - the level set starts from your box.
* **Batch > Run on image folder...** (Ctrl+B): `results/` gets the snake's outline per photo and `measurements.csv`
  every score of every photo - open it in a spreadsheet and compare the methods.
* **Batch > Parameter sweep...**: e.g. the snake's Alpha against its Sigma, ranked by Evaluate #2's Dice.
* **File > Export to Python...** (Ctrl+Shift+E): the same pipeline as a standalone script; the snake and the level
  set compute the same pixels there.

## How good is it?

All 15 photos, against the ground truth:

| | Dice, mean | Dice, median | Hausdorff 95 %, median |
| --- | ---: | ---: | ---: |
| Otsu on the saturation | 0.70 | 0.81 | 164 px |
| Snake (from Otsu) | 0.67 | 0.87 | 49 px |
| Level set (Chan-Vese from the middle) | 0.67 | 0.84 | 91 px |

* **Dice** (overlap) hardly separates them - on the mean, the threshold even wins. Where it works, it is about as
  good as the contours.
* **The Hausdorff distance does separate them.** Otsu also marks stray specks of saturated skin far from the lesion;
  they barely change the Dice, but the outline's worst points lie hundreds of pixels off. The snake keeps one object
  and one smooth curve: its median 95th-percentile distance is a third of Otsu's. ISIC_0036174: Dice 0.96 for both,
  Hausdorff 95 % 197 px for Otsu, 8 px for the snake.
* **Chan-Vese started FROM the Otsu mask would add nothing**: Otsu already minimizes the same two-class variance
  that Chan-Vese does (without the length term). That is why the level set here starts from the middle instead - a
  second, independent method.
* **Each fails on 3 of the 15 photos** (Dice below 0.3), mostly the same ones: a red, saturated patch next to the
  lesion (3, ISIC_0020999); a tiny lesion, where Otsu's threshold drifts towards the skin because one class is so
  small (11, ISIC_0023936); a large lesion with pale, unsaturated parts, of which only the dark spots are found
  (9, ISIC_0023508). The level set from the middle fails on a small lesion the threshold finds well (1, ISIC_0012255).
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
