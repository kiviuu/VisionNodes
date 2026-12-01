# Brightness / contrast

Changes every pixel by the same straight line: **Contrast** is its slope, **Brightness** shifts it up or down.

## How it works
out = Contrast x (in - 128) + 128 + Brightness

- The line turns around middle gray (128): with more contrast, values above 128 get brighter and values below get darker; 128 itself stays.
- Results below 0 become 0, above 255 become 255 (saturation) - detail there is lost for good.
- A colour image: the same line on every channel.

## Tips
- Contrast 1 and Brightness 0 change nothing. Contrast 0 makes the whole image gray 128 (+ Brightness).
- Look at a Histogram plot: contrast spreads or squeezes the histogram, brightness slides it.
- For an automatic stretch to the full range use Histogram adjust > Normalize; for a non-linear change use Gamma correction or Tone curve.

## OpenCV
- [Mat::convertTo](https://docs.opencv.org/4.x/d3/d63/classcv_1_1Mat.html)
- [Tutorial: changing the contrast and brightness of an image](https://docs.opencv.org/4.x/d3/dc1/tutorial_basic_linear_transform.html)
