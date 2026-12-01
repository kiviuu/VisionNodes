# Skeleton (thinning)

Reduces every object to its centre line, 1 pixel wide, keeping its shape and its connections.

## How it works
Boundary pixels are removed in repeated passes - but only those whose removal does not split the object or shorten a line end. When nothing more can be removed, what remains is the skeleton. **Zhang-Suen** and **Guo-Hall** differ in the rules for which pixels may go; Guo-Hall usually gives a slightly thinner, cleaner result.

## Tips
- Clean the mask first (Morphology Open/Close, Remove small objects): every bump of the outline becomes a side branch of the skeleton.
- **Hit-or-miss** with End points finds the line ends, e.g. to count branches.
- Skeletons describe the shape of thin structures: fibres, cracks, vessels, handwriting.

## OpenCV
- [ximgproc::thinning](https://docs.opencv.org/4.x/df/d2d/group__ximgproc.html)
