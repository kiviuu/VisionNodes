# Hough lines

Finds straight line segments in an edge mask and draws them on the image. The node shows how many were found; the table lists their end points, lengths and angles.

## How it works
A line can be written as rho = x cos(theta) + y sin(theta). Every edge pixel "votes" for all the lines (rho, theta) that pass through it; lines collecting at least **Votes** votes are real lines in the image. The probabilistic version returns segments with end points: shorter than **Min length** are dropped, parts separated by at most **Max gap** pixels are joined.

```
Grayscale -> Gaussian blur -> Canny -> Hough lines (Edges)
Load image ---------------------------> Hough lines (Image)
```

## Tips
- The Edges input needs thin edges: Canny is the usual source.
- Too many short segments: raise Votes and Min length. Broken lines: raise Max gap.
- Angle: counter-clockwise from horizontal, -90..90 degrees. Useful to measure the orientation of a document, a road marking, a crack.

## OpenCV
- [HoughLinesP](https://docs.opencv.org/4.x/dd/d1a/group__imgproc__feature.html)
- [Tutorial: Hough line transform](https://docs.opencv.org/4.x/d6/d10/tutorial_py_houghlines.html)
