# YOLO classifier

> [!WARNING]
> **Experimental.** Not yet tested with many real models: results and speed (the model runs on the processor) depend on the model and its export, and the node may still change in later versions. Check its answers - e.g. on pictures whose class you know - before relying on it.

Says what the WHOLE picture shows with a YOLO classification model (a trained neural network saved as an ONNX file): one class (fire, no_fire, defect, ok...) and how sure the model is. Unlike the YOLO detector it does not say where - only what.

## How it works
The picture is scaled so it covers the model's input (e.g. 224 x 224) without distortion and its middle is cut out, as Ultralytics does in training. The model gives one probability per class (together 1); the most likely class wins.

- **Overlay**: the picture with the class and its confidence in the top left corner ("fire 92%").
- **Class**: the class number (0 = the first class of the model). In a batch run a column of measurements.csv - e.g. to sort or count pictures by class.
- **Confidence**: how sure the model is (0..1).
- **Top classes**: a table of the most likely classes (at most 5): class number and confidence.

Class names and the input size are read from the model file (models exported by Ultralytics carry them); the node shows the classes under its preview.

```
Image folder -> YOLO classifier -> Overlay -> Output
                                -> Class, Confidence -> measurements.csv (batch run)
```

## Which models
- Ultralytics YOLOv8-cls and YOLO11-cls models exported to ONNX: `yolo export model=best.pt format=onnx opset=12`.
- A model trained in VisionNodes (**Train model...** of a Dataset node with Format: Classification) is exported this way and selected here automatically.
- Detection and segmentation models: use the **YOLO detector** or **YOLO segmentation** (the node says so).

## Tips
- The middle of the picture is what counts: a wide picture loses its left and right edges (as in training). An object at the very edge may be missed - then train and classify crops.
- In a batch run without a model (or with a model file that is gone), this node fails on every picture: the batch window says so once, before the start. The rest of the graph still runs - e.g. a Dataset node writing the data set the model will be trained on.
- A low Confidence (e.g. below 0.6 with two classes) means the model is unsure: such pictures are worth a look and, once labelled, good new training examples.
- Ultralytics resizes with a slightly different filter (PIL): the confidences here can differ from Ultralytics' own in the last digits.
- The model runs on the processor (OpenCV DNN); classification models are small (n: a few milliseconds per picture).

## OpenCV
- [Deep Neural Network module](https://docs.opencv.org/4.x/d2/d58/tutorial_table_of_content_dnn.html)
- [readNetFromONNX](https://docs.opencv.org/4.x/d6/d0f/group__dnn.html)
- [Ultralytics: classification](https://docs.ultralytics.com/tasks/classify/)
