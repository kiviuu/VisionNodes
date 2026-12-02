# Flip / rotate 90

Mirrors the image or turns it by 90 or 180 degrees. Exact: no interpolation, every pixel is moved as it is - the classic data augmentation.

## Operations
- **Flip horizontal / vertical**: mirror left-right / top-bottom.
- **Rotate 90 clockwise / counter-clockwise**: width and height swap. **Rotate 180** = both flips.
- **Transpose**: rows become columns (mirror at the diagonal).

## Tips
- For other angles use **Rotate**.
- [OpenCV: flip, rotate](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
