# Crop

Cuts a rectangle out of the image. The rectangle is clipped to the image; Width or Height 0 means "up to the edge".

## Use
- Turn on **Pick** above the preview and drag the rectangle on the image - X, Y, Width and Height follow.
- Crop an image and its mask with the same numbers (copy the node) to keep them aligned.

## Tips
- A rectangle completely outside the image is an error (red node).
- [OpenCV: Mat region (ROI)](https://docs.opencv.org/4.x/d3/d63/classcv_1_1Mat.html)
