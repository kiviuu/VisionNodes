# Perspective

Straightens a skewed quadrilateral - a sheet of paper, a screen, a sign photographed at an angle - into a rectangle.

## Use
- Turn on **Pick** above the preview, click the first corner, then Shift + click the other three. The order does not matter: the corners are sorted (top-left, top-right, bottom-right, bottom-left).
- **Width / Height**: the size of the result; 0 = from the corners (the longer of two opposite sides).

## Tips
- Fewer or more than 4 corners is an error (red node).
- A mask stays a mask (edges thresholded back to 0 / 255).
- [OpenCV: getPerspectiveTransform, warpPerspective](https://docs.opencv.org/4.x/da/d54/group__imgproc__transform.html)
