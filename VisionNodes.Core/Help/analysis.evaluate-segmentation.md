# Evaluate segmentation

Measures how good the pipeline's objects are: it compares them with the true ones (usually from a **Ground truth** node) object by object. The numbers are ordinary outputs - a batch run writes them for every image into measurements.csv, and a parameter sweep compares them between settings.

## How it works
- A found object counts as **correct** when it overlaps a true object with an **IoU** (intersection over union = shared pixels / pixels of both together) of at least **IoU threshold**. Each object is matched at most once, the best overlaps first.
- **Wrong**: found objects without a match (false positives). **Missed**: true objects nothing matched (false negatives).
- **Precision** = correct / found - how much of what was found is right. **Recall** = correct / true - how much of the truth was found.
- **F1** = 2 correct / (2 correct + wrong + missed): one number that is high only when both are - the usual "how good" of a segmentation.
- **Mean IoU**: how exact the outlines of the correct objects are (1 = pixel-perfect).
- **Pixel IoU**: the foreground alone, without objects: shared foreground / all foreground. It does not notice two touching objects merged into one - F1 does.
- **Comparison**: green = correct, red = wrong, blue = missed (where nothing was found).

## Parameters
- **IoU threshold**: 0.5 is the usual value (above 0.5 a match is always unique). Higher demands more exact outlines.

## Inputs
- **Found**: the pipeline's objects - a label map (Connected components, Watershed...).
- **Truth**: the true objects (Ground truth > Objects). Both must have the same size.

## Tips
- Nothing to find and nothing found counts as perfect (1); otherwise an empty side gives 0.
- Several images: the batch run's measurements.csv has the numbers per image. Their mean is what a parameter sweep shows.
- Example: Ground truth and the result of Watershed in the nuclei example project.
