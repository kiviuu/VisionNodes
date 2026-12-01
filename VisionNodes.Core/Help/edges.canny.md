# Canny

Thin, connected edge lines as a binary mask - the standard edge detector.

## How it works
1. The gradient is computed with Sobel 3 x 3: the strength and the direction of every edge.
2. Non-maximum suppression: across an edge only its strongest pixel stays, so the lines are 1 pixel wide.
3. Hysteresis: pixels above **High threshold** are certainly edges; pixels between Low and High are edges only when connected to a certain one. Weak noise disappears, weak parts of real edges stay.

## Tips
- The thresholds refer to the gradient strength, not to gray levels: a sharp black-to-white edge has about 1000 (with |dx| + |dy|). Typical values are Low 50 and High 150; a ratio of 1:2 to 1:3 works well.
- Too many edges: raise both thresholds, or blur the input first (Gaussian, sigma 1-2).
- Broken edges: lower Low threshold.
- **Exact gradient (L2)** uses sqrt(dx^2 + dy^2) instead of |dx| + |dy|: slightly more accurate; the thresholds then need to be a bit lower.

## OpenCV
- [Canny](https://docs.opencv.org/4.x/dd/d1a/group__imgproc__feature.html)
- [Tutorial: Canny edge detection](https://docs.opencv.org/4.x/da/d22/tutorial_py_canny.html)
