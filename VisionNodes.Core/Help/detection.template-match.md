# Template matching

Finds where a small template image appears in a larger image; every match above **Threshold** gets a rectangle.

## How it works
The template slides over every position of the image and each position gets a score:
- **Correlation** (normalized correlation coefficient): 1 = the same pattern; changes of brightness and contrast do not matter.
- **SquaredDifference** (normalized, shown as 1 - difference): 1 = the same pixel values.

**Score map** shows all scores as an image (bright = good match); it is smaller than the image by the template size. **Best score** is the highest one. Several matches are found by taking the best position and blanking its surroundings, up to **Max matches**.

```
Load image (scene) ----------------------> Template matching (Image)
Load image (template, cut from a photo) -> Template matching (Template)
```

## Tips
- The template must have the same scale and rotation as the object in the image - template matching does not adapt to them.
- Threshold 0.8-0.9 for Correlation is a good start; check the Best score on the node.
- A gray and a colour input are compared in colour (the gray one is converted).

## OpenCV
- [matchTemplate](https://docs.opencv.org/4.x/df/dfb/group__imgproc__object.html)
- [Tutorial: template matching](https://docs.opencv.org/4.x/d4/dc6/tutorial_py_template_matching.html)
