# Mask logic

Set operations on two masks: which pixels are objects in A, in B, in both...

## How it works
- **And**: object in both masks (intersection).
- **Or**: object in any of them (union).
- **Xor**: object in exactly one - where the masks differ.
- **AndNot**: object in A but not in B (A minus B).

## Tips
- Combine two criteria, e.g. "bright enough" And "close to an edge".
- Xor of a mask before and after cleaning shows exactly what the cleaning changed.
- NOT of a single mask is the **Invert** node.

## OpenCV
- [bitwise_and, bitwise_or, bitwise_xor, bitwise_not](https://docs.opencv.org/4.x/d2/de8/group__core__array.html)
