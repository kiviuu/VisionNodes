# Image folder

All images of a folder. In the editor it shows one of them (**Preview #**); a batch run processes every one.

## How it works
The files matching **Filter** are sorted by name, ignoring case; **Preview #** 1 is the first of them. A batch run (**Batch > Run on image folder**, Ctrl+B) sends every file through the pipeline on its own and saves the Output for each.

## Tips
- Filter takes patterns separated by `;`, e.g. `*.png;scan_*.jpg`. Empty = every supported image (PNG, JPEG, BMP, TIFF, WebP).
- Sorting is by text, so `img10` comes before `img2`. Name files with leading zeros (`img02`) to keep a natural order.
- Tune the pipeline on several different preview images before running the whole folder.
- A batch run needs exactly one Image folder node.
