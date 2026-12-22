# VisionNodes features

Everything that already works in the app, area by area. It is kept up to date with every change; the short
overview is in the [README](../README.md#features).

Experimental parts (the Camera node, the YOLO nodes, model training, Python nodes) work, but may still cause
problems - their help pages say which.

## Node editor

* Visual node graph with typed, colour-coded ports (image, gray image, binary mask, labels, number, table)
* Connections checked while dragging: only fitting inputs are highlighted
* Live preview of any node at full resolution, with pixel values under the cursor and 1:1 zoom
* Thumbnails, numbers and computation time on every node; slow nodes highlighted
* An eye next to the outputs of nodes with several pictures: choose which one the thumbnail and the preview show (saved with the project)
* Palette with categories and port previews, drag and drop or double-click to add
* Quick add: Space / Tab opens a search (by name, initials or category); a wire dropped on empty canvas offers only the nodes that fit - your saved Python nodes included
* Undo / redo of every edit
* Cut, copy, paste and duplicate of nodes
* Bypass (mute) of nodes, with a type check of what is passed on
* Frames with title, comment and colour to organise the canvas
* Comments: Info, Todo, Warning, Important, Success and Wrong notes in their kind's colour, with the time they were added
* Groups (sub-graphs): collapse nodes into one, open and edit inside, own ports, parameters shown on the group, nesting, ungroup
* Reroute points on wires
* Minimap
* Themes: System (follows the operating system), Light, Dark and High contrast - View > Theme, switched at once and remembered
* Automatic layout of the selection or the whole graph (Ctrl+L)
* Pick on the image: parameters with a position (crop, perspective corners, region growing seeds, the GrabCut, active contour and level set boxes) set by clicking the preview
* Drop images, videos and folders from the file manager onto the canvas
* Images, videos and models changed by another program are read again when you come back to the window
* Compare window: two images side by side, with a wipe slider or as a difference map
* Reset button for every changed parameter
* Built-in help page for every node (F1) and a getting started guide; red, yellow and green boxes for risks, warnings and tips
* Experimental nodes marked with a small flask in the palette, quick add and on the node
* Splash screen and an About window with the version, the license and all third-party licenses
* Log file of errors (one per day, Help > Open log folder)

<table>
  <tr>
    <td width="50%"><img src="images/quick-add.png" alt="Quick add: a search box with the nodes whose names fit the typed text" /><br /><em>Quick add (Space): type a few letters, Enter adds the node.</em></td>
    <td width="50%"><img src="images/preview-pixels.png" alt="The preview zoomed in, with the pixel position and its RGB values under the cursor" /><br /><em>The preview at any zoom, with the pixel values under the cursor.</em></td>
  </tr>
  <tr>
    <td><img src="images/compare.png" alt="The compare window: two images split by a wipe line, with PSNR, SSIM and MSE below" /><br /><em>Compare window: wipe, side by side or difference, with PSNR, SSIM and MSE.</em></td>
    <td><img src="images/groups.png" alt="The inside of a group: Group input and Group output nodes with the nodes between them" /><br /><em>Groups: open one to edit its inside; its inputs and outputs are its own ports.</em></td>
  </tr>
  <tr>
    <td><img src="images/help-f1.png" alt="The help window with the page of the Output node: description, settings, tips, inputs and parameters" /><br /><em>A help page for every node (F1).</em></td>
    <td><img src="../examples/nuclei/nuclei-docs-images/graph.png" alt="A graph in four coloured frames, every node with a thumbnail, its numbers and its time" /><br /><em>Frames with comments, reroute points, numbers and times on the nodes.</em></td>
  </tr>
</table>

## Projects and templates

* Projects saved as JSON (`.vnproj`), with paths relative to the project file
* Recent projects
* A project given on the command line opens at the start (`VisionNodes.App project.vnproj`)
* Autosave of unsaved changes (a backup copy every 30 s by default) and recovery after an unexpected end
* Projects that read files from other computers (`\\server\share`) ask before they are opened (Windows would sign in there automatically) - or open without those files
* Built-in templates (sharpening, saliency, fire candidates, object measurement, denoising comparison, hair removal from skin photos, a skin lesion's outline by active contours)
* Own templates: save a selection, insert, rename, replace, delete

## Image processing

* 79 nodes in 17 categories (see [Available nodes](../README.md#available-nodes))
* Live camera source (experimental): the pipeline recomputed for every frame, at a frame rate you choose (0 - 30 per second; `--fps` in the exported script)
* Background subtraction (MOG2 / KNN) on the Video and Camera nodes: moving objects as a mask and the learned background - the model sees every frame in order (warm-up in the editor, the batch reader, the camera's thread) while the batch still processes the frames in parallel; the same in the exported script
* Recording the camera into a video file (MP4 / AVI / MKV, in real time), to process later with the Video node
* 16-bit images (microscopy, scientific cameras): stretched to 8 bits when loaded - by percentiles, the full range or plain division - and the same way in the exported script
* Frequency domain: FFT spectrum (magnitude and phase), low-, high-, band-pass and band-stop filters (ideal, Gaussian, Butterworth) with their transfer function shown, and a notch filter against periodic noise - its peaks clicked right on the spectrum
* Inpainting: scratches, text, wires or whole objects filled in from their surroundings - Telea and Navier-Stokes for thin damage, frequency selective reconstruction (FSR) for larger holes in a texture
* Active contours: a snake (Kass, with balloon force or Gradient Vector Flow; the force field shown) and level sets (morphological Chan-Vese - also on colour - and geodesic active contours, which split and merge) - started from a mask or a box drawn on the preview; checked against scikit-image, and computed identically in the exported script
* One object out of many: Select labels keeps the largest object or the one nearest to the middle of the picture - when a photo shows one thing (a lesion, a part), every other find is a false one
* Draw mask: a mask painted by hand right on the preview (drag paints, Ctrl+drag erases, every stroke one undo step) - stored as strokes, so the exported script draws the identical mask
* Skeleton analysis: line ends and forks (crossing number) as ready-made Hit-or-miss patterns - e.g. the minutiae of a fingerprint
* Masks stay masks: geometry and filters keep binary masks binary
* YOLO models (experimental; ONNX, Ultralytics YOLOv8 / YOLO11 / YOLO26) run with OpenCV's DNN module: detection (boxes, classes, confidence) and instance segmentation (a mask per object) as an overlay, labels, a count and a table; image classification (a class and a confidence per picture, top-5 table) - in parallel in batch runs (the batch window warns once about a YOLO node without its model), the same in the exported script
* Own implementations only where OpenCV has nothing (e.g. statistics of an existing label map); everything else uses OpenCV

## Performance

* Incremental evaluation: a change recomputes only the nodes it affects, results are cached
* Independent branches computed in parallel
* Evaluation in the background, cancelled when a newer change arrives
* Profile tab: per-node time, threads, memory and history of the last runs
* Settings (Tools > Settings): the limits in one place - nodes and images computed at once, ONNX models kept loaded, Python processes with their memory, time, result and temporary file limits (with a check that tries them on a real image before saving), sweep size, autosave - with ranges that follow the computer (processors, memory, free disk); defaults grow with a bigger computer; kept with the theme in one settings file

<p align="center">
  <img src="../examples/nuclei/nuclei-docs-images/profile.png" width="75%"
       alt="The Profile tab: the last run's time, a list of nodes with time, share, timeline, thread and memory" />
</p>

## Batch processing

* Run the pipeline on every image of a folder (file filters, output file name patterns, PNG / JPEG / TIFF / BMP)
* Run it on every n-th frame of a video (the video is read once, frames are processed in parallel)
* Results as one video (MP4, AVI or lossless MKV), in order and at the real speed - a film with the result drawn in, or a time-lapse of a folder
* Parallel workers with progress, cancellation and a list of failed items
* `measurements.csv` (one row per image) and `objects.csv` (one row per object)
* Parameter sweep (Batch > Parameter sweep..., Ctrl+Shift+B): one or two parameters, a list of values each, every combination run on every image; a table with the mean of every number per combination, sortable, exported to CSV, the chosen row applied to the graph in one click
* Measuring a pipeline against ground truth: Ground truth node (masks or label images matched to each image by name) and Evaluate segmentation node (precision, recall, F1, mean and pixel IoU, Dice, area difference, Hausdorff distance and its 95th percentile, a picture of correct / wrong / missed objects) - in the editor, in batch runs and in the sweep

## Training data sets

* Dataset node: YOLO (Ultralytics) or COCO annotations, boxes or polygons; or a classification data set (train/val class folders: the class covering the most pixels, a background class for images without objects)
* Several classes, one input each (e.g. fire, smoke)
* Reproducible train / val split, with consecutive frames kept together
* Augmentation of training images (flip, rotation, zoom, shift, brightness, contrast, colour, blur, noise) with the annotations moved along
* Preview of exactly what will be written
* Review window (Review annotations... in the Dataset node's parameters or right-click menu): correct what the pipeline found image by image - remove, re-class, move, resize or add boxes, leave bad frames out; corrections are stored in the project and written by the batch run (also into the augmented copies)
* Repeated runs add to the same data set without duplicates between train and val
* Training a YOLO model on the data set (experimental; Train model... in the Dataset node's menu): detection (boxes), segmentation (polygons) or classification (class folders), YOLO11 n - x, epochs, image size, device; Ultralytics in your own Python (installed with one click), a check of the packages it trains with and a Fix button for one that does not load (e.g. built for another NumPy), what PyTorch trains on and - when an NVIDIA card sits idle under a processor-only PyTorch - its CUDA build in one click, advanced settings (optimizer, learning rate, cosine schedule, hue shift, mirroring), progress per epoch with mAP and hints about overfitting, underfitting and plateaus, stop with the best weights kept, export to ONNX and into a YOLO detector / segmentation / classifier node in one click

<p align="center">
  <img src="../examples/nuclei/nuclei-docs-images/review-annotations.png"
       alt="The review window: an image with a labelled box around every nucleus, one box selected and resized, the list of objects on the right" />
  <br />
  <em>Review annotations: every image the batch run would write, with the boxes found - fix them before the data set is written.</em>
</p>

## Export to Python

* The selection or the whole graph as a standalone Python script (numpy + opencv-contrib-python)
* Groups exported as functions, an optional command line that processes a file, a folder or a video like the batch run (a video result included)
* Golden tests: every node type and option is run in Python and compared with the app pixel by pixel
* The command line also writes the training data set like the batch run: the same split and the same YOLO / COCO files or class folders, with the corrections of the review window
* Steps whose results may differ slightly are marked in the window and commented in the script

<p align="center">
  <img src="images/python-export.png"
       alt="The Python export window: the pip install line, notes about the script, and the generated code" />
</p>

## Python nodes (scikit-image)

* Python node: your own code (numpy, scikit-image) as a step - process() gets the inputs as arrays, returns the outputs
* Configurable ports as a list in the parameters (name, type: Image, Gray, Mask, Labels, Number; optional inputs get None when not connected); process()'s parameters in the code follow the inputs
* The code's variables in the parameters, like public fields in Unity: `sigma: float = 2.0  # 0..10` becomes a slider (also int, bool, str with choices)
* What the code prints (and Python's warnings) is shown on the node, also next to an error - print debugging works
* Built-in scikit-image examples in the editor: Otsu + clean-up, SLIC, watershed, skeleton, CLAHE, measuring objects
* A large code editor (Open editor..., double-click or right-click > Edit code...): line numbers, colours, Python indentation, brackets that close themselves, search, the node's result live, the line of an error marked in red, with a jump to it
* The Python logo on every Python node; a name of its own (F2 / Rename...) for its header
* My Python nodes: Save as Python node... keeps a node (ports, code, variables) for later - in the palette under Scripting > My Python nodes, managed in Tools > My Python nodes (rename, update, delete)
* Packs of Python nodes (.vnnodes): Export selected... / Import... in Tools > My Python nodes - the import window shows every node's code and whether it is approved here, asks about taken names (keep both / replace), and approves nothing: unreviewed code runs only after you approve it in the node
* Isolated execution: a separate worker process with time, memory and output limits, no network, a guard inside Python
* The operating system's sandbox: Windows Low Integrity / AppContainer, Linux bubblewrap, macOS sandbox-exec
* Every Python node shows its isolation: a shield in the colour of the sandbox's strength, with what it protects
* Code from projects, templates or the clipboard runs only after it is reviewed and approved (by its SHA-256)
* Tools > Python nodes: the notice about the risks, interpreters found automatically (without running them), the sandbox
* Installing missing packages from the app (pip, after confirming the exact command; plain package names only); ready-made sets (Python nodes, model training, extras for your own code) with what is installed of each, and Update (pip --upgrade)
* Popular libraries checked under the guard by the tests (scipy, scikit-image, Pillow, imageio, tifffile, OpenCV, matplotlib, pandas, networkx, parts of scikit-learn) - the help page lists what works
* Missing packages found before the code runs (the node reads its imports) or after a run stops on one (also a dependency, e.g. pandas -> python-dateutil): "Not installed: ...", with Install...
* Exported to Python with the same conversions as in the app (golden-tested); the code is a readable block at the top of the script

<table>
  <tr>
    <td width="60%"><img src="../examples/galaxies/galaxies-docs-images/python-node-editor-and-variables.png" alt="The Python code editor with a scikit-image blob detection, and the node's variables as sliders next to the preview" /><br /><em>The code editor and the code's variables as sliders (the <a href="../examples/galaxies">galaxies example</a>).</em></td>
    <td width="40%"><img src="images/python-approval.png" alt="Tools > Python nodes: the notice about the risks, the interpreter with its packages, the system sandbox and the approved code" /><br /><em>Tools > Python nodes: the risks, the interpreter, the sandbox and the approved code.</em></td>
  </tr>
</table>

## Packages

* Windows installer: for the current user without administrator rights (or for all users), Start menu entry,
  optional desktop icon, `.vnproj` files opened with a double-click, uninstaller
* macOS disk images for Apple Silicon and Intel: an app bundle with its icon, dragged to Applications
* Linux AppImage: one file to start, with its menu entry, icon and the `.vnproj` file type inside for the tools that
  integrate AppImages into the desktop
* Self-contained: no separate .NET runtime; the license and all third-party notices included

## Quality

* 2000+ automated tests of the engine and the nodes (xUnit)
* Continuous integration on Windows, Linux and macOS (Apple Silicon and Intel)
