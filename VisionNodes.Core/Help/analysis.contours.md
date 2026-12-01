# Contours

Draws over the image, for every object of the mask, its outline - or a simple shape fitted to it.

## How it works
OpenCV traces the boundary of every object (findContours). **Shape** decides what is drawn:
- Contour: the boundary itself.
- ConvexHull: the smallest convex polygon around the object - like a rubber band.
- Polygon: the boundary simplified to a few corners (Douglas-Peucker); **Precision** is the allowed deviation in % of the boundary length.
- BoundingBox: the smallest upright rectangle.
- RotatedBox: the smallest rectangle at any angle - shows the orientation.
- EnclosingCircle: the smallest circle containing the object.
- Ellipse: an ellipse fitted to the boundary by least squares - orientation and elongation.

**Holes** also draws the boundaries of holes (with Shape = Contour).

## Tips
- Compare an object with its convex hull: concave notches show where objects touch or are damaged.
- Polygon with a larger Precision tells simple shapes apart: 3 corners = triangle, 4 = quadrilateral...
- The colours per object follow the order in which OpenCV finds the objects, not the numbers of Connected components.

## OpenCV
- [findContours, convexHull, approxPolyDP, minAreaRect, fitEllipse](https://docs.opencv.org/4.x/d3/dc0/group__imgproc__shape.html)
- [Tutorial: contour features](https://docs.opencv.org/4.x/dd/d49/tutorial_py_contour_features.html)
