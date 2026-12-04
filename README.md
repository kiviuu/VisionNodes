<p align="center">
  <img src="VisionNodes.App/Assets/Branding/visionnodes-logo.png"
       width="240"
       alt="VisionNodes logo - an otter holding a camera lens inside a node graph" />
</p>

<h1 align="center">VisionNodes</h1>

<p align="center">
  <strong>Node-based image processing and analysis for Windows, macOS and Linux</strong>
</p>

<p align="center">
  Build an image processing pipeline from nodes - load, filter, threshold, apply morphology, segment and measure -
  see the result of every step live, run it on whole folders or videos, and export it to Python.
</p>

<p align="center">
  <a href="https://github.com/kiviuu/VisionNodes/actions/workflows/ci.yml">
    <img src="https://github.com/kiviuu/VisionNodes/actions/workflows/ci.yml/badge.svg" alt="CI status" />
  </a>
</p>

> [!WARNING]
> VisionNodes is under active development and has not been released yet.
> Nodes, the user interface and the project file format may still change.

## About

VisionNodes is a desktop editor for image processing pipelines. Instead of writing code, you connect nodes in a
visual graph: every node takes data from its inputs, computes something with OpenCV and offers the result on its
outputs. The preview shows any step of the pipeline at full resolution, and every node shows a thumbnail, its
numbers and how long it took.

A pipeline built in the editor can then:

* run on **every image of a folder** or on **frames of a video**, in parallel, with measurements written to CSV,
* turn recordings into a **training data set** (YOLO or COCO, split into train / val, with augmentation),
* be **exported to a Python script** that computes the same results as the app,
* include **your own Python code** (e.g. scikit-image) as nodes - run isolated, and only after you approve it.

The graph engine is independent of the user interface, so the same pipeline can later run without it (a command-line
runner is planned).

## Features

The list below is what already works in the app. It is kept up to date with every change.

### Node editor

* [x] Visual node graph with typed, colour-coded ports (image, gray image, binary mask, labels, number, table)
* [x] Connections checked while dragging: only fitting inputs are highlighted
* [x] Live preview of any node at full resolution, with pixel values under the cursor and 1:1 zoom
* [x] Thumbnails, numbers and computation time on every node; slow nodes highlighted
* [x] Palette with categories and port previews, drag and drop or double-click to add
* [x] Quick add: Space / Tab opens a search (by name, initials or category); a wire dropped on empty canvas offers only the nodes that fit - your saved Python nodes included
* [x] Undo / redo of every edit
* [x] Cut, copy, paste and duplicate of nodes
* [x] Bypass (mute) of nodes, with a type check of what is passed on
* [x] Frames with title, comment and colour to organise the canvas
* [x] Groups (sub-graphs): collapse nodes into one, open and edit inside, own ports, parameters shown on the group, nesting, ungroup
* [x] Reroute points on wires
* [x] Minimap
* [x] Automatic layout of the selection or the whole graph (Ctrl+L)
* [x] Pick on the image: parameters with a position (crop, perspective corners, region growing seeds, GrabCut box) set by clicking the preview
* [x] Drop images, videos and folders from the file manager onto the canvas
* [x] Compare window: two images side by side, with a wipe slider or as a difference map
* [x] Reset button for every changed parameter
* [x] Built-in help page for every node (F1) and a getting started guide; red, yellow and green boxes for risks, warnings and tips
* [x] Experimental nodes marked with a small flask in the palette, quick add and on the node
* [x] Splash screen and an About window with the version, the license and all third-party licenses
* [x] Log file of errors (one per day, Help > Open log folder)

### Projects and templates

* [x] Projects saved as JSON (`.vnproj`), with paths relative to the project file
* [x] Recent projects
* [x] Built-in templates (sharpening, saliency, fire candidates, object measurement, denoising comparison)
* [x] Own templates: save a selection, insert, rename, replace, delete

### Image processing

* [x] 67 nodes in 16 categories (see [Available nodes](#available-nodes))
* [x] Live camera source (experimental): the pipeline recomputed for every frame, at a frame rate you choose (0 - 30 per second; `--fps` in the exported script)
* [x] Masks stay masks: geometry and filters keep binary masks binary
* [x] Own implementations only where OpenCV has nothing (e.g. statistics of an existing label map); everything else uses OpenCV

### Performance

* [x] Incremental evaluation: a change recomputes only the nodes it affects, results are cached
* [x] Independent branches computed in parallel
* [x] Evaluation in the background, cancelled when a newer change arrives
* [x] Profile tab: per-node time, threads, memory and history of the last runs

### Batch processing

* [x] Run the pipeline on every image of a folder (file filters, output file name patterns, PNG / JPEG / TIFF / BMP)
* [x] Run it on every n-th frame of a video (the video is read once, frames are processed in parallel)
* [x] Parallel workers with progress, cancellation and a list of failed items
* [x] `measurements.csv` (one row per image) and `objects.csv` (one row per object)

### Training data sets

* [x] Dataset node: YOLO (Ultralytics) or COCO annotations, boxes or polygons
* [x] Several classes, one input each (e.g. fire, smoke)
* [x] Reproducible train / val split, with consecutive frames kept together
* [x] Augmentation of training images (flip, rotation, zoom, shift, brightness, contrast, colour, blur, noise) with the annotations moved along
* [x] Preview of exactly what will be written
* [x] Repeated runs add to the same data set without duplicates between train and val

### Export to Python

* [x] The selection or the whole graph as a standalone Python script (numpy + opencv-contrib-python)
* [x] Groups exported as functions, an optional command line that processes a file, a folder or a video like the batch run
* [x] Golden tests: every node type and option is run in Python and compared with the app pixel by pixel
* [x] The command line also writes the training data set like the batch run: the same split and the same YOLO / COCO files
* [x] Steps whose results may differ slightly are marked in the window and commented in the script

### Python nodes (scikit-image)

* [x] Python node: your own code (numpy, scikit-image) as a step - process() gets the inputs as arrays, returns the outputs
* [x] Configurable ports from a signature, e.g. `image: Gray -> mask: Mask, count: Number` (Image, Gray, Mask, Labels, Number); optional inputs `mask: Mask?` (None when not connected)
* [x] The code's variables in the parameters, like public fields in Unity: `sigma: float = 2.0  # 0..10` becomes a slider (also int, bool, str with choices)
* [x] What the code prints (and Python's warnings) is shown on the node, also next to an error - print debugging works
* [x] Built-in scikit-image examples in the editor: Otsu + clean-up, SLIC, watershed, skeleton, CLAHE, measuring objects
* [x] A large code editor (Open editor..., double-click or right-click > Edit code...): line numbers, colours, Python indentation, brackets that close themselves, search, the node's result live, the line of an error marked in red, with a jump to it
* [x] The Python logo on every Python node; a name of its own (F2 / Rename...) for its header
* [x] My Python nodes: Save as Python node... keeps a node (ports, code, variables) for later - in the palette under Scripting > My Python nodes, managed in Tools > My Python nodes (rename, update, delete)
* [x] Isolated execution: a separate worker process with time, memory and output limits, no network, a guard inside Python
* [x] The operating system's sandbox: Windows Low Integrity / AppContainer, Linux bubblewrap, macOS sandbox-exec
* [x] Every Python node shows its isolation: a shield in the colour of the sandbox's strength, with what it protects
* [x] Code from projects, templates or the clipboard runs only after it is reviewed and approved (by its SHA-256)
* [x] Tools > Python nodes: the notice about the risks, interpreters found automatically (without running them), the sandbox
* [x] Installing missing packages from the app (pip, after confirming the exact command; plain package names only)
* [x] Popular libraries checked under the guard by the tests (scipy, scikit-image, Pillow, imageio, tifffile, OpenCV, matplotlib, pandas, networkx, parts of scikit-learn) - the help page lists what works
* [x] Missing packages found before the code runs (the node reads its imports) or after a run stops on one (also a dependency, e.g. pandas -> python-dateutil): "Not installed: ...", with Install...
* [x] Exported to Python with the same conversions as in the app (golden-tested); the code is a readable block at the top of the script

### Quality

* [x] 1100+ automated tests of the engine and the nodes (xUnit)
* [x] Continuous integration on Windows, Linux and macOS (Apple Silicon and Intel)

## Available nodes

| Category | Nodes |
| --- | --- |
| **Input / output** | Load image, Image folder, Video, Camera (experimental), Output, Dataset |
| **Conversion** | Grayscale |
| **Point operations** | Brightness / contrast, Gamma correction, Log transform, Tone curve (LUT), Posterize, Bit plane |
| **Histogram** | Histogram adjust, Histogram plot |
| **Color** | Color space, Split channels, Merge channels, Color threshold |
| **Arithmetic & logic** | Arithmetic, Mask logic, Invert, Apply mask |
| **Filters** | Gaussian blur, Median blur, Bilateral filter, Convolution (kernel), Sharpen (unsharp mask) |
| **Noise** | Add noise, Salt & pepper, Denoise (non-local means) |
| **Edges** | Sobel, Laplacian, Canny |
| **Thresholding** | Threshold, Otsu threshold, Adaptive threshold |
| **Morphology** | Morphology (erode, dilate, open, close, gradient, top-hat, black-hat), Fill holes, Skeleton (thinning), Hit-or-miss |
| **Geometry** | Crop, Resize, Flip / rotate 90, Rotate, Pad, Perspective |
| **Segmentation** | Connected components, Remove small objects, Select labels, Colorize labels, Label overlay, Distance transform, Watershed, K-means clustering, Region growing, GrabCut, Saliency |
| **Detection** | Hough lines, Hough circles, Corners, Template matching |
| **Analysis** | Contours, Measure objects, Object features, Filter objects, Compare |
| **Scripting** | Python (experimental; your own code, e.g. scikit-image); My Python nodes (the ones you saved) |

## Quick start

1. Start VisionNodes. A new project contains an **Output** node.
2. Drag an image file onto the canvas - it becomes a **Load image** node.
3. Press **Space** on the canvas, type `gray` and press Enter to add **Grayscale**; connect the image to it.
4. Add **Otsu threshold** the same way and connect it; then connect its mask to the **Output** node.
5. Click any node to see its result in the preview; change a parameter and watch the pipeline update.
6. Press **F1** with a node selected to read its help page.

To process a whole folder, replace **Load image** with **Image folder**, set **Batch: folder** on the Output node and
choose **Batch > Run on image folder** (Ctrl+B).

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| New / open / save project | Ctrl+N / Ctrl+O / Ctrl+S |
| Undo / redo | Ctrl+Z / Ctrl+Y |
| Cut / copy / paste / duplicate | Ctrl+X / Ctrl+C / Ctrl+V / Ctrl+D |
| Quick add a node | Space or Tab |
| Bypass selected nodes | M |
| Group / ungroup | Ctrl+G / Ctrl+Shift+G |
| Arrange nodes | Ctrl+L |
| Batch run | Ctrl+B |
| Export image / to Python | Ctrl+E / Ctrl+Shift+E |
| Copy the preview image | Ctrl+Shift+C |
| Help for the selected node | F1 |

## System requirements

* Windows 10 / 11, macOS (Apple Silicon or Intel) or a desktop Linux (x64)
* .NET 10 SDK to build from source (no installer yet)
* On Linux: OpenCV's system libraries - GTK 3, FreeType, HarfBuzz, libdrm, libatomic, X11
  (the exact package list is in [.github/workflows/ci.yml](.github/workflows/ci.yml))
* For the Python export: Python 3 with `numpy` and `opencv-contrib-python==4.14.0.94`
* For Python nodes: Python 3.8+ with `numpy` (and `scikit-image` for its functions) - best in a separate venv;
  on Linux also `bubblewrap` for the system sandbox

## Building from source

```text
git clone https://github.com/kiviuu/VisionNodes.git
cd VisionNodes
dotnet build
dotnet test
dotnet run --project VisionNodes.App
```

The golden tests of the Python export run only when the environment variable `VISIONNODES_PYTHON` points to a Python
with the packages above; without it they are skipped.

## Technology stack

* **C# / .NET 10** - application and engine
* **Avalonia 12** - cross-platform user interface (MVVM, compiled bindings)
* **CommunityToolkit.Mvvm** - observable properties and commands
* **Nodify.Avalonia** - node graph canvas
* **AvaloniaEdit** - the code editor of Python nodes
* **OpenCvSharp4 (OpenCV 4.14)** - image processing, with native runtimes for every platform
* **System.Text.Json** - project files and data set annotations
* **xUnit** - tests; **GitHub Actions** - continuous integration

## Architecture

* `VisionNodes.Core` knows nothing about the UI: the graph model, the nodes, the evaluator, batch runs, data sets and
  the Python export. A pipeline saved by the editor can run anywhere the engine runs.
* Nodes are plain classes described by attributes (`[Node]`, `[Param]`); the palette, the parameter panel and the help
  are built from them by reflection.
* The graph is evaluated in topological order with a per-node cache keyed by parameter versions; independent branches
  run in parallel, and every evaluation works on a snapshot, so the editor stays responsive.
* Batch runs are a producer - consumer pipeline (`Parallel.ForEachAsync`, bounded `Channel`s), with native memory
  (`Mat`) disposed deterministically.

## Repository overview

```text
VisionNodes/
├── VisionNodes.App/          Avalonia application: windows, view models, editor, preview
│   ├── Assets/Branding/      Logo and application icon
│   ├── Controls/             Custom controls (image viewer, port dots, sparkline, timeline)
│   ├── Services/             Dialogs, clipboard, recent projects
│   ├── ViewModels/           Editor, nodes, parameters, batch, profile, help
│   └── Views/                Windows and panels (XAML)
├── VisionNodes.Core/         Engine, no UI dependencies
│   ├── Algorithms/           Own algorithms where OpenCV has none
│   ├── Batch/                Batch runs, CSV files, data set writer
│   ├── Evaluation/           Evaluator, cache, background sessions
│   ├── Export/Python/        Python script generator
│   ├── Groups/               Groups and their flattening before evaluation
│   ├── Help/                 Help pages (Markdown, compiled in)
│   ├── Model/                Graph, nodes, ports, connections
│   ├── Nodes/                All node types, by category
│   ├── Serialization/        Project files
│   └── Templates/            Built-in and user templates
└── VisionNodes.Core.Tests/   Tests of the engine, nodes, batch runs and Python export
```

## Known limitations

* No installer or packaged release yet - the app is built from source.
* No command-line runner yet: batch runs start from the app (the exported Python script can run without it).
* Experimental nodes (Python, Camera) work, but may cause problems - their help pages say which. With a heavy graph the camera's live preview stutters; a lower frame rate keeps the editor responsive.

## Roadmap

* [ ] Manual correction of the annotations before they are written (remove / add boxes)
* [ ] Example projects and screenshots in this README
* [ ] Releases with installers for Windows, macOS and Linux (self-contained, with the license and third-party notices)

### Under consideration

* Command-line runner for saved projects (batch runs without the UI)
* A node running ONNX models (e.g. a YOLO model trained on a data set from VisionNodes)
* Measuring a pipeline against ground truth (precision / recall / IoU) and parameter sweeps

## Third-party software

VisionNodes is built on open-source components - Avalonia, OpenCV (through OpenCvSharp), FFmpeg, SkiaSharp,
Nodify and others. Their licenses and copyright notices are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), with the full license texts in [`licenses/`](licenses).

## Author

Created and maintained by **Bartosz Zięba**.

## License

This project is source-available under the [PolyForm Strict License 1.0.0](LICENSE.md).

The source code is publicly available for review, educational purposes, testing, and portfolio evaluation.
Modification, redistribution, creation of derivative works, and commercial use are not permitted.
For any other use - including commercial licensing - please contact the author.

The third-party components keep their own licenses (see [Third-party software](#third-party-software)); nothing in
this license restricts the rights those licenses give you.
