# Tone curve (LUT)

Any point operation you can draw: you give a few points of the curve "input value -> output value", the node connects them with straight lines and applies the curve to every pixel.

## How it works
**Points** are pairs `in:out`, both 0..255, with the inputs growing from left to right, separated by commas or spaces:

```
0:0, 64:40, 192:215, 255:255      S-curve: more contrast (default)
0:255, 255:0                      negative
50:0, 200:255                     contrast stretch: 50..200 becomes 0..255
0:0, 99:0, 100:255, 150:255, 151:0  gray-level slicing: only 100..150 stays (white)
0:0, 128:255, 255:0               solarisation-like fold
```

Before the first point the curve stays at that point's output, after the last one likewise. The finished curve is a lookup table (LUT) of 256 values that OpenCV applies to every pixel - on a colour image to every channel.

## Tips
- Points that go up steeply increase contrast in that range, flat parts remove it.
- Two points with the same input are not allowed (a function has one output per input); for a jump, use neighbouring inputs like 99:0, 100:255.
- A wrongly typed point is reported on the node with what is wrong.

## OpenCV
- [LUT](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
