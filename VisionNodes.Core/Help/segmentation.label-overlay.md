# Label overlay

Draws labelled objects over an image: a transparent colour fill and an outline for every object.

## How it works
Every object gets its colour from Colorize labels. **Opacity** mixes the colour with the image (0 = outline only, 1 = solid colour). **Outline** colours the pixels that are close to a different label - another object or the background - so touching objects stay distinguishable. **Numbers** writes every object's label number in its middle: the same number as the row in Object features.

## Tips
- Connect the original photo, not the mask: the point is to check the segmentation against reality.
- A mask needs numbered objects first: Connected components.
- For outlines, boxes or ellipses instead of fills use **Contours**.
