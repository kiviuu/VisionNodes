# Laplacian

The second derivative, d2/dx2 + d2/dy2: one kernel that responds to edges, thin lines and points in every direction.

## How it works
The classic kernel compares a pixel with its four neighbours:
```
0  1  0
1 -4  1
0  1  0
```
It is 0 on flat areas AND on smooth ramps - a constant slope has no second derivative - and large where the slope changes, at edges. On an edge it is positive on the dark side and negative on the bright side; the edge itself is the zero crossing between them. This node shows the absolute value, so every edge appears as a double line.

The smoothed kernels add averaging along the other axis: less noise, thicker responses. The kernels are normalized like in Sobel; **Gain** scales the result for display.

## Tips
- Very sensitive to noise: blur first (Gaussian, sigma 1-2). Gaussian followed by Laplacian is the classic LoG (Laplacian of Gaussian) detector of edges and blobs.
- To sharpen an image, subtract the Laplacian from it - that is exactly the Convolution kernel `0 -1 0; -1 5 -1; 0 -1 0`.

## OpenCV
- [Laplacian, getDerivKernels](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: image gradients](https://docs.opencv.org/4.x/d5/d0f/tutorial_py_gradients.html)
