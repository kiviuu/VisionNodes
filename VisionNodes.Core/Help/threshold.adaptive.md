# Adaptive threshold

A separate threshold for every pixel, computed from its neighbourhood: pixel > (local average - C) becomes object.

## How it works
For every pixel the average of the square of (2 x **Block radius** + 1) pixels around it is computed - a plain mean or a Gaussian-weighted one (**Method**). The pixel is foreground when it is brighter than that average minus **C**. A slow change of lighting affects the pixel and its neighbourhood equally, so it cancels out.

## Tips
- The neighbourhood must be bigger than the objects (or than the strokes of text); otherwise the inside of a large object is compared only with itself.
- C > 0 suppresses noise in flat areas, where the pixel and the average are almost equal.
- Classic use: text on paper photographed under uneven light. With **Invert** the dark text becomes white, i.e. the object.

## OpenCV
- [adaptiveThreshold](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
- [Tutorial: adaptive thresholding](https://docs.opencv.org/4.x/d7/d4d/tutorial_py_thresholding.html)
