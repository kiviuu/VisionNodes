# Histogram adjust

Improves contrast with the help of the histogram - how often every gray level occurs.

## How it works
- **Normalize**: a linear stretch. The darkest pixel becomes Low, the brightest High, the rest proportionally in between. The shape of the histogram stays, it is only spread out.
- **Equalize**: remaps the gray levels so that all of them are used about equally often (the cumulative histogram becomes a straight line). A strong contrast boost - but noise in flat areas is amplified too.
- **Clahe**: equalization done separately in a grid of **Tiles** x Tiles, so that local contrast improves everywhere. **Clip limit** caps how much the contrast may grow, which keeps the noise down; the tiles are blended smoothly.

## Tips
- Compare a Histogram plot before and after.
- A single very dark and a single very bright pixel make Normalize useless (the range is already full); Equalize and CLAHE do not care.
- CLAHE is the usual choice for microscopy and medical images with uneven illumination.

## OpenCV
- [equalizeHist, createCLAHE](https://docs.opencv.org/4.x/d6/dc7/group__imgproc__hist.html)
- [normalize](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: histogram equalization](https://docs.opencv.org/4.x/d5/daf/tutorial_py_histogram_equalization.html)
