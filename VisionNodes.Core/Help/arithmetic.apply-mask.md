# Apply mask

Keeps the image only where the mask is white; everything else becomes black or white (**Background**).

## Tips
- Cut the segmented objects out of the photo, e.g. to look at their colour or to save them.
- A Histogram plot after Apply mask is the histogram of the objects plus one peak of the background (at 0 or 255).
- With a mask connected as the image, the result is again a mask - the same as Mask logic And.

## OpenCV
- [Mat::copyTo with a mask](https://docs.opencv.org/4.x/d3/d63/classcv_1_1Mat.html)
