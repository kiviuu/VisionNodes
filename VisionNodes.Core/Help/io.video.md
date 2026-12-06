# Video

Frames of a video file as the source of the pipeline. The editor shows one frame; a batch run processes every n-th frame - e.g. to turn recordings into a training data set.

## Parameters
- **File**: the video (MP4, AVI, MOV, MKV, WebM...). You can also drop a video file on the canvas.
- **Every n-th frame**: 1 = all frames; 25 = about one per second of a 25 fps video. Neighbouring frames are nearly identical - a step keeps a data set varied.
- **First frame / Last frame**: the part of the video a batch run processes (Last 0 = to the end).
- **Preview frame**: which frame the editor shows (0 = the first).
- **Background**: background subtraction - **Mog2** or **Knn** (None = off). Fills the outputs Moving objects and Background.
- **History**: how many frames the background model remembers. More = a steadier background, slower to accept a change (a car that parks becomes background after about this many frames).
- **Threshold**: how different a pixel must be from the background to count as moving. Higher = less noise, small or faint objects lost. 0 = the method's default: MOG2 16, KNN 400 (different scales, so switch back to 0 when changing the method).
- **Shadows**: **Ignored** recognises shadows (darker, same colour) and leaves them out of the objects; **PartOfObjects** does not look for them (a little faster).
- **Warm-up frames**: the model first learns from this many frames before the previewed frame (editor) or before First frame (batch run).

## Outputs
- **Image**: the frame (colour).
- **Frame** and **Time (s)**: its number and time. In a batch run they become columns of measurements.csv.
- **Moving objects** (with Background on): a mask of what differs from the learned background - people, cars, smoke.
- **Background** (with Background on): what the model takes for the background at this frame - the scene without the moving objects.

## Background subtraction
The model LEARNS: every frame updates it, so it needs the frames in their order. That is why it lives in this node, which reads them, and not in a node of its own:
- **Editor**: the previewed frame is preceded by **Warm-up frames** frames the model learns from (read again when the frame or a setting changes). Without warm-up the first frame is all "moving" - the model has not seen the scene yet.
- **Batch run**: the model starts Warm-up frames before First frame and learns from EVERY frame - also those Every n-th frame skips - so it follows the scene's real time line. The frames are still processed in parallel; only the reading (with the model) is in order.
- The first batch frame therefore matches the editor's preview of that frame exactly; later ones have a longer history than a preview would.
- MOG2 (a mixture of Gaussians per pixel) copes well with slow light changes and swaying leaves; KNN (remembered samples per pixel) is often cleaner when only small parts move. Both need a STILL camera.
- Typical pipeline: Moving objects -> Morphology (opening against specks, closing to fill) -> Remove small objects -> Contours or Measure objects.

## Batch run
- The video is read once, from start to end, and the frames are processed in parallel - much faster than looking up each frame.
- {name} in the Output node's file name is the video's name with the frame number (clip_0120); {frame} is the number alone.
- A **video format** on the Output node (Batch: format) writes the results as one film instead of an image per frame - at the real speed unless the Output node's Batch: frame rate says otherwise.

## Tips
- The number of frames comes from the video file; for a few formats it is an estimate. A batch run stops at the real end; frames past it are reported as failed.
- [OpenCV: VideoCapture](https://docs.opencv.org/4.x/d8/dfe/classcv_1_1VideoCapture.html)
- [OpenCV: background subtraction tutorial](https://docs.opencv.org/4.x/d1/dc5/tutorial_background_subtraction.html)
