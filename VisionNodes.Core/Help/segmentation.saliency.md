# Saliency

Finds what stands out in the image - what the eye would look at first - without any threshold or seed to set. Gives a **Saliency** map (bright = stands out) and a **Salient** mask of the most salient part: an automatic foreground.

## How it works
- **FineGrained** (default): for every pixel, compares its brightness with its surroundings at several sizes of "surroundings" (centre vs. surround, like cells in the retina). A pixel unlike its neighbourhood is salient. Works at full resolution: whole objects with sharp borders.
- **SpectralResidual**: looks at the image's frequency spectrum (Fourier transform of a 64 x 64 copy). Natural images have a typical, smooth spectrum; what deviates from it - the "residual" - is unexpected, so salient. Fast and coarse; on simple drawings it marks the BORDERS of objects rather than their flat inside.

The map is stretched to 0..255. The mask is the map thresholded with Otsu (the same rule as the Otsu node), so it is the same every time.

```
Load image -> Saliency (Salient) -> Remove small objects / Fill holes -> Apply mask
Load image -> Saliency (Salient) -> GrabCut box from the mask's bounding box (by hand, in Pick)
```

## Tips
- Saliency is a guess about attention, not knowledge of objects: a bright reflection or a text label may win over the object you mean.
- Clean the mask with Morphology (Open), Fill holes and Remove small objects (or Filter objects by area).
- Use it as a starting point - e.g. to crop images to their main object before training a model - and check the results.

## OpenCV
- [Saliency API](https://docs.opencv.org/4.x/d8/d65/group__saliency.html)
- [StaticSaliencyFineGrained](https://docs.opencv.org/4.x/da/dd0/classcv_1_1saliency_1_1StaticSaliencyFineGrained.html)
- [StaticSaliencySpectralResidual](https://docs.opencv.org/4.x/d8/d65/group__saliency.html)
