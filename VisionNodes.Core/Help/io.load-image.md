# Load image

Reads one image file and outputs it unchanged. Usually the first node of a pipeline.

## How it works
The file is read by .NET and decoded by OpenCV in memory, so paths with any characters (Polish letters too) work. Gray images stay single-channel, colour images become 8-bit BGR, 16-bit images are reduced to 8 bits and transparency is dropped.

## Tips
- **File > Open image...** loads a file into this node.
- Paths are saved relative to the project file, so a project folder can be moved together with its images.
- For many images use **Image folder**: it previews one image and a batch run processes all of them.

## OpenCV
- [Image file reading and writing (imdecode)](https://docs.opencv.org/4.x/d4/da8/group__imgcodecs.html)
