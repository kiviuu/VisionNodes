# Grayscale

Converts a colour image to a single gray channel.

## How it works
```
Gray = 0.299 R + 0.587 G + 0.114 B      (ITU-R BT.601)
```
The weights follow the sensitivity of the eye: green looks brightest, blue darkest. A gray image passes through unchanged.

## Tips
- Most analysis nodes (thresholding, edges, morphology) work on gray images, so this is often the second node of a pipeline.

## OpenCV
- [cvtColor (COLOR_BGR2GRAY)](https://docs.opencv.org/4.x/d8/d01/group__imgproc__color__conversions.html)
