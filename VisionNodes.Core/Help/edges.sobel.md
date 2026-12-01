# Sobel

The first derivative of the image: how fast the brightness changes. Edges are where it changes fast.

## How it works
Two small kernels estimate the change in x and in y. Each takes a difference across the edge and smooths along it:
```
d/dx:  -1  0  1        d/dy:  -1 -2 -1
       -2  0  2                0  0  0
       -1  0  1                1  2  1
```
**Output**: Magnitude = sqrt(dx^2 + dy^2) shows edges in every direction; X shows vertical edges, Y horizontal ones (both as absolute values).

The kernels are normalized, so the result is the real slope in gray levels per pixel whatever the kernel size: a bigger kernel only smooths more (less noise, wider edges). **Gain** multiplies the result for display; at 2 a sharp black-to-white edge becomes white.

## Tips
- Blur slightly first (Gaussian, sigma 1): derivatives amplify noise.
- Threshold the magnitude to get an edge mask, or use **Canny** for thin, connected edge lines.
- Scharr 3 x 3 measures the edge direction more accurately than Sobel 3 x 3.

## OpenCV
- [Sobel, getDerivKernels, sepFilter2D](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: image gradients](https://docs.opencv.org/4.x/d5/d0f/tutorial_py_gradients.html)
