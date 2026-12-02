# Sharpen (unsharp mask)

Makes a photo look sharper: edges get more contrast and fine detail stands out. The classic method of photo editors (and, originally, of the darkroom).

## How it works
out = in + **Amount** x (in - blurred)

The blurred copy (Gaussian, sigma = **Radius**) contains everything EXCEPT the detail, so "in - blurred" is the detail alone - positive on the bright side of an edge, negative on the dark side. Adding it back makes the bright side brighter and the dark side darker: the edge gets steeper. (The old name "unsharp mask" is the blurred copy, used as a mask in the darkroom.)

- **Amount**: how much detail is added - 0 changes nothing, 1 doubles the detail, 2-3 is strong.
- **Radius**: the size of what is sharpened. 0.5-1.5 = fine texture and small edges; 5-20 = bigger shapes, a "local contrast" or "clarity" effect.
- **Threshold**: pixels whose detail is smaller than this (in gray levels) stay as they are. Flat areas - sky, skin - and their noise then stay smooth.

## A good sharpening pipeline
```
Load image -> Denoise (non-local means, Strength 5-10) -> Sharpen (Amount 1, Radius 1-2, Threshold 3-5)
           -> optional: Histogram adjust (Clahe) for local contrast, Gamma correction for mid-tones
```
- Denoise FIRST: sharpening cannot tell noise from detail and would amplify it.
- Threshold 3-5 protects what denoising left over in flat areas.
- Too much Amount or Radius gives visible halos: light and dark seams along edges. Zoom in to 1:1 to judge.
- Sharpening cannot invent detail that is not in the image; a really blurred (out-of-focus) photo needs deconvolution, which is something else.

## Compared with other nodes
- **Convolution (kernel)** with `0 -1 0; -1 5 -1; 0 -1 0` also sharpens (it subtracts the Laplacian), but with a fixed strength, only the finest detail and no threshold.
- The same pipeline with Gaussian blur + Arithmetic does not work: the 8-bit Subtract clips "in - blurred" at 0 and loses the dark half of every edge. This node computes the formula in one step.

## OpenCV
- [GaussianBlur](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [addWeighted](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
