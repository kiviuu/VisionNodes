# VisionNodes

Build an image processing pipeline from nodes: every node takes data from its inputs (left side), computes something and offers the result on its outputs (right side). The preview shows the selected node, or the Output node when nothing is selected.

## Basics
- **Add a node**: drag it from the palette, double-click it, or right-click the canvas.
- **Search for a node**: press Space (or Tab) on the canvas and type a few letters of its name, its initials ("cc" = Connected components) or its category; Up / Down choose, Enter adds the node under the mouse, Esc closes.
- **Add a connected node**: drag a wire from a port and release it on empty canvas - the search opens with only the nodes that fit the wire, and the chosen one is connected to it.
- **Connect**: drag from an output to an input. While dragging, the inputs that accept the wire get a halo; the others are greyed out.
- **Disconnect**: Alt+click a connector.
- **Delete**: select nodes and press Delete. The Output node cannot be deleted.
- **Which output is shown**: a node with several pictures (Split channels, Active contour's mask and overlay...) has an eye next to each of its image outputs. The lit eye marks the output its thumbnail shows - and the preview, while the node is selected. Click another eye to show that output; it is saved with the project and can be undone.
- **Bypass (mute)**: select nodes and press M (or right-click > Bypass). A bypassed node is faded and does not compute: each output passes on the data of its input unchanged - a quick "what does this step actually do?". Outputs of another kind (a count, a label map from a mask) give nothing, so the nodes behind them are skipped. If the passed-on data would not fit a node further down (a bypassed Grayscale would send colour into Otsu), the bypass is refused and the status bar says why. Press M again to switch it back.
- **Reroute points**: double-click a wire to put a point on it, then drag the point's ring to route the wire around other nodes. Drag from the point's dot to feed more nodes from it. Delete removes the point and keeps the wire. Points cost nothing: they are skipped when the graph is computed.
- **Minimap**: the map in the canvas's bottom-right corner shows the whole graph and the visible part; drag in it to move the view, use the wheel to zoom. View > Minimap hides or shows it.
- **Theme**: View > Theme - System (light or dark, as the operating system is set), Light, Dark or High contrast (black background, white text and borders, yellow focus marks). It changes at once, in every window, and is remembered for the next start.
- **Arrange nodes**: Ctrl+L (or Edit > Arrange nodes, or right-click the canvas) lays out the selected nodes - or the whole graph when fewer than two are selected - in columns along the data flow, with straight wires and few crossings. A frame whose nodes are all arranged stays one block and is fitted around them. Only when you ask for it; Ctrl+Z undoes it.
- **Move around the canvas**: the mouse wheel zooms, a right drag pans. On a touchpad two fingers pan and a pinch zooms (Ctrl+wheel zooms too).
- **Load an image into a node**: right-click a Load image node > Load image... (an Image folder node: Choose image folder...).
- **Drop files**: drag images or folders from Explorer / Finder onto the canvas - each image becomes a Load image node, each folder an Image folder node. Dropped onto an existing Load image node, an image replaces its file.
- **Live camera**: a **Camera** node shows the camera's picture and recomputes the graph for every new frame - tune a pipeline on a real scene. Its Frame rate limits the frames per second; switch its Live off to keep a still frame.
- Every change recomputes only the nodes it affects; the status bar shows how many were computed and how many reused.
- The time in the corner of a node is how long it took to compute; nodes taking 100 ms or more are highlighted.
- **Experimental nodes** (Python, Camera) carry a small amber flask in the palette, in the search and on the node: they work, but may cause problems. The box at the top of their help page says which.
- A changed parameter shows a reset button next to it: one click brings back the default value.
- **Autosave**: while the project has unsaved changes, a backup copy of it is written every 30 seconds (Tools > Settings changes it) - to the app's own folder, never over your project file. If VisionNodes ends unexpectedly (a crash, a power cut), the next start offers the unsaved changes back: **Recover** opens them (still unsaved - save to keep them), **Discard** deletes the backup, **Later** asks again at the next start. Saving, a new or an opened project, and a normal exit delete the backup.
- **Files on other computers**: a project that reads files from a network location (`\\server\share\...`) asks first, before anything is computed - Windows signs in to such a server automatically with your account, so a project from a stranger could make it hand out a hash of your password. **Open without them** opens the project with those files not chosen. Files on the same server as the project file itself do not ask.
- **Log file**: errors are written to a log file, one per day, the last 14 days kept (on this computer only - nothing is sent anywhere). Help > Open log folder shows them, e.g. to attach one to a bug report.

## Frames
- **Add**: right-click the canvas > Add frame. With nodes selected, the frame is placed around them.
- **Move**: drag the frame's header - the nodes inside move with it (hold Shift to move the frame alone).
- **Resize**: drag the bottom-right corner.
- **Edit**: double-click the frame (or right-click it) to change its title, comment and colour.

Frames are saved with the project and only organise the canvas: they do not change what the pipeline computes.

## Comments
A note on the canvas, in the colour of its kind: **Info**, **Todo**, **Warning**, **Important**, **Success** or **Wrong**.
- **Add**: right-click the canvas > Add comment... - choose the kind, a title and a text.
- **Edit**: double-click it (or right-click it). **Move** it by dragging; Delete removes it.
- Hover over it to see when it was added.

Unlike a frame, a comment holds no nodes: it moves alone, and copying it copies only the note. Comments are saved with the project (inside groups and templates too) and are never computed, run in a batch or exported to Python.

## Groups
A group collapses several nodes into one node - a frame you can close. It computes exactly what its nodes computed.
- **Group**: select nodes and press Ctrl+G (or right-click > Group). The wires that crossed the selection's border become the group's inputs and outputs.
- **Open**: double-click the group. The path above the canvas shows where you are; click a part of it, or press Backspace, to go back out. Everything works inside as usual; a change that would break a wire outside the group is refused.
- **Ports**: inside, drop a wire on the **+** of Group output (or Group input) to give the group a new output (input). Double-click a port's name to rename it; F2 renames the selected group.
- **Parameters on the group**: inside, right-click a parameter in the panel > Show on the group. It then appears in the group's panel too.
- **Ungroup**: Ctrl+Shift+G puts the content back, wired as before.
Groups can be bypassed, copied, saved in templates and nested. See the help of the Group node for details.

## Templates
Reusable pieces of pipeline - nodes with their parameters and the wires between them.
- **Insert**: Templates > Insert, or right-click the canvas > Insert template. The nodes are ADDED to the project (nothing is replaced), inside a new frame named after the template. Connect its first input to your image.
- **Save your own**: select nodes (or a frame) and choose Templates > Save selection as template (or right-click a node / frame). Give it a name and a description. Paths of images and folders are NOT stored - a template is a recipe, not data; all other parameters are.
- **Manage**: Templates > Manage my templates - insert, rename, replace with the current selection, delete, open the folder.
- Built-in templates come with the program and cannot be changed. Your own are files (*.vntemplate) in your settings folder (Windows: %APPDATA%\VisionNodes\Templates) - copy them to share them.

## Data types (port colours)
- **Image** (blue): any image, colour or gray.
- **Gray image** (gray): one channel, values 0..255.
- **Binary mask** (yellow): 0 = background, 255 = object. Thresholding nodes create masks.
- **Labels** (purple): a number per pixel: 0 background, 1..N objects, -1 watershed border.
- **Number** (green): a single value, shown on the node.
- **Table** (teal): measurements of many objects or detections, one row each; shown in the preview area when the node is selected. Nodes with an image AND a table (Hough lines, Corners...) show the image; the **Table** button above the preview switches to the table.

A more specific type fits where a more general one is expected: a mask can go into a Gray image input, a gray image into an Image input - never the other way round. An input circle shows, in colour, every type it accepts. Some outputs follow their input: Gaussian blur gives gray for a gray image and colour for a colour one.

## Preview
- The mouse wheel zooms around the cursor, dragging pans, a double-click fits the image.
- On a touchpad: two fingers pan (like scrolling a page), a pinch zooms. Ctrl+wheel (Cmd on macOS) always zooms - also for a mouse with a smooth, free-spinning wheel, which the preview and the canvas take for a touchpad.
- **1:1** shows one image pixel per screen pixel. The value of the pixel under the cursor is shown below the preview.
- **Copy** puts the image on the clipboard (Ctrl+Shift+C), to paste it into a document or an image editor; **Save image...** writes it to a file.
- Selecting another node with an image of the same size keeps the view: handy to compare steps at the same spot.
- **Pick** (only for nodes with a position in the image, e.g. Region growing, GrabCut): the preview shows the node's input with its result in orange; click to set the point (where the node allows several: Shift+click adds one, Ctrl+click on a region removes it), or drag to draw the box. Pan with the middle or right button meanwhile.

## Profile
The **Profile** tab (below the preview column) shows where the time of the last evaluation went - live, after every change:
- the total time, how many nodes were computed and how many results came from the cache;
- the background threads the nodes ran on, how many ran at the same time, and how many threads OpenCV may use inside a node;
- **Nodes at once**: independent branches of the graph (e.g. a blur and a median of the same image) are computed at the same time, up to this many nodes. 1 = one after another. **Recompute all** computes everything again without the cache - to compare settings;
- the memory of the cached results and of the whole program;
- a chart of the last evaluation times - drag a slider and watch whether it stays smooth;
- one row per node (groups' content included): time, share of the run, a timeline bar showing when it ran, thread and memory. **Slowest first** puts the hot spots on top; **Cached** also lists reused results (faded); **Pause** freezes the view. Click a row to show the node on the canvas.

## Batch processing
Use **Image folder** instead of Load image, set **Batch: folder** on the Output node, then choose **Batch > Run on image folder** (Ctrl+B). Every image of the folder goes through the pipeline; the results and measurements.csv (one row per image) are written to the output folder, plus objects.csv (one row per object) when the graph contains Object features.

A **Video** node works the same way: a batch run processes every n-th frame of the video (between its First and Last frame) - the video is read once, in order, and the frames are processed in parallel. Each result is named after the video and the frame number (clip_0120.png), and measurements.csv gets the frame number and time as columns.

Before the run starts, the batch window says what would fail on every image but does not stop the run - e.g. a YOLO node without its model (it gives empty outputs; the rest of the graph, a Dataset node included, still works). Choose the model or bypass the node (M).

To build a **training data set** (e.g. for YOLO), add a **Dataset** node: it gets the image and the objects (labels) of each class, its Preview shows the annotations, and the batch run saves the images split into train and val together with YOLO or COCO annotations - with augmented copies of the training images if you want them.

## Parameter sweep
Which threshold, which kernel size? **Batch > Parameter sweep...** (Ctrl+Shift+B) answers it with numbers instead of by eye:
- **Choose one or two parameters** of the graph's nodes and their values (e.g. 64; 96; 128 - separated by ; , or spaces). When a parameter is chosen, a few values around its current one are suggested.
- **Run** computes the graph on every image of the source (Image folder or Video, as a batch run would) for every combination of the values - nothing is written to disk. The part of the graph before the swept node is computed once per image and reused.
- **The table** has one row per combination and the mean of every number the graph gives (the numbers a batch run puts in measurements.csv) over the images. Click a column header to sort by it.
- **Apply** sets the row's values in the graph (one undo step); **Export CSV...** saves the table.

To compare against the correct answer, add **Ground truth** (the hand-made masks or label images that belong to the images) and **Evaluate segmentation**: the sweep then shows F1, precision, recall and IoU for every combination and sorts by F1 - the best setting is on top.

## Training a model (experimental)
A data set written by a **Dataset** node can train a YOLO model - detection with Format Yolo and Shapes = Boxes, segmentation (outlines) with Polygons, classification (one class per picture) with Format Classification: **Train model...** in the Dataset node's right-click menu runs Ultralytics in your Python and exports the model as ONNX. **Use in graph** puts it into a **YOLO detector**, **YOLO segmentation** or **YOLO classifier** node - so the same graph that made the training data now finds the objects with the model. Score it with Ground truth + Evaluate segmentation, tune its Confidence with a parameter sweep. See the Dataset node's help.

## Export to Python
Turns nodes into a ready-to-run Python script - e.g. to prepare training data with exactly the processing you tuned here.
- **Export**: select nodes and press Ctrl+Shift+E (or right-click > Export to Python..., or File > Export to Python...). With nothing selected: the whole graph - or, inside a group, the whole group.
- **The window** shows the script: **Copy** puts it on the clipboard, **Save .py...** writes a file. **Command line** adds a main() that runs it on a file or a folder.
- **What the script contains**: def pipeline(...), one block per node in the order the app computes them, each under a comment with the node's name. Wires that enter the selection (or a Load image / Image folder in it) are its parameters; it returns a dict - the Output node's image plus every number and table (as a batch run saves them), or the wires that leave the selection. Every group is a function of its own.
- **From the command line**: python pipeline.py photos -o results processes every image of the folder like a batch run: the Output node's file name pattern and format, measurements.csv for the numbers, one CSV per table. With a Dataset node it also writes the training data set (--dataset folder): the same train / val split and the same YOLO / COCO files as the app.
- **What it needs**: pip install numpy opencv-contrib-python==4.14.0.94. The contrib package holds the extra modules (thinning, saliency, SSIM).

**The same results.** Every node's translation uses the same OpenCV functions with the same arguments and the same rounding as the app, and is tested against the app - every node type, with every choice of its options - pixel by pixel. Tested with: Python 3.13.5, numpy 2.5.5, opencv-contrib-python 4.14.0.94 (OpenCV 4.14, the same as the app). Another OpenCV version may give slightly different results: its algorithms change between versions.

**Steps that may differ.** A step whose result may differ even with these versions is highlighted in orange in the export window and marked with a NOTE comment in the code. At present there are none: every node gives the same pixels and numbers. The one step marked is outside the nodes: the augmented copies a Dataset node writes from the command line (in the tests they are identical too, but they are not guaranteed to be on every machine).

One difference in behaviour: where the app shows a red (failed) node and goes on with the other branches, the script stops with the error.

## Keyboard
- Space or Tab (on the canvas): search for a node and add it
- M (on the canvas): bypass the selected nodes / switch the bypass off
- Ctrl+N, Ctrl+O, Ctrl+S: new, open, save project
- Ctrl+Z, Ctrl+Y: undo, redo
- Ctrl+C, Ctrl+X, Ctrl+V, Ctrl+D: copy, cut, paste, duplicate nodes
- Ctrl+E: export the previewed image
- Ctrl+Shift+E: export the selected nodes (or the whole graph) to Python
- Ctrl+L: arrange nodes (the selection, or everything)
- Ctrl+G, Ctrl+Shift+G: group the selected nodes, ungroup the selected groups
- Backspace (on the canvas): out of the open group
- Ctrl+Shift+C: copy the previewed image to the clipboard
- Ctrl+B: batch run
- Ctrl+Shift+B: parameter sweep
- F1: help for the selected node

## Learn more
- [OpenCV documentation](https://docs.opencv.org/4.x/)
- [OpenCV-Python tutorials (image processing)](https://docs.opencv.org/4.x/d2/d96/tutorial_py_table_of_contents_imgproc.html)
