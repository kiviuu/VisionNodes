# Example: galaxies in the Hubble eXtreme Deep Field (Python node)

The Hubble eXtreme Deep Field is a photograph of a tiny patch of sky: almost every spot in it is a galaxy. They range
from faint dots of a few pixels to galaxies tens of pixels across - too different in size for one blur and one
threshold.

This example uses a **Python node** for what OpenCV does not have: scikit-image's `blob_log`, a Laplacian of Gaussian
at many scales at once, which finds every bright spot at the scale that fits it best. The rest of the pipeline is
ordinary nodes.

The image: NASA / ESA (public domain), taken from scikit-image's sample data - see [DATA-LICENSE.md](DATA-LICENSE.md).

<p align="center">
  <img src="galaxies-docs-images/single-output.png" alt="The Hubble deep field with every found object filled in its own colour" />
  <br />
  <em>Every object blob_log found, from single dots to large galaxies (here with min_size 1 and max_size 32: 989 objects).</em>
</p>

## Before you open it

The Python node needs a Python interpreter with **scikit-image**: see **Tools > Python nodes** (and the node's help,
F1). The node is experimental.

The code comes with the project, so VisionNodes does **not** run it until you approve it: select the node *Find
galaxies*, read the code (the parameters panel or **Open editor...**) and click **Approve and run**. Approving is a
promise that you have read the code - it is short, have a look.

## The pipeline

| Frame | Nodes | What happens |
| --- | --- | --- |
| Hubble eXtreme Deep Field | Load image, Python (*Find galaxies*) | `blob_log` on the gray image; every object becomes a disk in a label map (radius = sigma x sqrt 2), largest first so small objects next to big ones keep their own label. Also returns the count (about 580). |
| Result | Label overlay, Output, Object features | Every object outlined over the photograph, and a table with its area and position. |

![The galaxies project: Load image, the Python node Find galaxies, Label overlay, Output and Object features](galaxies-docs-images/full-window.png)

![The Python code editor of Find galaxies and its variables as sliders](galaxies-docs-images/python-node-editor-and-variables.png)

*The code editor: the variables at the top of the code are the sliders in the panel. Change the code, press
Ctrl+Enter and the node shows the new result (or the error, at its line).*

## Things to try

* The node's **variables** in the parameters panel (they are the variables at the top of the code):
  * `threshold` - lower finds fainter objects, but also noise in the dark background;
  * `min_size` / `max_size` - the range of scales searched (sigma in pixels);
  * `overlap` - how much two found objects may overlap before the smaller one is dropped.
* **Open editor...** and change the code, e.g. return only the objects larger than a few pixels. The node shows the
  result (and any error, with its line) as you work.
* **Filter objects** after *Object features*: keep only the large galaxies, by area.
* **File > Export to Python...**: the node's code ends up as a readable block in the script.
