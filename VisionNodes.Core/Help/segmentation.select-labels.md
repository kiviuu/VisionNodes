# Select labels

Turns a label map back into a binary mask: every object, or only the chosen label numbers.

## How it works
- **All**: label > 0 becomes 255. Background (0) and watershed borders (-1) stay 0, so touching objects separated by Watershed stay apart in the mask.
- **Range**: labels from **From** to **To** (both included) become 255 - one object when From = To.

## Tips
- After Watershed: Select labels (All) gives a mask of the separated objects, ready for Measure objects, Contours or morphology.
- Look up an object's number in the preview (the value under the cursor) or with Label overlay (Numbers on), then cut it out with Range.

## OpenCV
- [compare, inRange](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
