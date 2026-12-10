# Select labels

Turns a label map back into a binary mask: every object, chosen label numbers, the largest object or the one in the middle.

## How it works
- **All**: label > 0 becomes 255. Background (0) and watershed borders (-1) stay 0, so touching objects separated by Watershed stay apart in the mask.
- **Range**: labels from **From** to **To** (both included) become 255 - one object when From = To.
- **Largest**: only the object with the most pixels. On a tie, the lower label number.
- **Nearest to centre**: only the object nearest to the middle of the image - the one covering the middle, otherwise the one whose closest pixel is nearest. On a tie, the larger one.

An image without any object gives an empty mask.

## When the picture shows one thing
A skin lesion, a cell in a crop, a part under the camera: everything else a threshold finds is a false find - specks, shadows, stains, a darker corner of the picture. Connected components -> Select labels (Nearest to centre) keeps just the thing.

- **Nearest to centre** is usually the safer choice: the thing is in the middle because whoever took the photo put it there. **Largest** fails when the thing is small and a shadow at the edge is bigger.
- Remove specks first (Remove small objects, or an Open in Morphology): a speck right in the middle would win.
- Why not simply drop everything touching the border of the image? Because the thing itself may touch it, or a stain at the border may grow into it - then both disappear together.
- It picks one of the objects that were found; it cannot cut a thing loose from a stain it has merged with. Separate them first (an Open with a larger radius, Watershed) or refine the outline with Active contour.
- In Evaluate segmentation one stray speck counts as a whole wrong object: Precision and F1 jump up once only the one object is left.

## Tips
- After Watershed: Select labels (All) gives a mask of the separated objects, ready for Measure objects, Contours or morphology.
- Look up an object's number in the preview (the value under the cursor) or with Label overlay (Numbers on), then cut it out with Range.

## OpenCV
- [compare, inRange](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- Largest and Nearest to centre: one pass over the label map (OpenCV's connectedComponentsWithStats needs a mask, and a label map may hold touching objects).
