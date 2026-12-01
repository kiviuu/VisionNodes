# Gaussian blur

A low-pass filter: every pixel becomes a weighted average of its neighbourhood, with weights from a Gaussian bell curve. Removes noise and fine detail; edges become soft.

## How it works
```
G(x, y) = exp( -(x^2 + y^2) / (2 sigma^2) )
```
**Sigma** is the width of the bell in pixels: almost all of the weight lies within 3 sigma of the centre. **Kernel radius** only cuts the bell off; 0 chooses the size automatically from sigma.

## Tips
- Typical use: a light blur (sigma 1-2) before thresholding or edge detection, so that noise does not create false objects or edges.
- The output keeps the kind of the input: gray stays gray, colour stays colour. A blurred mask is no longer a mask - its edges get gray values.
- For salt-and-pepper noise (single white or black pixels) **Median blur** works much better.

## OpenCV
- [GaussianBlur](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: smoothing images](https://docs.opencv.org/4.x/d4/d13/tutorial_py_filtering.html)
