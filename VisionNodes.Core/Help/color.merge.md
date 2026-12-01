# Merge channels

Joins three gray images of the same size into one colour image: input 1 becomes the first channel, 2 the second, 3 the third.

## Tips
- Classic use: Color space (HSV) -> Split -> change one channel (e.g. Histogram adjust on V) -> Merge -> Color space (back to BGR). The colours stay, only the brightness changes.
- Inputs in the BGR order give a normal colour image directly; swapping two of them swaps the colours.
- Any three gray images can be merged into a false-colour image, e.g. three steps of a pipeline for comparison.

## OpenCV
- [merge](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
