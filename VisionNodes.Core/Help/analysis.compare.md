# Compare

Measures how much two images of the same size differ - to judge a filter against the original, compare two denoising methods, or check that a change did what it should. **Open comparison** (on the node, or right-click it) shows both inputs live in a separate window.

## How it works
- **PSNR** (peak signal-to-noise ratio, dB) = 10 x log10(255^2 / MSE). Higher = closer: about 30 dB looks similar, 40 dB and more is hard to tell apart. Identical images give about 361 dB (OpenCV's value for "no error").
- **SSIM** (structural similarity, 0..1) compares local brightness, contrast and structure in small windows - closer to how the eye judges similarity than MSE. 1 = identical.
- **MSE**: the mean of the squared differences of all pixel values.
- **Max difference**: the largest difference of any single value.
- **Changed %**: the share of pixels that differ by more than **Tolerance** in any channel.
- **Difference**: the image |A - B| (dark = equal). Its differences are often small: look at it in the comparison window's Difference mode, which stretches them into a colour scale.

A gray and a colour image are compared in colour (the gray one is converted). Different sizes are an error.

## The comparison window
- **Side by side**: A and B next to each other; zooming or panning one moves the other.
- **Wipe**: B over A, split by a line you move with the slider - for small differences, slide back and forth.
- **Difference**: |A - B| in false colour (black = equal, bright = the largest difference).
- The values of both images under the mouse are shown below. The pin keeps the window above all other programs.

```
Load image -> Add noise -> Denoise (non-local means) -> Compare (B)
           ----------------------------------------> Compare (A, the clean reference)
```

## OpenCV
- [PSNR, norm, absdiff](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [QualitySSIM](https://docs.opencv.org/4.x/d9/db5/classcv_1_1quality_1_1QualitySSIM.html)
