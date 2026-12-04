# Video

Frames of a video file as the source of the pipeline. The editor shows one frame; a batch run processes every n-th frame - e.g. to turn recordings into a training data set.

## Parameters
- **File**: the video (MP4, AVI, MOV, MKV, WebM...). You can also drop a video file on the canvas.
- **Every n-th frame**: 1 = all frames; 25 = about one per second of a 25 fps video. Neighbouring frames are nearly identical - a step keeps a data set varied.
- **First frame / Last frame**: the part of the video a batch run processes (Last 0 = to the end).
- **Preview frame**: which frame the editor shows (0 = the first).

## Outputs
- **Image**: the frame (colour).
- **Frame** and **Time (s)**: its number and time. In a batch run they become columns of measurements.csv.

## Batch run
- The video is read once, from start to end, and the frames are processed in parallel - much faster than looking up each frame.
- {name} in the Output node's file name is the video's name with the frame number (clip_0120); {frame} is the number alone.
- A **video format** on the Output node (Batch: format) writes the results as one film instead of an image per frame - at the real speed unless the Output node's Batch: frame rate says otherwise.

## Tips
- The number of frames comes from the video file; for a few formats it is an estimate. A batch run stops at the real end; frames past it are reported as failed.
- [OpenCV: VideoCapture](https://docs.opencv.org/4.x/d8/dfe/classcv_1_1VideoCapture.html)
