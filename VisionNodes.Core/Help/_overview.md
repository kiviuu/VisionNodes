# VisionNodes

Build an image processing pipeline from nodes: every node takes data from its inputs (left side), computes something and offers the result on its outputs (right side). The preview shows the selected node, or the Output node when nothing is selected.

## Basics
- **Add a node**: drag it from the palette, double-click it, or right-click the canvas.
- **Connect**: drag from an output to an input. While dragging, the inputs that accept the wire get a halo; the others are greyed out.
- **Disconnect**: Alt+click a connector.
- **Delete**: select nodes and press Delete. The Output node cannot be deleted.
- Every change recomputes only the nodes it affects; the status bar shows how many were computed and how many reused.

## Data types (port colours)
- **Image** (blue): any image, colour or gray.
- **Gray image** (gray): one channel, values 0..255.
- **Binary mask** (yellow): 0 = background, 255 = object. Thresholding nodes create masks.
- **Labels** (purple): a number per pixel: 0 background, 1..N objects, -1 watershed border.
- **Number** (green): a single value, shown on the node.

A more specific type fits where a more general one is expected: a mask can go into a Gray image input, a gray image into an Image input - never the other way round. An input circle shows, in colour, every type it accepts. Some outputs follow their input: Gaussian blur gives gray for a gray image and colour for a colour one.

## Preview
- The mouse wheel zooms around the cursor, dragging pans, a double-click fits the image.
- **1:1** shows one image pixel per screen pixel. The value of the pixel under the cursor is shown below the preview.
- Selecting another node with an image of the same size keeps the view: handy to compare steps at the same spot.

## Batch processing
Use **Image folder** instead of Load image, set **Batch: folder** on the Output node, then choose **Batch > Run on image folder** (Ctrl+B). Every image of the folder goes through the pipeline; the results and measurements.csv are written to the output folder.

## Keyboard
- Ctrl+N, Ctrl+O, Ctrl+S: new, open, save project
- Ctrl+Z, Ctrl+Y: undo, redo
- Ctrl+C, Ctrl+X, Ctrl+V, Ctrl+D: copy, cut, paste, duplicate nodes
- Ctrl+E: export the previewed image
- Ctrl+B: batch run
- F1: help for the selected node

## Learn more
- [OpenCV documentation](https://docs.opencv.org/4.x/)
- [OpenCV-Python tutorials (image processing)](https://docs.opencv.org/4.x/d2/d96/tutorial_py_table_of_contents_imgproc.html)
