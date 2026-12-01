# Log transform

Takes the logarithm of every pixel: dark values are spread far apart, bright values pressed together. **Exponential** does the opposite.

## How it works
- **Log**: out = c x ln(1 + in)
- **Exponential**: out = e ^ (in / c) - 1 (the inverse of Log)

c = 255 / ln(256), so that 0 stays 0 and 255 stays 255. The "1 +" avoids ln(0), which does not exist.

With Log, the darkest 16 gray levels (0..15) already take half of the output range (0..127): detail hidden in the shadows becomes visible.

## Tips
- The classic use: showing a Fourier spectrum or any image with a huge range of values, where a few very bright points would otherwise hide everything else.
- Log followed by Exponential gives the original image back - roughly: bright values that Log squeezed together cannot be told apart any more.

## OpenCV
- [LUT](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
