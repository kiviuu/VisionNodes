# Invert

The negative: every value v becomes 255 - v. On a mask this is NOT: background and objects swap.

## Tips
- Dark objects on a light background: invert, so that the objects are white (thresholding nodes also have their own Invert option).
- Inverting a mask turns its holes into objects (together with the background around the objects).

## OpenCV
- [bitwise_not](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
