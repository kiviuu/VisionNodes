# Camera

**Not available at the moment.** The Camera node cannot be added: its live preview is not fluent enough yet. Projects that already contain one still open and work. To work with recordings, use the **Video** node.

A live camera picture as the source of the pipeline. The editor recomputes the whole graph for every new frame, so you can tune thresholds, colour ranges or filters on a real scene and see the effect at once.

## Parameters
- **Camera**: which camera - 0 is the first one (usually the built-in camera), 1 the second...
- **Width / Height**: the wished resolution; 0 = the camera's default. The camera may pick the nearest size it supports.
- **Live**: recompute the pipeline for every new frame. Off: the last frame stays - a still picture to work on (switching Live off and on takes a new one).

## Output
- **Image**: the newest frame (colour).

## How it works
- The camera is read on its own thread all the time, and the graph always gets the NEWEST frame - not an old one waiting in the driver's queue.
- The next frame is taken when the previous result is shown (at most about 30 per second). A heavy graph simply shows fewer frames per second instead of falling behind.
- The camera is released a few seconds after nobody shows it live any more, and when the app closes.

## Tips
- A camera can be used by one application at a time: close video calls first.
- When the camera fails, the node says which other cameras DO open (it tries cameras 0-4 for a moment; on Linux it lists /dev/video*) and where the system's camera permission is: Windows Settings > Privacy & security > Camera ("Let desktop apps access your camera"), macOS System Settings > Privacy & Security > Camera, on Linux the 'video' group. Fix the cause and switch Live off and on to try again.
- A batch run cannot use a camera. Record a video and use the **Video** node to process its frames.
- The Python export of a graph with a camera runs live too: it shows the result in a window (Esc or q quits).
- [OpenCV: VideoCapture](https://docs.opencv.org/4.x/d8/dfe/classcv_1_1VideoCapture.html)
