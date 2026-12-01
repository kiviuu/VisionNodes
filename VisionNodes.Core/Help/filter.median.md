# Median blur

Replaces every pixel with the median - the middle value after sorting - of its neighbourhood.

## How it works
For a 3 x 3 window (Radius 1) the 9 values are sorted and the 5th one is taken. A single wrong pixel ends up at one end of the sorted list and never becomes the result, so salt-and-pepper noise disappears completely. Unlike an average, the median never creates new values, so edges stay sharp.

## Tips
- On a binary mask the result is again a mask: a good way to remove specks and smooth jagged outlines after thresholding.
- A bigger radius removes bigger specks, but also rounds off corners and deletes thin lines.

## OpenCV
- [medianBlur](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: smoothing images](https://docs.opencv.org/4.x/d4/d13/tutorial_py_filtering.html)
