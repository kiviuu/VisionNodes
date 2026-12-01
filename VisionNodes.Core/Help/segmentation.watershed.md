# Watershed

Splits a mask into one region per seed by "flooding" the image from the seeds - the standard way to separate touching objects.

## How it works
Imagine the image as a landscape. Water rises from every seed; where the water of two different seeds meets, a dam is built: the border, label -1. Pixels are flooded in the order of the smallest colour difference to an already flooded neighbour, so the borders end up where the image changes most.

Inputs:
- **Image**: the landscape - usually the original photo.
- **Seeds**: labels 1..N, one seed per object (0 = no seed).
- **Mask**: the area to split; everything outside it is background.

The regions get the numbers of their seeds; the background is 0.

## Classic pipeline
```
mask  -> Distance transform -> Threshold (~180) -> Connected components -> Seeds
photo -> Image,   mask -> Mask
Watershed -> Label overlay (on the photo)
```

## Tips
- One seed per object: two seeds split an object, a missing seed merges it with a neighbour. Tune the threshold on the distance transform.
- Clean the mask first: a speck without a seed is given to the background or to a neighbouring object.

## OpenCV
- [watershed](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
- [Tutorial: image segmentation with watershed](https://docs.opencv.org/4.x/d3/db4/tutorial_py_watershed.html)
