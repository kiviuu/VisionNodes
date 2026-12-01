# Region growing

Starts at one pixel (the seed) and grows a region over all CONNECTED pixels with a similar value - the "magic wand" of image editors.

## How it works
OpenCV's flood fill visits the neighbours of the region again and again and adds those whose value differs by at most **Tolerance** (per channel):
- **Fixed**: from the SEED's value - the region contains only values close to the seed.
- **Floating**: from the neighbour it grows from - the region can follow a slow change of brightness far away.

**Connectivity** Four grows only horizontally and vertically, Eight also diagonally (leaks through thin diagonal gaps).

## Picking the seed
With the node selected and **Pick** on (the button above the preview), the preview shows the node's INPUT image with the region drawn over it in orange. Click the object: the click becomes Seed X / Y and the region updates at once. Each click is one undo step. Pan with the middle or right mouse button while picking.

## Tips
- Too small: raise Tolerance or use Floating. Leaks into the background: lower Tolerance, use Fixed, or blur less.
- Unlike thresholding, it selects only the ONE region connected to the seed, not every similar pixel in the image.

## OpenCV
- [floodFill](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
