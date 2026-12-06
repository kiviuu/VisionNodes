# Draw mask

A mask painted by hand, right on the image in the preview: white where you paint, black elsewhere. For what no threshold finds - a scratch to inpaint, a cable or a date stamp to remove, the one region you want to measure, or the parts a segmentation missed.

## How to paint
Select the node and keep **Pick** on (above the preview): the preview shows the node's input image with the mask over it in orange.

- **Drag**: paint. **Ctrl+drag** (Cmd on macOS): erase.
- The circle under the mouse is the brush: **Brush radius** in image pixels. Zoom in (mouse wheel) for fine work - the brush stays the same size on the IMAGE.
- **Middle or right drag** pans, as everywhere in the preview.
- Every stroke is one step: **Ctrl+Z** takes the last one back. The reset arrow of **Strokes** clears everything.
- **Invert**: white everywhere except where painted - paint what to keep out instead of what to take.

The strokes are stored as lines, not as pixels (`+8: 10,20 12,24; -4: 40,40` - paint or erase, the radius, the points), so the project stays small and the exported Python script draws exactly the same mask with OpenCV's `line` and `circle`.

```
Load image -> Draw mask (paint over the scratches) -> Inpaint (Mask)
Load image -----------------------------------------> Inpaint (Image)
```

## Tips
- The mask is drawn in the pixel coordinates of the image it was painted on. In a batch run every image gets the same mask - right for a fixed camera (a timestamp, a logo, a dead region of the sensor), wrong for photos of different subjects.
- Combine it with an automatic mask: **Mask logic** Or adds what you painted to a threshold's result, AndNot cuts it out.
- Painting on a mask (a Threshold's result as the Image) works too: you see what is already white and fix it.

## OpenCV
- [line, circle](https://docs.opencv.org/4.x/d6/d6e/group__imgproc__draw.html)
