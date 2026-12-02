# Salt & pepper

Turns random pixels pure white (salt) or pure black (pepper) - impulse noise, as from dead sensor pixels or transmission errors.

## How it works
Every pixel draws one random number. **Amount** of all pixels are changed (0.05 = 5 %); of those, **Salt share** become white and the rest black. A colour pixel becomes fully white or black (not one channel).

**Seed** picks the random pattern: the same seed always gives the same pixels.

On a **mask** the result is again a mask (only 0 and 255) - an easy way to make noisy test masks for morphology:

```
Load image -> Threshold -> Salt & pepper -> Morphology: Open (removes the salt) / Close (fills the pepper)
Load image -> Salt & pepper -> Median blur (removes both) vs. Gaussian blur (only smears them)
```

## Tips
- Median blur is THE answer to this noise: a lone white or black pixel is never the middle value of its neighbourhood. A Gaussian blur only spreads it into a gray spot.
- Salt share 1 = only white dots, 0 = only black dots - to test Morphology Open and Close separately.

## OpenCV
- [randu, compare, Mat::setTo](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
