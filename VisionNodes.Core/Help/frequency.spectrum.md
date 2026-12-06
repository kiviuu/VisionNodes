# FFT spectrum

Shows the image's Fourier spectrum: the image written as a sum of waves (stripes of every direction and spacing), and how strong each wave is. Smooth areas live near the centre, fine detail and edges far from it.

## How it works
The discrete Fourier transform (OpenCV's `dft`) of the gray image gives one complex number per pixel:
```
F(u, v) = sum over x, y of  f(x, y) * exp(-2 pi i (u x / M + v y / N))
```
- **Magnitude** `|F|`: how strong each frequency is. Centred: the zero frequency (the image's mean) is in the MIDDLE, low frequencies around it, the highest at the edges. A frequency at distance `d` from the centre is a stripe pattern with `d` periods across the image, perpendicular to the direction of the point.
- **Phase**: the angle of F, 0..2 pi shown as black..white - WHERE the waves are. It looks like noise, yet it carries the image's structure: swap the magnitudes of two photos and each still looks like its own phase.

**Logarithmic** shows `log(1 + |F|)`: the mean is usually thousands of times stronger than the rest. Without the logarithm the picture is scaled to the strongest frequency besides the mean (the centre is simply white) - and still only a few dots near the centre show: the strengths fall off that fast, which is why the logarithm is the usual view.

The spectrum has the image's size, so a point on it is a pixel coordinate - see the **Notch filter**.

## Tips
- Periodic noise (a raster, stripes, a screen pattern) shows up as bright, isolated dots away from the centre, always in pairs mirrored through the centre. Remove them with the **Notch filter**.
- A bright line through the centre comes from the image's edges: the transform treats the image as repeating, and the jump from the right edge to the left one is a sharp edge.
- A colour image is converted to gray for the spectrum; the filters work on every channel.

## OpenCV
- [dft](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: Fourier transform](https://docs.opencv.org/4.x/de/dbc/tutorial_py_fourier_transform.html)
