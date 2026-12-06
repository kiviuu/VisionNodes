# Notch filter

Removes periodic noise - a raster, scan lines, a screen or fabric pattern, interference stripes - by cutting its peaks out of the spectrum. The rest of the image stays almost untouched.

## How it works
Periodic noise is a few waves, so in the spectrum it is a few bright, isolated dots (always in pairs, mirrored through the centre). The filter puts a small high-pass "hole" of **Radius** at every chosen point and at its mirror image:
```
H(u, v) = product over the points k of  Hhp(D_k) * Hhp(D_-k)
```
D_k is the distance from point k, D_-k from its mirror. **Shape** and **Order** work as in the **Frequency filter**. The mirror is added automatically: a real image's spectrum is symmetric, and removing only one of the pair would leave a complex result.

**Points** holds the peaks as text `x,y; x,y` in spectrum pixels (the spectrum has the image's size) - clicked on the spectrum (below), editable by hand. With no point the filter changes nothing.

## Picking the peaks
With the node selected and **Pick** on, the preview shows the node's own **Spectrum** - not its input - with the removed spots in orange.
- A **plain click** on a bright dot removes only that one (and its mirror).
- **Shift+click** adds one more.
- **Ctrl+click** (Cmd+click on macOS) on an orange spot removes it again - click the spot you picked, not its mirror.

The spectrum shown is the one AFTER the filter, so a removed peak turns dark at once: you see what is left to click. Each click is one undo step. Zoom in with the wheel to hit small dots.

## Tips
- Turn Pick off to see the cleaned image (the node's Result) in the preview.
- Keep the radius just big enough to cover a peak: a larger hole also removes real detail of that frequency.
- **Butterworth** and **Gaussian** holes have soft edges that reach a little everywhere: with many points the image gets slightly darker (each point removes a fraction of a percent of the mean). **Ideal** does not, but rings.
- Do not click the centre: it is the image's mean brightness, not noise.
- Find the peaks first with the **FFT spectrum** node, or just look at this node's spectrum.

## OpenCV
- [dft / idft](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: Fourier transform](https://docs.opencv.org/4.x/de/dbc/tutorial_py_fourier_transform.html)
