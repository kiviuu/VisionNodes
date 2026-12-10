# Ground truth

The true objects of the image the pipeline is working on, read from a folder of hand-made masks or label maps named like the images. Connect it with the pipeline's result to an **Evaluate segmentation** node to see how good the pipeline is - and let a parameter sweep find better settings.

## Parameters
- **Folder**: the folder of the ground truth files.
- **File name**: which file belongs to the current image. `{name}` = the image's name without extension, `{ext}` = its extension, `{frame}` = the frame number of a video. `*` and `?` match anything: `{name}.*` (the default) takes the image of that name in any format, `{name}_mask.png` a mask with a suffix.
- **Objects**: how the pixels describe the objects.
  - **Regions** (default): every connected region of one value is one object. Works for plain masks (0 / 255), for label maps, and for colourings where touching objects only need different values (BBBC039 stores nuclei with the values 1, 2 and 3 this way).
  - **Values**: every value is one object, also when it is in several pieces.

## Outputs
- **Objects**: the label map (0 = background).
- **Mask**: everything that is an object.

## Which image?
The node follows the graph's source: in the editor the image it shows (an Image folder's **Preview #**, a Video's **Preview frame**, or a single Load image), in a batch run or a sweep the image being processed. With no source - or several - it says so.

To try a second pipeline on the same images, do not copy the Image folder: wire the second pipeline from the SAME Image folder (an output can feed any number of inputs). Two sources leave the node - and a batch run - unable to tell which image is meant.

## Tips
- Files are read as stored: 16-bit label maps and colour-coded masks keep their values (a colour is one value: blue + 256 green + 65536 red; transparency is ignored).
- In the exported Python script the objects are a parameter of `pipeline()` (`truth`); the command line reads them for every image from `--truth`, named the same way.
- Example: the nuclei example project's `ground-truth/` folder.
