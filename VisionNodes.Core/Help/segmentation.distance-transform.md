# Distance transform

For every object pixel: the distance to the nearest background pixel. The result is brightest in the middle of the objects.

## How it works
**Metric** decides how distance is measured:
- Euclidean: the straight line, sqrt(dx^2 + dy^2) - circles stay round.
- CityBlock: |dx| + |dy| - only horizontal and vertical steps.
- Chessboard: max(|dx|, |dy|) - a diagonal step counts 1.

**Normalize** stretches the result so that the largest distance becomes 255. Without it the gray level is distance x **Scale**, the same for every image. **Max distance** is the radius of the largest circle that fits into an object - half of its thickness.

## Tips
- Separating touching objects: threshold the normalized distance at about 70 % (Threshold ~180). Only the centres remain, one per object; numbered by Connected components they are the seeds for **Watershed**.
- The distance on the pixels of a skeleton is the local half-width of the structure.

## OpenCV
- [distanceTransform](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
- [Tutorial: distance transform and watershed](https://docs.opencv.org/4.x/d2/dbd/tutorial_distance_transform.html)
