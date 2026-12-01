# Threshold

Turns a gray image into a mask with a value you choose: pixel > T becomes object (255), everything else background (0).

## How it works
One global value for the whole image. It works well when the objects and the background clearly differ in brightness and the lighting is even.

## Tips
- Look at a **Histogram plot** of the input: a good threshold lies in the valley between the two peaks.
- Read the brightness of objects and background with the mouse over the preview (the value is shown below it).
- **Invert** for dark objects on a light background: in a mask, white should always mean "object".
- Uneven lighting: use **Adaptive threshold**. Many different images in a batch: **Otsu threshold** adapts to each image.

## OpenCV
- [threshold](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
- [Tutorial: image thresholding](https://docs.opencv.org/4.x/d7/d4d/tutorial_py_thresholding.html)
