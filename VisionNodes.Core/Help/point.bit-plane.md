# Bit plane

Shows one bit of every pixel's 8-bit value as a mask: white where the bit is 1.

## How it works
An 8-bit value is a sum of bits worth 128, 64, 32, 16, 8, 4, 2 and 1 (bits 7..0). The node keeps only bit **Bit** (value AND 2^Bit) and makes a mask of where it is set.

- **Bit 7** (worth 128): white for every value from 128 up - a threshold at 128.
- **Bits 6..4**: still the coarse structure of the image.
- **Bits 3..0**: mostly noise - fine changes that the eye hardly sees.

## Tips
- Comparing the planes shows how much of the "information" sits in the high bits - the idea behind dropping low bits in compression.
- Hiding data in bit 0 (steganography) leaves the image looking the same; bit plane 0 reveals it.

## OpenCV
- [bitwise_and, compare](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
