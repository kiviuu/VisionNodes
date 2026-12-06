# YOLO segmentation

> [!WARNING]
> **Experimental.** Not yet tested with many real models: results and speed (the model runs on the processor) depend on the model and its export, and the node may still change in later versions. Check what it finds - e.g. with Ground truth + Evaluate segmentation - before relying on it.

Finds objects and their exact outlines with a YOLO segmentation model (an ONNX file). Every object gets a box, a class, a confidence - and a mask of its own pixels, so touching objects stay apart.

## How it works
Like the **YOLO detector**: the picture is scaled to the model's input size (grey bands fill the rest), candidates below **Confidence** are dropped, overlapping boxes of a class are merged (**Overlap**). A segmentation model also gives a set of small "prototype" pictures (usually 32 of a quarter of the input size) and for every object 32 weights: the object's mask is the weighted sum of the prototypes inside its box, scaled up to the picture - positive = the object.

- **Overlay**: the picture with every object tinted in its class colour, its box and "name 87%".
- **Objects**: the masks as labels (1 = the most confident; where objects overlap, the more confident one keeps the pixels). Ready for **Evaluate segmentation**, **Object features**, **Label overlay** or a **Dataset** node.
- **Mask**: all objects together (white).
- **Count** and **Detections**: the number of objects and a table: class, confidence, box and **Area** (the mask's pixel count).

```
Image folder -> YOLO segmentation -> Objects -> Evaluate segmentation (Found)
Ground truth -> Objects -------------------> Evaluate segmentation (Truth)
```

## Which models
- Ultralytics YOLOv8-seg, YOLO11-seg and end-to-end (YOLO26-seg) models exported to ONNX: `yolo export model=best.pt format=onnx opset=12`.
- A model trained in VisionNodes: **Train model...** in a Dataset node's menu, with the Dataset node's Shapes set to Polygons. **Use in graph** puts it here.
- A detection model has no masks: the node says so - use the **YOLO detector** for it. (The detector, in turn, also takes a segmentation model and uses its boxes.)

## Tips
- Mask edges are as fine as the prototypes (a quarter of the input size), scaled up smoothly: corners come out a little rounded. A larger input size (training's Image size) gives finer edges.
- In a batch run without a model (or with a model file that is gone), this node fails on every picture: the batch window says so once, before the start. The rest of the graph still runs - e.g. a Dataset node writing the data set the model will be trained on.
- The model runs on the processor (OpenCV DNN). Segmentation takes a bit longer than detection: every object's mask is computed.
- Confidence and Overlap can be tuned with a **Parameter sweep** against a ground truth (F1, IoU).

## OpenCV
- [Deep Neural Network module](https://docs.opencv.org/4.x/d2/d58/tutorial_table_of_content_dnn.html)
- [warpAffine](https://docs.opencv.org/4.x/da/d54/group__imgproc__transform.html) (scaling the masks), [NMSBoxes](https://docs.opencv.org/4.x/d6/d0f/group__dnn.html)
- [Ultralytics: instance segmentation](https://docs.ultralytics.com/tasks/segment/)
