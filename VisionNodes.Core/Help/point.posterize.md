# Posterize

Reduces how many different values every channel may have: smooth gradients become flat steps, like a poster printed with few inks.

## How it works
The range 0..255 is cut into **Levels** equally wide bands, and every pixel gets the value of its band, spread evenly from 0 to 255. With 4 levels:

```
0..63 -> 0     64..127 -> 85     128..191 -> 170     192..255 -> 255
```

This is quantization: the same thing that happens, more finely, when a camera stores a measurement in 8 bits (256 levels).

## Tips
- Levels 2 is a threshold at 128.
- On a colour image each channel is posterized separately: 4 levels give at most 4 x 4 x 4 = 64 colours.
- To group colours by the image's own content instead of fixed bands, use K-means clustering (its Posterized output).

## OpenCV
- [LUT](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
