# Resize

Scales the image - by a factor, to an exact size, or to fit inside a size keeping its proportions.

## Modes
- **Scale**: both sides times Scale (0.5 = half).
- **Exact size**: exactly Width x Height; stretches when the proportions differ.
- **Fit inside**: as large as possible inside Width x Height with the proportions kept (e.g. 640 x 640 = "longest side 640").

## Interpolation
- **Area** for shrinking (no moire), **Linear** or **Cubic** for enlarging, **Lanczos** the sharpest, **Nearest** keeps exact values.

## Tips
- A mask stays a mask: interpolated edge values are thresholded back to 0 / 255, so the result can go into every node that needs a mask.
- [OpenCV: resize](https://docs.opencv.org/4.x/da/d54/group__imgproc__transform.html)
