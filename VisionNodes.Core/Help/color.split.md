# Split channels

Separates a colour image into its three channels, each as a gray image.

## How it works
For a normal image the outputs are **B**, **G** and **R** (OpenCV's order). After **Color space** they are the channels of that space: H, S, V for HSV, L, a, b for Lab, and so on.

## Tips
- Look at the channels one by one: an object that is hard to see in the gray image is often clear in one channel (e.g. S of HSV for coloured objects on a gray background).
- Any channel can be thresholded, filtered or equalized on its own, and joined again with **Merge channels**.
- Transparency (a 4th channel) is ignored.

## OpenCV
- [split](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
