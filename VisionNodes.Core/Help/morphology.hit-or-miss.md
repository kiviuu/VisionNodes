# Hit-or-miss

Finds the pixels whose neighbourhood matches a template exactly - a pattern search in binary masks.

## How it works
Template values: **1** = must be foreground, **-1** = must be background, **0** = any. A pixel is reported when every 1 and -1 of the template, centred on that pixel, agrees with the mask.
```
-1 -1 -1
-1  1  1      the left end of a horizontal line
-1 -1 -1
```
Built-in patterns: **IsolatedPoints** (a foreground pixel without foreground neighbours), **EndPoints** (exactly one neighbour: the ends of skeleton lines) and **BranchPoints** (three or more lines meet: the forks of skeleton lines). **Custom** uses the template you type; **Rotations** also matches it turned by 90, 180 and 270 degrees.

## Tips
- Works on thin structures: run it on a **Skeleton** to find line ends (EndPoints) and forks (BranchPoints) - in a fingerprint, its minutiae.
- BranchPoints uses the *crossing number*: going once around the pixel, how many times the neighbours change from background to foreground - the number of separate lines touching it. Not the number of neighbours: a pixel at a diagonal step of a line has three neighbours but lies on one line. Every arrangement of the 8 neighbours with 3 or more such changes is one template.
- Count the matches with Connected components.
- Templates may be rectangular (e.g. 3 x 5); both sizes must be odd.

## OpenCV
- [morphologyEx with MORPH_HITMISS](https://docs.opencv.org/4.x/d4/d86/group__imgproc__filter.html)
- [Tutorial: hit-or-miss](https://docs.opencv.org/4.x/db/d06/tutorial_hitOrMiss.html)
