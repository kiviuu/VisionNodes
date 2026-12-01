# Measure objects

Counts the objects of a mask and summarises their size: number of objects, total and mean area, mean perimeter - all in pixels.

## How it works
- **Area**: the number of pixels of an object; holes do not count.
- **Perimeter**: the length of the outer contour through the centres of the boundary pixels. A straight step counts 1, a diagonal step sqrt(2); a single pixel has perimeter 0.

Objects are 8-connected: diagonal neighbours belong to the same object.

## Tips
- The numbers appear on the node. In a batch run every image gets its own row in measurements.csv.
- Remove noise first (Remove small objects): every speck is counted.
- Touching objects are counted as one.
- For the values of every single object (and shape features like circularity) use **Object features**.
- Areas are in pixels: for real units multiply by the square of the pixel size (e.g. mm per pixel of your camera or microscope).

## OpenCV
- [connectedComponentsWithStats, findContours, arcLength](https://docs.opencv.org/4.x/d3/dc0/group__imgproc__shape.html)
