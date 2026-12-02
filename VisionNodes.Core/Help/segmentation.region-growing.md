# Region growing

Starts at one pixel (the seed) and grows a region over all CONNECTED pixels with a similar value - the "magic wand" of image editors.

## How it works
OpenCV's flood fill visits the neighbours of the region again and again and adds those whose value differs by at most **Tolerance** (per channel):
- **Fixed**: from the SEED's value - the region contains only values close to the seed.
- **Floating**: from the neighbour it grows from - the region can follow a slow change of brightness far away.

**Connectivity** Four grows only horizontally and vertically, Eight also diagonally (leaks through thin diagonal gaps).

**Seeds** holds the start pixels as text `x,y; x,y` - set by clicking in the preview (below), and editable by hand. Each seed grows its own region with the same settings; the output is all of them together. A new node has no seed yet and asks for a click.

## Picking the seed
With the node selected and **Pick** on (the button above the preview), the preview shows the node's INPUT image with the region drawn over it in orange. Click the object: the click becomes the seed and the region updates at once.
- A **plain click** selects only there (one seed).
- **Shift+click** adds a region: the result is the union of all of them - several separate objects, or the parts of one object that a single tolerance cannot join. A Shift+click inside an area that is already orange is ignored (it would change nothing).
- **Ctrl+click** (Cmd+click on macOS) inside an orange region removes it - with all the seeds that grew that area, the last region too.

Each click is one undo step. Pan with the middle or right mouse button while picking.

## Tips
- Too small: raise Tolerance or use Floating. Leaks into the background: lower Tolerance, use Fixed, or blur less.
- Unlike thresholding, it selects only the ONE region connected to the seed, not every similar pixel in the image.

## OpenCV
- [floodFill](https://docs.opencv.org/4.x/d7/d1b/group__imgproc__misc.html)
