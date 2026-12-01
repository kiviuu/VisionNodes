# Morphology

Erosion, dilation and the operations built from them - on a binary mask or on a gray image.

## How it works
A structuring element (**Shape**, size 2 x **Radius** + 1) slides over the image:
- **Erode**: a pixel stays foreground only if the WHOLE element fits inside the object (minimum of the neighbourhood). Objects shrink, specks vanish.
- **Dilate**: a pixel becomes foreground if the element touches the object anywhere (maximum). Objects grow, small holes close.
- **Open** = erode, then dilate: removes specks and thin bridges, large shapes keep their size.
- **Close** = dilate, then erode: fills small holes and gaps.
- **Gradient** = dilate - erode: the outline of the objects.
- **TopHat** = image - opening: small bright details. **BlackHat** = closing - image: small dark details.

On a gray image erosion and dilation are the local minimum and maximum, so all of this also works on gray levels - for example TopHat removes an uneven background.

## Tips
- Clean a mask after thresholding: Open (specks), then Close (holes).
- **Iterations** repeats the operation; with a Rectangle, 3 iterations of radius 1 equal one of radius 3.
- Ellipse is usually the best shape: it treats every direction the same.

## OpenCV
- [morphologyEx, getStructuringElement](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: morphological transformations](https://docs.opencv.org/4.x/d9/d61/tutorial_py_morphological_ops.html)
