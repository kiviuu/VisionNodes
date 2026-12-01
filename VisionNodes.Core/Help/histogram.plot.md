# Histogram plot

Draws the histogram of an image: how many pixels have each gray level from 0 to 255.

## How it works
The horizontal axis goes from 0 (left) to 255 (right); the height of the curve is the number of pixels. A gray image gives one curve, a colour image three (blue, green, red) on a common scale.

## Tips
- Two clear peaks mean that objects and background are well separated: a good case for Threshold or Otsu - the threshold belongs in the valley.
- A narrow histogram means low contrast: try Histogram adjust.
- Gaps and spikes after Normalize or Equalize are normal: the levels are stretched, so some values are skipped.

## OpenCV
- [calcHist](https://docs.opencv.org/4.x/d6/dc7/group__imgproc__hist.html)
