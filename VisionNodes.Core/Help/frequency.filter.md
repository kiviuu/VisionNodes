# Frequency filter

Filters the image in the frequency domain: its spectrum is multiplied by a transfer function H that keeps some frequencies and removes others, then transformed back. The classic low-pass, high-pass, band-pass and band-stop filters of Gonzalez & Woods.

## How it works
```
g = inverse DFT( H(u, v) * DFT(f) )
```
D is the distance of a frequency from the centre of the spectrum, in spectrum pixels; **Cutoff** is D0.
- **Pass**: **LowPass** keeps D below the cutoff (a blur), **HighPass** above it (edges and detail), **BandPass** only a ring of width **Bandwidth** around the cutoff, **BandStop** everything except that ring.
- **Shape** of H's edge:
  - **Ideal**: 1 or 0. Simple, but it rings: ripples next to every edge (the Gibbs effect).
  - **Gaussian**: `exp(-D^2 / (2 D0^2))` - a soft edge, no ringing.
  - **Butterworth**: `1 / (1 + (D / D0)^(2n))` - between the two; **Order** n sets how sharp (1 soft, 10 almost ideal).
- High-pass and band-pass are `1 - ` the low-pass and band-stop forms.

**Result**: the filtered image can leave 0..255. **Auto** (the default) picks what the pass needs: Clip for low-pass and band-stop, Stretch for high-pass and band-pass. **Clip** cuts it - right for low-pass and band-stop, which keep the mean brightness. **Stretch** maps its darkest value to 0 and the brightest to 255 - needed for high-pass and band-pass: they remove the mean (the zero frequency), so their result lies around 0, half of it negative.

Outputs: the **Result**; the **Spectrum** after the filter (removed frequencies dark); the **Filter** H itself as a picture (white = kept).

## Tips
- Compare **Ideal** and **Gaussian** low-pass with the same cutoff: the ringing of the ideal filter is the textbook demonstration of why filter edges should be soft.
- A Gaussian low-pass is the frequency-domain twin of **Gaussian blur** (the transform of a Gaussian is a Gaussian): a small cutoff is a strong blur. Only the borders differ - the transform treats the image as repeating, so the left edge blends with the right one.
- Band-stop removes a regular pattern spread in all directions (a ring in the spectrum); for a few isolated peaks use the **Notch filter**.
- A mask in gives a gray image: filtering creates values between black and white.

## OpenCV
- [dft / idft](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
- [Tutorial: Fourier transform](https://docs.opencv.org/4.x/de/dbc/tutorial_py_fourier_transform.html)
