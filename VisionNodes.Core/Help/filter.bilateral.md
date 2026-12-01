# Bilateral filter

Edge-preserving smoothing: averages only the pixels that are close in position AND similar in intensity.

## How it works
Every neighbour gets two weights, multiplied together: a spatial Gaussian (**Sigma space**, as in Gaussian blur) and a Gaussian of the intensity difference (**Sigma color**). Across an edge the difference is large, so the second weight is almost 0 and the other side of the edge does not leak in.

## Tips
- A small Sigma color (10-30) keeps even weak edges; large values (100 and more) make it behave like a Gaussian blur.
- It is slow: the time grows with the square of the radius. Keep Radius at 0 (automatic) or small.
- Two small bilateral filters in a row often look better than one big one.
- Images with transparency (4 channels) are not supported.

## OpenCV
- [bilateralFilter](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: smoothing images](https://docs.opencv.org/4.x/d4/d13/tutorial_py_filtering.html)
