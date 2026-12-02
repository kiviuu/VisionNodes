# Rotate

Turns the image by any angle around its centre (positive = counter-clockwise).

## Parameters
- **Enlarge**: off = the size stays and the corners are cut off; on = the canvas grows so that the whole turned image fits.
- **Interpolation**: Linear is the usual choice; Nearest keeps exact values.
- **Background**: what fills the corners that come from outside the image.

## Tips
- A mask stays a mask (edges thresholded back to 0 / 255).
- For 90 / 180 degrees **Flip / rotate 90** is exact and faster.
- [OpenCV: getRotationMatrix2D, warpAffine](https://docs.opencv.org/4.x/da/d54/group__imgproc__transform.html)
