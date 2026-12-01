# Color threshold

A mask of the pixels whose three channels all lie within the given ranges - "all red pixels", "all bright green pixels".

## How it works
The image is converted to **Space**, then every pixel is checked: channel 1 between its min and max, AND channel 2, AND channel 3. In HSV that means: a range of hues (which colour), a minimum saturation (not gray) and a minimum value (not too dark).

Hue is an angle, so red lies at both ends of the scale (around 0 and around 179). A **min above the max** on channel 1 wraps around: 170..10 selects 170-179 and 0-10.

## Typical HSV ranges (8-bit hue = degrees / 2)
- Red: 170..10, Yellow: 20..35, Green: 40..80, Blue: 100..130
- Saturation min 80 and value min 50 skip grayish and dark pixels.

## Tips
- Find the right values with **Color space** (HSV) and the pixel value under the cursor in the preview.
- Clean the mask afterwards: Median blur, Morphology Open, Remove small objects.
- In Lab, a narrow range of a and b selects a colour regardless of lightness (shadows).

## OpenCV
- [inRange](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: object tracking by colour](https://docs.opencv.org/4.x/df/d9d/tutorial_py_colorspaces.html)
