# Level set

Active contours as a REGION: its border moves until it divides the image into object and background. Unlike the snake (**Active contour**), it has no points - so one start can end as several objects, two can merge, and objects can have holes.

## How it works
The contour is the border of a binary region (the zero level of a level-set function). Every iteration moves it by two terms, both done with morphology instead of solving the PDE (Marquez-Neila, Baumela, Alvarez 2014 - stable, no time step to choose):
- **the image term**: decides, pixel by pixel along the border, whether the pixel belongs inside or outside;
- **the curvature term** (**Smoothing** times): a pair of morphological operators (erosions and dilations with four short lines) that straightens the border - bumps shrink, dents fill, thin spikes and tiny islands vanish.

It stops when the region is what it was two iterations before - from then on it would only stand still, or flip a few pixels back and forth (the two halves of the smoothing disagree on them) - or after **Iterations**. The **Iterations** output says how many it needed: the maximum means it was still moving (or noise keeps a few border pixels changing).

### Chan-Vese (active contours without edges)
The image term asks: is this pixel more like the inside's mean, or the outside's?
```
joins the inside if   Lambda1 (I - c_inside)^2 < Lambda2 (I - c_outside)^2
```
So it needs no edges at all - right for blurred, low-contrast and noisy objects, as long as the object is on average brighter or darker (or differently coloured) than the background. A colour image uses all its channels together (vector Chan-Vese). **Lambda 1 > Lambda 2** lets the outside vary more than the inside (a uniform object on a busy background), and the other way round.

### Geodesic active contour
The image term moves the border down the **stopping image**:
```
g = 1 / sqrt(1 + Edge alpha * |grad (G_sigma * I)|)
```
(the image in 0..1, blurred by **Edge sigma**) - about 1 in flat areas, near 0 on edges. The contour settles exactly on the edges. Where they are weak, the **Balloon** pushes: negative shrinks the region (start AROUND the object), positive grows it (start INSIDE). The balloon acts only where g > **Threshold** / |Balloon| (0 = automatic: the 40th percentile of g), so a strong edge stops it.

## The start
- **Start mask connected**: its foreground. Typical: a rough threshold, then the level set refines it.
- **Start > Box**: the filled ellipse inscribed in the box **Box X / Y / width / height** (width or height 0 = the image minus a 10 % margin). With **Pick** on, drag the box on the preview; the orange area is the result.
- **Start > Checkerboard**: small squares (**Square size**) over the whole image - Chan-Vese then finds every object, wherever it is, with no start to draw. Not for the geodesic model: it needs a start around or inside the objects.

## Outputs
- **Object**: the final region as a mask - measure it, compare it (Evaluate segmentation), label it (it may hold several objects).
- **Contour**: the image with the start (red; not for a checkerboard) and the result (green).
- **Stopping image**: the geodesic model's g, as 0..255 - dark where edges stop the contour. Check it first when the contour leaks or stops too early. Empty for Chan-Vese.
- **Iterations**: how many were needed.

## Tips
- Chan-Vese picks the wrong side (the background as the object)? It only separates two regions - which one is "inside" depends on the start. Invert the result, or start inside the object.
- Too ragged: raise **Smoothing** (2-4). Small objects disappear: lower it.
- Geodesic does not move at all on a flat background (a drawing, a synthetic image)? Most of the stopping image is exactly 1 there, so the automatic Threshold is 1 too, and the balloon acts nowhere. Set Threshold by hand (e.g. 0.5).
- Geodesic leaks through a gap in the edge: lower the Balloon, raise Edge alpha, or a larger Edge sigma bridges the gap.
- Geodesic stops on texture inside the object: raise Edge sigma or lower Edge alpha.
- Slow on large images: every iteration touches every pixel - shrink the image first (Resize), or use fewer iterations.

## Not from OpenCV
OpenCV has no level sets, so the evolution is computed here - every step is OpenCV morphology (erode / dilate), Gaussian blur and plain arithmetic. The order is scikit-image's `morphological_chan_vese` and `morphological_geodesic_active_contour` (their parameters carry over, Edge alpha / sigma as in `inverse_gaussian_gradient` on the image in 0..1); a test checks that both segment the same.
- [scikit-image: morphological snakes](https://scikit-image.org/docs/stable/auto_examples/segmentation/plot_morphsnakes.html)
- Chan, Vese: Active contours without edges (2001); Caselles, Kimmel, Sapiro: Geodesic active contours (1997); Marquez-Neila, Baumela, Alvarez: A morphological approach to curvature-based evolution of curves and surfaces (2014)
