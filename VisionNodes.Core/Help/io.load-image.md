# Load image

Reads one image file and outputs it unchanged. Usually the first node of a pipeline.

## How it works
The file is read by .NET and decoded by OpenCV in memory, so paths with any characters (Polish letters too) work. Gray images stay single-channel, colour images become 8-bit BGR, 16-bit images are reduced to 8 bits and transparency is dropped.

## Tips
- **16-bit images** (microscopy, thermal cameras, scientific TIFF / PNG) are turned into 8 bits by stretching each image between its darkest and brightest 0.5 % of values - a dark fluorescence image keeps all its detail instead of becoming nearly black. The **16-bit images** parameter can also use the full range or OpenCV's plain division by 256 (which keeps images comparable to each other). 8-bit images are read as they are.
- **File > Open image...** loads a file into this node.
- Changed the image in another program? It is read again as soon as you come back to the VisionNodes window (or change any parameter).
- Paths are saved relative to the project file, so a project folder can be moved together with its images.
- For many images use **Image folder**: it previews one image and a batch run processes all of them.

## OpenCV
- [Image file reading and writing (imdecode)](https://docs.opencv.org/4.x/d4/da8/group__imgcodecs.html)
