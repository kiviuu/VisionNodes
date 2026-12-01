# Object features

Measures every object of a label map: one row per object in a table, one column per feature. The table is shown when the node is selected; a batch run writes it to objects.csv.

## How it works
Every object is cut out by its bounding box and measured by OpenCV:
- **Area**: number of pixels. **Perimeter**: length of the outline through the centres of the boundary pixels.
- **Centroid X / Y**: the centre of mass. **Box X / Y / width / height**: the bounding rectangle.
- **Equivalent diameter**: the diameter of a circle with the same area, sqrt(4 A / pi).
- **Circularity** = 4 pi A / P^2: 1 for a circle, about 0.79 for a square, close to 0 for long thin shapes. Digital circles reach about 0.9, because a pixel outline is never perfectly round.
- **Solidity** = area / area of the convex hull: 1 for convex shapes, smaller with notches - e.g. two touching objects counted as one.
- **Elongation**, **Eccentricity**, **Orientation**: from the ellipse with the same second-order moments as the object. Elongation is the ratio of its axes (1 = round), eccentricity 0 for a circle and close to 1 for a line, orientation the angle of the long axis in degrees (counter-clockwise from horizontal).
- **Hu 1..7** (optional): Hu's moment invariants - numbers that do not change when the object is moved, scaled or rotated; used to compare shapes.

A value that does not exist (circularity of a single pixel) is shown as "-" and left empty in CSV.
```
mask -> Connected components -> Object features -> Filter objects
                             -> Label overlay (Numbers on)
```

## Tips
- The label number of a row is the number written by **Label overlay** with Numbers turned on.
- A mask needs numbered objects first: Connected components. Watershed results can be measured directly.
- Values are in pixels; for real units multiply lengths by the pixel size and areas by its square.
- Click a column header in the table to sort by it.

## OpenCV
- [moments, HuMoments, findContours, arcLength, contourArea, convexHull](https://docs.opencv.org/4.x/d3/dc0/group__imgproc__shape.html)
- [Tutorial: contour properties](https://docs.opencv.org/4.x/d1/d32/tutorial_py_contour_properties.html)
