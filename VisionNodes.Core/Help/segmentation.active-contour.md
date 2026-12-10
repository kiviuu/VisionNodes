# Active contour

A snake (Kass, Witkin, Terzopoulos): a closed curve that starts near an object and moves until it settles on its edge. Unlike a threshold, it always gives ONE smooth, closed outline - also where the edge is weak, broken or noisy, because the curve bridges the gaps.

## How it works
The curve is a chain of **Points**. It moves to the lowest total energy:
```
E = E_internal + E_image
E_internal: alpha |v'|^2 (stretching) + beta |v''|^2 (bending)
E_image = -(Line weight * I + Edge weight * |grad I|)
```
- The **internal energy** keeps it together: **Alpha** pulls the points together (the curve shrinks like a rubber band), **Beta** keeps it smooth (it resists sharp bends).
- The **image energy** pulls it to edges (**Edge weight**) and to bright or dark areas (**Line weight**). It is computed on the image blurred by **Sigma**, scaled to 0..1 - the values of scikit-image's `active_contour` work the same here.
- In every iteration each point moves towards the balance of the two, by at most **Max move** pixels. **Gamma** is the inverse of the time step: higher = smaller, steadier steps. The internal part is solved implicitly (a matrix inverted once), so even a stiff snake (large beta) stays stable.
- It stops when the curve no longer moves - no point further than **Convergence** pixels from where it was in one of the last 10 iterations - or after **Iterations**. The **Iterations** output says how many it needed: the maximum means it did not settle.

**Balloon** (Cohen) adds a constant push along the curve's normal: positive inflates the curve - start it INSIDE the object - negative deflates it. It carries the snake over weak edges and noise and makes it independent of a start close to the edge; too strong, and it pushes through the real edge as well.

**External force > Gradient Vector Flow** (Xu, Prince) replaces the plain edge pull: the edge map's gradient is spread into the whole image by diffusion (**GVF smoothing** = mu, **GVF iterations** = roughly how many pixels far it reaches). The curve follows the field's direction at the strength of the strongest edge, as in Xu and Prince's own snake - the raw field fades quickly away from the edges. The classic snake only feels an edge a few pixels away and cannot enter a concave part (a U shape) - the GVF field reaches both.

## The start
- **Start mask connected**: the outline of its largest object (holes ignored), evenly resampled to **Points**. Typical: a rough threshold, then the snake refines its outline; or Draw mask.
- **No Start mask**: the ellipse inscribed in the box **Box X / Y / width / height** (pixels; width or height 0 = the image minus a 10 % margin). With **Pick** on, drag the box on the preview, as for GrabCut: the ellipse is the start, the orange area the result.

The snake finds the edge NEAR its start: start around the object (or inside it with a positive Balloon), not across other objects.

## Outputs
- **Object**: the inside of the final curve, as a mask - measure it, compare it (Evaluate segmentation), cut the object out.
- **Contour**: the image with the start (red) and the final curve (green).
- **Force field**: what pulls the curve - the energy in gray (the edge map for GVF) and an arrow every few pixels, its length relative to the strongest. Arrows that point at the edge from both sides make a valley the curve settles in; where there are no arrows, the curve feels nothing and only shrinks.
- **Iterations**: how many were needed.

## Tips
- The curve stops a few pixels off the exact edge: the blur moves the strongest gradient, and alpha / beta pull the curve inwards. Lower Sigma, a higher Edge weight or a smaller Alpha bring it closer.
- A curve that shrinks to nothing: alpha too high or the edges too weak - lower Alpha, raise Edge weight or Sigma (a wider reach), or add a positive Balloon from inside.
- A curve that wiggles along noise: raise Beta or Sigma.
- It does not split into two objects or join them - one curve stays one. For several objects or unknown topology use **Level set**.
- Dark object on a light background: Line weight negative pulls the curve into the dark.
- Slow? Fewer Points, a larger Max move or a higher Convergence.

## Not from OpenCV
OpenCV has no snake any more (cvSnakeImage left with the old C API in OpenCV 3), so the curve's movement is computed here - the image steps are OpenCV's (Gaussian blur, Sobel, Laplacian, the matrix inverse and product). The scheme is scikit-image's `active_contour`; a test checks that both end within about a pixel of each other.
- [scikit-image: active_contour](https://scikit-image.org/docs/stable/api/skimage.segmentation.html#skimage.segmentation.active_contour)
- Kass, Witkin, Terzopoulos: Snakes - Active contour models (1988); Cohen: On active contour models and balloons (1991); Xu, Prince: Snakes, shapes, and gradient vector flow (1998)
