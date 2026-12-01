# Connected components

Gives every separate object of a mask its own number - 1, 2, 3... - with 0 for the background. The number of objects is shown on the node.

## How it works
Pixels belong to the same object when they touch. **Connectivity** decides what "touch" means: Four - only up, down, left and right; Eight - also diagonally. Two squares touching at one corner are one object with Eight and two with Four.

## Tips
- The preview shows every label in its own colour; the value under the cursor is the label number.
- Clean the mask first (Morphology, Median blur, Remove small objects): every speck counts as an object.
- Touching objects merge into one. To separate them use Distance transform and Watershed.
- These labels are the Seeds input of **Watershed**.

## OpenCV
- [connectedComponents](https://docs.opencv.org/4.x/d3/dc0/group__imgproc__shape.html)
