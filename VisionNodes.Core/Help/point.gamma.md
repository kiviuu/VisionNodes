# Gamma correction

Brightens or darkens the mid-tones while black stays black and white stays white.

## How it works
out = 255 x (in / 255) ^ **Gamma**

The value is first scaled to 0..1, raised to the power and scaled back. 0 and 1 do not change under any power, so only the values in between move:
- **Gamma < 1** (e.g. 0.5): the curve bends up - dark and mid-tones get brighter, shadow detail appears.
- **Gamma > 1** (e.g. 2): the curve bends down - the image gets darker, bright detail gets more contrast.

The node computes the formula once for each of the 256 possible values and then looks the result up for every pixel (a lookup table).

## Tips
- Gamma 1 changes nothing. The slider is logarithmic: 0.5 and 2 are equally far from 1 and have opposite effects.
- Unlike Brightness, gamma never clips: no value runs into 0 or 255.

## OpenCV
- [LUT](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: gamma correction (end of the brightness / contrast tutorial)](https://docs.opencv.org/4.x/d3/dc1/tutorial_basic_linear_transform.html)
