# Denoise (non-local means)

Removes noise while keeping edges and texture: each pixel is averaged not with its neighbours, but with pixels whose SURROUNDINGS look alike - wherever they are in the search window.

## How it works
For every pixel, the small patch around it (**Patch radius**, 7 x 7 by default) is compared with every other patch within the **Search radius** (21 x 21). The more similar a patch, the more its centre pixel counts in the average; **Strength** (h) says how quickly that weight falls off with the difference.

- In a flat area, almost every patch is similar: many pixels are averaged and the noise disappears.
- Next to an edge, only patches along the SAME edge are similar: the pixel is averaged with other edge pixels, and the edge stays sharp. A Gaussian blur would mix both sides.

A colour image is denoised in the Lab colour space: brightness with **Strength**, the colour components with **Colour strength** - colour noise can be removed harder without blurring the shapes.

```
Load image -> Add noise (Sigma 20) -> Denoise (Strength 20)
                                   -> Gaussian blur / Bilateral filter / Median blur   (compare)
```

## Tips
- Set Strength to about the noise level: with Add noise, its Sigma. Too high = a "plastic", painted look; too low = noise left over.
- It is slow: the time grows with the image size and with the square of Search radius. The time is shown on the node; for big photos keep Search radius small.
- Made for Gaussian-like noise. For salt & pepper (single white and black pixels), Median blur is better.
- A mask through this node becomes a gray image.

## OpenCV
- [fastNlMeansDenoising, fastNlMeansDenoisingColored](https://docs.opencv.org/4.x/d1/d79/group__photo__denoise.html)
- [Tutorial: image denoising](https://docs.opencv.org/4.x/d5/d69/tutorial_py_non_local_means.html)
