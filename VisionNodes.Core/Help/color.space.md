# Color space

Converts a colour image between OpenCV's BGR order and another colour space - or back.

## How it works
- **Hsv**: hue (which colour), saturation (how pure), value (how bright). In 8-bit images OpenCV stores hue as degrees / 2, so it goes from 0 to 179: red 0, yellow 30, green 60, cyan 90, blue 120, magenta 150.
- **Hls**: hue, lightness, saturation - like HSV with a different brightness axis.
- **Lab**: L = lightness (0..255), a = green..red, b = blue..yellow (both centred at 128). Distances in Lab are close to how different colours LOOK.
- **YCrCb**: Y = luma (almost the gray image), Cr and Cb = colour differences - the space of JPEG.
- **Rgb**: the same colours with red and blue swapped.

**Direction** ToSpace converts from BGR; BackToBgr converts a (modified) image back for viewing and saving.

## Tips
- The preview shows the three channels as if they were B, G, R, so an HSV image looks oddly coloured: that is expected. Use **Split channels** to look at each channel as gray.
- Segmenting by colour is much easier in HSV or Lab than in BGR: see **Color threshold**.
- A gray input is treated as a colour image with three equal channels.

## OpenCV
- [cvtColor](https://docs.opencv.org/4.x/d8/d01/group__imgproc__color__conversions.html)
- [Tutorial: changing colour spaces](https://docs.opencv.org/4.x/df/d9d/tutorial_py_colorspaces.html)
