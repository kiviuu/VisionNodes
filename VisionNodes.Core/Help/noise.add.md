# Add noise

Adds random noise to every pixel - to see how filters, edge detectors and thresholds cope with a noisy image, or to make test images harder.

## How it works
Every pixel (and every colour channel) gets its own random number; the result is rounded and clipped to 0..255.
- **Gaussian**: out = in + n, n from a normal distribution with standard deviation **Sigma**. Most pixels change a little, a few a lot. The usual model of sensor noise.
- **Uniform**: out = in + n, n equally likely anywhere in -a..a, with a chosen so that the standard deviation is again Sigma (a = Sigma x 1.73).
- **Speckle**: out = in + in x n - multiplicative: the deviation is Sigma at white and shrinks to nothing at black. Seen in radar and ultrasound images.

**Seed** picks the random pattern: the same seed always gives exactly the same noise (so the preview does not flicker and results can be repeated); change it to see another pattern.

## Tips
- Gaussian noise -> Denoise (non-local means), Gaussian blur or Bilateral filter; compare the results with a Histogram plot or Arithmetic > Difference against the clean image.
- For impulse noise (single white and black pixels) use Salt & pepper - Median blur's showcase.
- A mask through this node becomes a gray image (its values are no longer only 0 and 255).

## OpenCV
- [randn, randu](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
