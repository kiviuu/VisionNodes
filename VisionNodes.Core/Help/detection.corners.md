# Corners

Finds the strongest corners in the image and marks them; the table lists their positions.

## How it works
At a corner the brightness changes in EVERY direction, along an edge only across it. Both methods measure this with the structure tensor (sums of gradient products in a small window):
- **ShiTomasi**: the smaller of its two eigenvalues - large only when both directions change.
- **Harris**: det - k * trace^2, the classic corner response.

Corners weaker than **Quality** x the strongest one are dropped; of corners closer than **Min distance**, only the strongest stays; at most **Max corners** are returned.

## Tips
- Corners are good points to track or to match between images (a camera moving, two photos of the same scene).
- Noise creates false corners: blur slightly first.
- A rotated object keeps its corners; a scaled one may not (window size).

## OpenCV
- [goodFeaturesToTrack, cornerHarris](https://docs.opencv.org/4.x/dd/d1a/group__imgproc__feature.html)
- [Tutorial: Shi-Tomasi corner detector](https://docs.opencv.org/4.x/d4/d8c/tutorial_py_shi_tomasi.html)
- [Tutorial: Harris corner detection](https://docs.opencv.org/4.x/dc/d0d/tutorial_py_features_harris.html)
