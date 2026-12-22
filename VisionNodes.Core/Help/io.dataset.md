# Dataset

Turns the pipeline into a training data set for object detection, segmentation (e.g. YOLO) or image classification. A batch run saves the image of every item into images/train or images/val and writes the objects as YOLO or COCO annotations of one or more classes - or, for classification, sorts the images into one folder per class. In the editor the node shows what will be written.

## Inputs
- **Image**: what is saved as the training image - usually the original image or video frame, not the mask.
- **One input per class** (named after it, see **Classes**): a label map - one label = one annotated object. A mask goes through **Connected components** first; **Filter objects** removes what should not be annotated (tiny specks, wrong shapes).
- Class inputs may stay unconnected: that class then gets no objects in this run (useful when one recording shows only fire, another only smoke). At least one class must be connected for a batch run.

## Outputs
- **Preview**: the image with exactly what the files get - the boxes (or outlines) and the class names, one colour per class. Check it before a long run. For classification it also says the class the image is filed under ("Class: fire").
- **Objects**: how many objects of all classes the image has; a column of measurements.csv in a batch run.

## Parameters
- **Folder**: the data set's folder. Created if missing.
- **Format**: **YOLO** (Ultralytics: one .txt per image plus data.yaml), **COCO** (one JSON file per split) or **Classification** (one folder per class, see below).
- **Background class** (Classification only): the class of images without any object, e.g. `no_fire`. Empty = such images are left out.
- **Shapes**: **Boxes** for object detection, **Polygons** (outlines) for instance segmentation. A polygon may leave the pixel outline by at most 1 px; holes are not written.
- **Classes**: the class names, separated by commas, e.g. `fire, smoke`. Each gets its own input. The class number in the files is its position (fire = 0, smoke = 1): add new classes at the END, so that earlier runs into the same folder keep their numbers. Removing a class removes the wire of its input.
- **Image format**: JPEG (quality 95) is the usual choice for photos and video frames.
- **Validation (%)**: the share of the images for images/val; the rest is for training. The split is exact (20 % of 30 images = 6) and never leaves a side empty.
- **Keep together**: consecutive images that always land in the same split. For video frames, set it to the frames of a few seconds: neighbouring frames are nearly identical, and one frame in train with its neighbour in val makes the validation results too optimistic.
- **Seed**: the same seed gives the same split; change it for a different random split.

## Augmentation
More training examples from the same pictures: every TRAINING image gets **Aug: copies** extra versions - turned, zoomed, shifted, mirrored, brighter or darker, more or less colourful, blurred, noisy. Each copy draws its own amount of every change, up to the maximum set here.
- **Validation images are never augmented**: validation must measure the model on real pictures.
- The objects move with the picture: the image and its labels are transformed together and the boxes / outlines are measured again on the copy - after a rotation the box still fits the object tightly.
- **Aug: min visible (%)**: an object pushed mostly out of the picture loses its annotation (a sliver of flame at the border is not a useful "fire" example).
- **Aug: hue** turns the colours. Keep it 0 when the colour defines the class - fire turned blue is no fire any more.
- The picture outside the original (after a turn or a shift) is black, never mirrored: a mirrored border would show copies of objects without annotations.
- Copies are called like the image plus _aug1, _aug2... (clip_0010_aug2.jpg). The same seed gives the same copies.
- A later run with fewer copies, or with the image moved to val, removes the old copies: a copy of a validation image never stays in train.

## Files
```
folder/images/train/clip_0010.jpg      folder/images/val/...
YOLO: folder/labels/train/clip_0010.txt   (class x_center y_center width height, 0..1)
      folder/data.yaml                    (train with: yolo detect train data=data.yaml)
COCO: folder/annotations/instances_train.json, instances_val.json
```
- The file names are the Output node's file names, so for a video they contain the frame number.
- An image without objects is saved too, with an empty .txt: a background example (it teaches the model what is NOT the class).

## Classification
A classifier says what the WHOLE picture shows ("fire" / "no fire"), not where. With **Format: Classification** the class inputs decide the class of every image:
- the class whose objects cover the most pixels (the lower class number on a tie) - a picture with a big flame and a bit of smoke is `fire`;
- an image without any object gets the **Background class** (or is left out when it is empty).

```
folder/train/fire/clip_0010.jpg     folder/train/background/clip_0011.jpg
folder/val/fire/...                 folder/val/background/...
```
- No annotation files: the folder names are the classes (train with: `yolo classify train data=folder`). Class names must be valid folder names, and the background class must not be one of them.
- **Shapes** does not matter here. Augmented copies go into the same class folder as their image.
- A later run that files an image under another class (or leaves it out) removes it - and its copies - from the old class folder.
- A classifier needs at least two classes with images: usually your class(es) plus the background class.

## Batch run
- Several runs into the same folder add to the data set - e.g. one run per video. An image of the same name is replaced, also when it moves to the other split (it is never left in both); COCO files are merged.
- The source images must not lie in the data set's own image folders (images/train, images/val; for classification the class folders): the run replaces files there, so it refuses to start. To label an existing data set again, write to another folder.
- The batch window shows how many images go to train and val before the run starts.
- A bypassed Dataset node is switched off: the run then only writes the Output node's results.
- Leave the Output node's **Batch: folder** empty to write ONLY the data set (no second copy of every image as a result); measurements.csv then goes into the data set's folder.

## Correcting the annotations
The pipeline finds most objects, but rarely all of them, and not only them. **Review annotations...** in the node's parameters (or in its right-click menu) opens every image the batch run would write, one by one, with the objects found in it - and you fix what is wrong. A batch run then writes the corrected annotations (also into the augmented copies).

- **Select** a box with a click; **drag** it to move it, drag one of its handles to resize it.
- **Remove** a box: Delete, the Remove button, or a right-click. A removed box stays dashed and crossed out - the same again brings it back.
- **Another class**: select the box and click a class (or press its number, 1-9).
- **Add** a box: drag on empty picture. It gets the class picked on the right.
- **Leave an image out** (E): a bad frame does not go into the data set at all.
- **Left / Right** go through the images. An image you leave counts as reviewed; **Only unreviewed** skips those, **Only with objects** skips images in which nothing was found.
- Every correction is stored in the project at once: closing the window loses nothing, and Ctrl+Z in the editor undoes it. The **Corrections** parameter shows how many there are; its reset arrow clears them all.
- Corrections follow the objects, not exact pixels: a corrected object is recognised again when the pipeline finds it at about the same place (overlap of at least half). After a bigger change of the pipeline, review again - an object it no longer finds has nothing to correct.
- The Python export applies them too: the script carries the corrections as data (per file name) and its command line writes the same corrected data set as the batch run - the same objects, the same left-out images.

## Training a model
> [!WARNING]
> **Experimental.** Training is tested with a stand-in for Ultralytics, not yet with many real runs: Ultralytics changes between versions, and long trainings, graphics cards and large data sets may bring problems. Keep the run folders: the weights (best.pt) can always be exported again.

**Train model...** in the node's right-click menu trains a YOLO model on the data set the batch run wrote - with Format Yolo a detection model when **Shapes** is Boxes, a segmentation model (outlines) when it is Polygons; with Format Classification a classification model - with [Ultralytics](https://docs.ultralytics.com/) in your own Python (Tools > Python nodes; install it with `pip install ultralytics`, which brings PyTorch: a few GB).
- **Settings**: the model size (n is fastest; l and x need a graphics card), epochs, image size (640; for classification 224), batch, patience (stop when it no longer improves), the device and the folder the runs go to (default: `models` next to the data set).
- **Advanced** (collapsed; Ultralytics' defaults - leave them unless you know why):
  - **Optimizer**: Automatic lets Ultralytics choose the optimizer AND its learning rate (AdamW for short trainings, SGD for long ones). Only with SGD or AdamW is **Learning rate** used (start values: SGD 0.01, AdamW 0.001). Too high: the numbers jump or get worse; too low: it learns slowly.
  - **Cosine learning rate**: the learning rate falls along a cosine curve instead of a straight line.
  - **Hue shift**: how far Ultralytics turns the colours of training pictures (0.015 = slightly). Set 0 when the colour defines the class (fire, ripe / unripe fruit).
  - **Mirror left-right**: the share of mirrored training pictures (0.5). Set 0 when left and right differ (text, arrows).
  - These change the training on top of the Dataset node's own Aug: copies.
- **Hints** under the progress put the epoch curves into words:
  - **overfitting** (already while it trains): the validation gets worse or stops improving while the training error keeps falling - the model learns the training pictures by heart. The best weights stay; more and more varied pictures, more Aug: copies or a smaller model help.
  - **not learning**: the training error hardly falls - check the annotations first.
  - at the end: **still improving** (more Epochs would help), **no improvement for many epochs** (more epochs will not help - better data will) or **stopped early** by Patience.
  - Rules of thumb on smoothed curves, said only after 8 epochs: a hint, not proof. results.png in the run's folder shows the same curves.
- **While it trains** the window shows the epoch, the validation numbers of every epoch (mAP50: how well the model finds the objects of the validation images, 0..1; for classification Top-1: the share of validation images classified right) and Ultralytics' log. The editor stays usable. **Stop** ends it - the best weights so far are kept and **Export weights** turns them into a model. Closing the window stops the training too.
- **At the end** the best weights are exported as ONNX (`best.onnx` in the run's folder). **Use in graph** puts the model into a **YOLO detector** (or **YOLO segmentation**, **YOLO classifier**) node - a new one below this node, fed the same picture, or the one already in the graph.
- **Before it starts** the window checks your Python: Ultralytics and the packages it trains with (PyTorch, OpenCV, matplotlib...). A package built for another NumPy version (the error "numpy.core.multiarray failed to import") is named there: **Fix** updates it with pip (you see and confirm the exact command first; pip's output goes to the log). Without Ultralytics, **Install** puts it into this Python (with PyTorch: a few GB).
- **PyTorch and the graphics card**: the window says what PyTorch trains on. On Windows pip installs PyTorch for the processor only - with an NVIDIA card the line turns orange ("... is not used") and **Install PyTorch for NVIDIA** replaces it by the CUDA build that fits the card's driver (CUDA 12.8 or 12.6, about 3 GB): pip uninstalls torch and torchvision and installs them again from PyTorch's own server (`https://download.pytorch.org/whl/cu126`); you see and confirm both commands first. A driver too old for these builds must be updated first (nvidia.com). By hand: as [pytorch.org](https://pytorch.org/get-started/locally/) says. Device: Automatic then uses the card.
- Training runs outside the Python nodes' sandbox (it needs the graphics card, and the first run downloads the pretrained weights from the internet). Of the data set's data.yaml only the class names are used: such a file can contain code that Ultralytics would run. A data.yaml from another program is refused - let the Dataset node write the data set. Ultralytics is licensed under AGPL-3.0; it is not part of VisionNodes - you install it yourself.

## Tips
- The Python export computes the Preview and the count like the app, and its command line writes the same data set as a batch run: `python pipeline.py photos --dataset dataset/` - the same train / val split, the same files. Augmented copies are marked "may differ" there (in tests they come out the same with the tested OpenCV version).
- [Ultralytics: dataset format](https://docs.ultralytics.com/datasets/detect/) - [COCO: data format](https://cocodataset.org/#format-data)
