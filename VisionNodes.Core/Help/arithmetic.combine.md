# Arithmetic

Combines two images of the same size pixel by pixel.

## How it works
- **Add**: A + B. **Subtract**: A - B. **Difference**: |A - B|.
- **Multiply**: A x B / 255 - B works as a dimmer: 255 keeps A, 0 makes it black.
- **Blend**: (1 - Weight) x A + Weight x B - a cross-fade.
- **Minimum** / **Maximum**: the darker / the brighter pixel.

All results are saturated: values above 255 become 255 and below 0 become 0 (nothing wraps around). When one input is gray and the other colour, the gray one is converted to colour first and the result is colour.

## Tips
- Difference of two photos shows what changed: motion, or defects compared with a reference image.
- Subtracting a strongly blurred copy (Gaussian, large sigma) from the image removes an uneven background and keeps the details that are brighter than their surroundings.
- For masks use **Mask logic**: And / Or / Xor say what is meant.

## OpenCV
- [add, subtract, absdiff, multiply, addWeighted, min, max](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: arithmetic operations on images](https://docs.opencv.org/4.x/d0/d86/tutorial_py_image_arithmetics.html)
