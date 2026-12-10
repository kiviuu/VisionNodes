# Settings

Tools > Settings holds the limits of VisionNodes: how much runs at the same time, and how much memory, time and disk Python code may take. **Their ranges follow your computer** - its logical processors, its memory and the free space on the drive with the temporary folder. The window shows the numbers it uses at the top, and under every limit its range and where that range comes from.

- Nothing changes until **Save**. Then the whole set applies at once, without a restart.
- A limit left at its **default** keeps following the computer: copy the settings to a bigger one and the default grows with it. A value you chose stays - but never outside the range of the computer it runs on (it is used as the nearest end of the range).
- **Default** next to a limit puts it back; **All to defaults** does it for every limit (both apply on Save).
- The settings are kept in `settings.json` in your settings folder (Windows: `%APPDATA%\VisionNodes`), together with the theme (View > Theme). Only the limits you changed are written. A damaged file means the defaults - the window then says so.

## Computing
- **Nodes computed at once in the editor**: independent branches of the graph are computed at the same time. OpenCV already uses several threads inside many nodes, so more is not always faster. The Profile tab changes it for the current session.
- **Images processed at once (batch, sweep)**: what the batch and sweep windows start with; each window can change it for its run. Every image in progress holds its intermediate results in memory - lower it when a batch of large images fills the memory.
- **ONNX models kept loaded**: YOLO models stay loaded for the next evaluation (loading takes up to a few seconds). Beyond this many, the one used longest ago is dropped.

## Python nodes
- **Python processes at once**: Python nodes computed at the same time, each in its own process. An idle process holds a few hundred MB and ends after two minutes without work.
- **Memory of one Python process**: a process that needs more is stopped, and its node shows the error. Every process may use this much - the window warns when all of them together could take most of the memory.
- **Time limit of one Python call**: longer code is stopped. Raise it for slow algorithms on large images.
- **Results of one Python call**: all images one call returns, together.
- **Temporary files of one Python call**: what the code may write into its temporary folder during one call.

**Check these Python limits** tries them out before you save: it starts one Python process with the limits as the window shows them and gives it a 2000 x 2000 colour image. It says how long Python took to start and to process the image, and - on Windows and macOS - how much memory it used of the limit. A memory limit too low for numpy, or a time limit too short for a usual image, shows up there and not in the middle of a batch run. It needs Python nodes set up (Tools > Python nodes).

A new Python limit applies to the processes started after Save: waiting processes end at once, a running one when its call ends.

Some limits are not settings on purpose: the ones that protect against hostile files and code (the size of a pack of Python nodes, of a model's input, the messages between VisionNodes and Python). Raising them would gain nothing a real pipeline needs.

## Work
- **Combinations in one parameter sweep**: a sweep with more is refused before it starts - a typo in a range (0.001 as the step) must not start days of work.
- **Autosave every**: how often a backup of unsaved changes is written. At most this much work is lost when the app ends unexpectedly.
