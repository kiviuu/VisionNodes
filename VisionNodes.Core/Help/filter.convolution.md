# Convolution (kernel)

Filters the image with a kernel you type: every output pixel is the weighted sum of its neighbourhood, with the weights taken from the kernel.

## How it works
One row of the kernel per line, or rows separated by `;` as in MATLAB. Both sizes must be odd, so that the kernel has a centre: 3 x 3 and 5 x 5, but also 1 x 3 or 3 x 1. A single line with 9, 25, 49... values is read as a square.
```
 0 -1  0
-1  5 -1
 0 -1  0
```
The default kernel above sharpens: it adds to every pixel the difference between the pixel and its four neighbours.

Results are cut to 0..255. **Offset** is added after the sum: with 128, negative responses become visible as darker than gray. **Normalize** divides by the sum of the weights, so a kernel of ones becomes a mean filter.

## Example kernels
- Mean 3 x 3: `1 1 1; 1 1 1; 1 1 1` with Normalize
- Horizontal change: `-1 0 1` with Offset 128
- Emboss: `-2 -1 0; -1 1 1; 0 1 2`
- Laplacian (edges in every direction): `0 1 0; 1 -4 1; 0 1 0` with Offset 128

## Tips
- OpenCV computes a correlation: the kernel is not flipped. For symmetric kernels this makes no difference; for `-1 0 1` the sign is the opposite of a textbook convolution.
- Decimal numbers use a dot: `0.25`.

## OpenCV
- [filter2D](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
