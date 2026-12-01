# Otsu threshold

A global threshold chosen automatically from the histogram - separately for every image.

## How it works
Otsu's method tries every threshold t, splits the pixels into two classes (below and above t) and picks the t with the largest between-class variance:
```
sigma_b^2(t) = w0(t) * w1(t) * (mu0(t) - mu1(t))^2
```
w0 and w1 are the fractions of pixels in the two classes, mu0 and mu1 their mean values. Equivalently: both classes are as compact as possible. The chosen value is shown on the node as **Threshold**.

## Tips
- Works best for a bimodal histogram - two clear peaks, background and objects. When the objects cover only a tiny part of the image, the threshold may land inside the background peak.
- A light Gaussian blur before Otsu makes the peaks cleaner.
- In a batch run the threshold chosen for every image goes to measurements.csv.

## OpenCV
- [threshold with THRESH_OTSU](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
- [Tutorial: Otsu's binarization](https://docs.opencv.org/4.x/d7/d4d/tutorial_py_thresholding.html)
