# Remove small objects

Deletes from a mask every object smaller than **Minimum area** (in pixels); the other objects stay exactly as they were.

## How it works
The objects are found as in Connected components, together with their pixel counts; the objects below the limit are erased.

## Tips
- Read typical sizes from Measure objects (Mean area), then set the limit between the noise and the real objects.
- Unlike Morphology Open, it does not change the shape of the objects it keeps.
- To remove small HOLES inside objects: Invert, Remove small objects, Invert again.

## OpenCV
- [connectedComponentsWithStats](https://docs.opencv.org/4.x/d3/dc0/group__imgproc__shape.html)
