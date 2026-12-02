# Pad

Adds a border around the image.

## Modes
- **Margins**: Top, Bottom, Left, Right pixels.
- **Square**: the shorter side is padded on both ends until the image is square - before resizing for a network, so that nothing is stretched.
- **To size**: padded (centred) to at least Width x Height; a larger side stays as it is.

## Fill
- **Black / White**: a constant colour - a mask stays a mask. **Replicate** repeats the edge, **Reflect** mirrors the image, **Wrap** continues with the opposite side.

## Tips
- [OpenCV: copyMakeBorder](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
