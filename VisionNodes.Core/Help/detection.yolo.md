# YOLO detector

> [!WARNING]
> **Experimental.** Not yet tested with many real models: results and speed (the model runs on the processor) depend on the model and its export, and the node may still change in later versions. Check what it finds - e.g. with Ground truth + Evaluate segmentation - before relying on it.

Finds objects with a YOLO model: a trained neural network saved as an ONNX file. Every object it finds gets a box, a class (fire, smoke, cell...) and a confidence.

## How it works
The picture is scaled to the model's input size (e.g. 640 x 640) without distortion - the rest is filled with grey, as in training - and the model gives thousands of candidate boxes, each with a score per class. Candidates below **Confidence** are dropped; of boxes of one class that overlap more than **Overlap** (intersection over union) only the most confident one stays (non-maximum suppression).

- **Overlay**: the picture with every box and its class and confidence ("fire 87%"), one colour per class - the colours of the Dataset node's preview.
- **Objects**: the boxes as labels (1 = the most confident). Connect them to **Evaluate segmentation** (with a Ground truth) to score the model, to **Object features** to measure, or to a **Dataset** node to make new training data with it.
- **Count** and **Detections**: the number of objects and a table: class number, confidence, box (x, y, width, height in pixels).

Class names and the input size are read from the model file (models exported by Ultralytics carry them); the node shows the classes under its preview. **Only classes** keeps some of them: names or numbers, e.g. `fire` or `0, 2`.

```
Image folder -> YOLO detector -> Overlay -> Output
                              -> Objects -> Evaluate segmentation (Found)
Ground truth -> Objects ----------------> Evaluate segmentation (Truth)
```

## Which models
- Ultralytics YOLOv8, YOLO11 and YOLO26 / YOLOv10 (end-to-end) detection models exported to ONNX: `yolo export model=best.pt format=onnx opset=12`.
- A model trained in VisionNodes (**Train model...** in a Dataset node's menu) is exported this way and selected here automatically.
- A segmentation model works too - its boxes are used. For its masks use **YOLO segmentation**.
- A classification model: use the **YOLO classifier**. Pose and oriented-box models are not supported yet (the node says so).

## Tips
- The model runs on the processor (OpenCV DNN): a small model (n, s) takes tens of milliseconds per picture, a large one (l, x) much longer. For a batch run the pictures are processed in parallel.
- In a batch run without a model (or with a model file that is gone), this node fails on every picture: the batch window says so once, before the start. The rest of the graph still runs - e.g. a Dataset node writing the data set the model will be trained on.
- Too many false objects: raise Confidence. Two boxes on one object: lower Overlap.
- Confidence and Overlap can be found with a **Parameter sweep** (Batch menu) against a ground truth.

## OpenCV
- [Deep Neural Network module](https://docs.opencv.org/4.x/d2/d58/tutorial_table_of_content_dnn.html)
- [readNetFromONNX](https://docs.opencv.org/4.x/d6/d0f/group__dnn.html), [NMSBoxes](https://docs.opencv.org/4.x/d6/d0f/group__dnn.html)
- [Ultralytics: export to ONNX](https://docs.ultralytics.com/integrations/onnx/)
