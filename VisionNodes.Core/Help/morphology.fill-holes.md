# Fill holes

Fills every hole inside the objects of a mask - background that is completely enclosed by an object.

## How it works
A hole is background that cannot be reached from the outside. So the outside is flooded first (flood fill from the image border, through a 1-pixel frame); whatever background is left over must be a hole, and it is added to the mask.

## Tips
- Typical after thresholding objects with a bright or dark centre (cells with a nucleus, rings, reflections).
- A hole that touches the image border is not a hole (it is connected to the outside) and stays.
- To fill only SMALL holes: Invert, Remove small objects, Invert again.

## OpenCV
- [floodFill](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
