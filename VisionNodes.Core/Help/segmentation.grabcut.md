# GrabCut

Cuts an object out of the image when you only tell where it is roughly: a box around it.

## How it works
Everything outside the box is background for sure. Inside, GrabCut models the colours of the object and of the background with Gaussian mixtures, then finds the best border between them with a graph cut (minimum cut: neighbouring pixels of similar colour prefer the same side). This is repeated **Iterations** times, each time with better colour models.

**Box X / Y / width / height** in pixels; width or height 0 = the whole image minus a 10 % margin (for an object in the middle of a photo).

## Drawing the box
With the node selected and **Pick** on (the button above the preview), the preview shows the node's INPUT image with the current box and the cut-out object (orange). Drag from one corner of the box to the other: the box parameters are filled in and the cut is recomputed. Pan with the middle or right mouse button while picking.

## Tips
- Works best when the object's colours differ from the background's; it does not need sharp edges.
- Slow on large photos (several seconds); 3-5 iterations are usually enough.
- Clean the result with Fill holes and Remove small objects.

## OpenCV
- [grabCut](https://docs.opencv.org/4.x/d3/d47/group__imgproc__segmentation.html)
- [Tutorial: interactive foreground extraction](https://docs.opencv.org/4.x/d8/d83/tutorial_py_grabcut.html)
