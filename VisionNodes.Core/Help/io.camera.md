# Camera

> [!WARNING]
> **Experimental.** This node may cause problems: every frame recomputes the whole graph, so with a heavy graph the preview stutters and the editor reacts slowly. Lower the **Frame rate** (or set it to 0) when that happens. To work with recordings, the **Video** node is the reliable way.

A live camera picture as the source of the pipeline. The editor recomputes the whole graph for every new frame, so you can tune thresholds, colour ranges or filters on a real scene and see the effect at once.

## Parameters
- **Camera**: which camera - 0 is the first one (usually the built-in camera), 1 the second...
- **Width / Height**: the wished resolution; 0 = the camera's default. The camera may pick the nearest size it supports.
- **Live**: recompute the pipeline for every new frame. Off: the last frame stays - a still picture to work on (switching Live off and on takes a new one).
- **Frame rate**: the most frames per second the preview takes - 0, 5, 10 ... 30, default 20. Lower it when a heavy graph makes the editor sluggish: between the frames the editor has time for your clicks. 0 = only one frame, like Live off.

## Output
- **Image**: the newest frame (colour).

## How it works
- The camera is read on its own thread all the time, and the graph always gets the NEWEST frame - not an old one waiting in the driver's queue.
- The next frame is taken when the previous result is shown, at most **Frame rate** times a second. A heavy graph simply shows fewer frames per second instead of falling behind.
- The camera is released a few seconds after nobody shows it live any more, and when the app closes.

## Tips
- A camera can be used by one application at a time: close video calls first.
- When the camera fails, the node says which other cameras DO open (it tries cameras 0-4 for a moment; on Linux it lists /dev/video*) and where the system's camera permission is: Windows Settings > Privacy & security > Camera ("Let desktop apps access your camera"), macOS System Settings > Privacy & Security > Camera, on Linux the 'video' group. Fix the cause and switch Live off and on to try again.
- A batch run cannot use a camera. Record a video and use the **Video** node to process its frames.
- The Python export of a graph with a camera runs live too: it shows the result in a window (Esc or q quits), at most `--fps` frames per second (the node's Frame rate by default; `--fps 0` shows one frame).
- [OpenCV: VideoCapture](https://docs.opencv.org/4.x/d8/dfe/classcv_1_1VideoCapture.html)
