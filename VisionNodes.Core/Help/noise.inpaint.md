# Inpaint

Fills the white pixels of the **Mask** from their surroundings, as if they had never been there: scratches and dust on a scanned photo, a date stamp or a watermark, power lines, a removed object. Every other pixel stays exactly as it was.

## How it works
The **Mask** says what to fill: white = damaged / unwanted, black = keep. It must have the image's size.

- **Telea** (fast marching): starts at the edge of the hole and works inwards; each new pixel is a weighted average of the known pixels within **Radius**, closer ones and ones along the same edge counting more.
- **Navier-Stokes**: treats the brightness like a fluid and carries the edges (lines of equal brightness) that run into the hole on through it. Close to Telea; a line crossing the hole tends to stay straighter.
- **FSR fast / FSR best** (frequency selective reconstruction, OpenCV's extra module xphoto): rebuilds the hole block by block from the frequencies - the waves - of the known pixels around it, so a texture (grass, fabric, a brick wall) continues into the hole instead of being smeared. **Radius** is not used. Fast takes about a second for a 0.2 megapixel image, Best 10-20 seconds, minutes for a photo.

Both Telea and Navier-Stokes blur a large hole: they only have its edge to go on. That is fine for thin damage (a few pixels wide); for a big hole in a texture use FSR.

```
Load image -> Threshold (bright scratches) -> Morphology: Dilate (radius 1-2) -> Inpaint (Mask)
Load image ---------------------------------------------------------------> Inpaint (Image)
```

## Tips
- **Grow the mask a little** (Morphology, Dilate by 1-2 pixels): a thresholded mask usually misses the soft edge of a scratch or a letter, and that left-over halo is copied into the hole.
- Where the mask comes from: **Threshold** for bright or dark damage, **Color threshold** for a coloured stamp, **Background subtraction** (Video / Camera: Moving objects) to remove passers-by, or a mask painted in another program and loaded with **Load image**.
- While adjusting the graph keep FSR on Fast (or use Telea), switch to Best for the final batch run.
- A colour image is filled in colour; transparency (BGRA) is dropped. A mask as the Image gives a gray result.
- The exported Python script needs opencv-contrib-python for FSR (the xphoto module); Telea and Navier-Stokes work with plain opencv-python.

## OpenCV
- [inpaint (Telea, Navier-Stokes)](https://docs.opencv.org/4.x/d7/d8b/group__photo__inpaint.html)
- [Tutorial: image inpainting](https://docs.opencv.org/4.x/df/d3d/tutorial_py_inpainting.html)
- FSR: `cv::xphoto::inpaint` with `INPAINT_FSR_FAST` / `INPAINT_FSR_BEST` (opencv_contrib, module xphoto)
