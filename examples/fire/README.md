# Example: detecting fire and smoke with YOLO

Train your own YOLO models on real pictures of fire and smoke - a detector (boxes), a classifier (fire / smoke /
none per picture) - and score them, all inside VisionNodes.

<p align="center">
  <img src="fire-docs-images/single-output.png" alt="A night-time surveillance picture with a small fire in a box labelled fire 84%" />
  <br />
  <em>A detector trained in the app (YOLO11s, 3416 pictures, 100 epochs) on a picture it has never seen.</em>
</p>

The data: 1200 + 200 pictures from **D-Fire** (public domain, CC0) - surveillance cameras, drones and photos from the
web, with hand-made boxes for fire and smoke. **The pictures are not in the repository** (about 200 MB): a script
takes them from the D-Fire download. Source, license and what the script changes: [DATA-LICENSE.md](DATA-LICENSE.md).

> [!WARNING]
> The YOLO nodes and model training are **experimental** (see their help pages). Training needs Ultralytics in your
> own Python: `pip install ultralytics` (it brings PyTorch, a few GB).

## Get the data

1. Download **D-Fire.zip** (about 3 GB) from https://github.com/gaia-solutions-on-demand/DFireDataset (the link
   "D-Fire dataset (only images and labels)").
2. In this folder:

```
pip install numpy opencv-python
python prepare_data.py path/to/D-Fire.zip
```

It writes `data/` (takes about 20 seconds; the zip does not have to be unpacked):

```
data/train/images/WEB01234.jpg       1200 pictures for training: 300 each with fire, smoke, both, neither
data/train/truth/WEB01234_fire.png   their fire boxes, smoke boxes and both, as label maps
data/test/...                        200 more pictures the model never sees, for an honest score
data/selection.csv                   which D-Fire file each picture is
```

More pictures make better models (and longer trainings): `--train 3416 --test 756` is the most a balanced choice
allows - D-Fire's train split has only 854 pictures with fire alone (delete `data/` and `dataset/` before: neither
the script nor the batch run removes old files). `--seed 2` takes another choice.

## Open it

**File > Open project...** and choose `fire.vnproj` in this folder. The paths in the project are relative, so the
folder can be moved or copied anywhere.

| Frame | Nodes | What happens |
| --- | --- | --- |
| 1. Pictures and their labels | Image folder, Ground truth x 3 | The pictures of `data/train/images` and their boxes: fire, smoke, and both together. |
| 2. Training data set | Dataset | Writes the pictures and boxes as a YOLO data set (`dataset/`, 80 % train / 20 % val); its Preview shows the boxes. |
| 3. Detector | YOLO detector, Output, Evaluate segmentation | The trained model on the same picture, its boxes compared with the true ones. |
| 4. Classifier | YOLO classifier | The trained classifier: one class for the whole picture. |

The YOLO nodes are **red until a model is trained** ("No model selected") - that is expected: the next steps fill
them.

## 1. Train a detector

1. **Batch > Run on image folder...** (Ctrl+B): writes `dataset/` - 960 training and 240 validation pictures (with
   `--train 3416`: 2733 and 683).
2. Right-click the **Dataset** node > **Train model...**. Good settings:

   | | On the processor | With a graphics card (CUDA) |
   | --- | --- | --- |
   | Model | **n** | **s** |
   | Epochs / Patience | **30** / 20 | **100** / **30** |
   | Image size | 640 | 640 |
   | Batch | 16 | **-1** (as many as the card's memory allows) |
   | Time | roughly 1 - 3 minutes per epoch with 960 pictures | 10 - 50 times faster |

   The window says under Python whether PyTorch uses the graphics card. With an NVIDIA card and a PyTorch for the
   processor only, **Install PyTorch for NVIDIA** there fixes it.
3. Watch **mAP50** grow epoch by epoch; the hints under the progress say when the model stops improving or starts
   learning the training pictures by heart. After the last epoch Ultralytics checks the best weights once more: the
   top row of the table (**best**) - the model you get.

   <p align="center">
     <img src="fire-docs-images/training-window.png" width="70%" alt="The training window: data set, PyTorch on an RTX 2080, settings, the table of epochs and the log" />
     <br />
     <em>YOLO11s on 3416 pictures, 100 epochs on an RTX 2080: mAP50 0.705, mAP50-95 0.381 (fire 0.687, smoke 0.722).</em>
   </p>

   For D-Fire, mAP50 of about 0.5 - 0.7 is a good result for a small model; the D-Fire authors reached about 0.7
   with far more pictures. Small, distant fires and thin smoke are the hard part.
4. **Use in graph**: the model goes into the YOLO detector of frame 3 - its Overlay shows the boxes, Evaluate
   segmentation the precision, recall and F1 on the picture.

   ![The detector's boxes on a picture in the editor, the Evaluate segmentation node with F1 1 and IoU 0.82](fire-docs-images/detector-and-evaluation.png)

## 2. Score it on pictures it has never seen

The training pictures are what the model learned from - its score on them is too good. For an honest one:

1. Set the **Image folder**'s Folder to `data/test/images` and the three **Ground truth** nodes' Folder to
   `data/test/truth`.
2. **Bypass the Dataset node** (select it, press M): otherwise the next batch run adds the test pictures to the
   training data set.
3. Set the **Output** node's Folder (e.g. `results`) and run the batch: `results/` gets every picture with its
   boxes, `measurements.csv` the precision, recall and F1 of every picture.
4. Or **Batch > Parameter sweep...**: try **Confidence** 0.1 - 0.6 on the YOLO detector against Evaluate
   segmentation's F1 and keep the best.

Evaluate segmentation compares boxes of ANY class (frame 1's `_all` label maps): a fire box found as smoke still
counts as found. For one class: set the YOLO detector's **Only classes** to `fire` and its Ground truth's File name
to `{name}_fire.png`.

## 3. Train a classifier

1. Set the Dataset node's **Format** to **Classification**. Its Preview now says the class of the picture: the class
   whose boxes cover the most pixels, or **none** (the Background class) when there are none. Smoke usually covers
   more than fire: most pictures with both become `smoke`. For fire / no fire only, disconnect the smoke input.
2. Run the batch again (into a new Folder, e.g. `dataset-classes`), then **Train model...**: classification takes
   **Image size 224** and is much faster than detection.
3. **Use in graph** puts the model into the YOLO classifier of frame 4: its Overlay says e.g. "fire 92%", its Class
   output is a column of measurements.csv in a batch run.

## Things to try

* **Preview #** on the Image folder: browse the pictures. Small, distant fires and thin smoke are the hard ones.
* **Augmentation** on the Dataset node (Aug: copies 1 - 2): more training examples from the same pictures. Keep
  **Aug: hue** at 0 - fire turned blue is no fire any more.
* **Review annotations...** on the Dataset node: look through D-Fire's boxes and correct what you disagree with
  before training.
* **More data**: `python prepare_data.py D-Fire.zip --train 3416 --test 756` (delete `data/` and `dataset/` first) -
  usually the surest way to a better model.
* **A larger model** (m) once s stops improving - on a graphics card; check the hints after training.
