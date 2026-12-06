# Python

> [!WARNING]
> **Experimental.** This node may cause problems: some Python packages do not work under its security guard or in the sandbox (see **Libraries** below), a slow or hanging script slows the whole pipeline down, and its behaviour may still change in later versions. Keep a copy of your code outside the app.

Runs your own Python code as a step of the pipeline - mainly to use scikit-image (or anything else numpy-based) next to the app's nodes. The code defines a function `process(...)`: its parameters are the node's inputs, what it returns are the node's outputs.

Python code can do anything your user account can. It runs isolated and only after you approve it - read **Python nodes: security and risks** in this help before you start.

## Setting it up
- Tools > Python nodes: confirm the notice, then **Find interpreters** lists the Pythons on this computer (nothing is started to find them). Choose one - best a venv with only numpy and scikit-image (`python -m venv`, then `pip install numpy scikit-image`).
- The window shows which packages are missing, with the pip command to install them, and which system sandbox Python nodes run in.
- **Install** there runs pip for you: the box holds what is missing - or type any package your code needs (e.g. `scikit-learn`). You see the exact command and confirm it first, then pip's output. pip runs outside the sandbox (it needs the internet), as if you typed the command in a terminal; only plain package names are accepted. Not offered for a Python the system manages (PEP 668) - use a venv there.
- **Update** (a box under Install): installed packages are replaced by their newest version too (pip --upgrade) - the fix for a package built for another NumPy ("numpy.core.multiarray failed to import").
- **Ready-made sets**: Python nodes (numpy, scikit-image), Model training (ultralytics, for Train model... of a Dataset node) and Extras for your own code (scipy, scikit-learn, pandas, matplotlib). Each shows what is installed of it; tick the ones you want and press **Install the ticked sets** - the same confirmation of the exact pip command. Install what you need, not everything: the code of Python nodes can use every package of the interpreter.
- Every Python node shows the same as a **shield** with the sandbox's name: green - no network and none of your files (AppContainer, bubblewrap, sandbox-exec); amber - partial (Windows Low Integrity: your files cannot be changed, but they can be read); red - no system sandbox; grey - Python nodes are not set up. Hover over it for what is and is not protected.

## Name, logo and the node's menu
- A Python node shows the **Python logo** in its header, so it stands out from the app's own nodes. ("Python" and the Python logos are trademarks of the Python Software Foundation; VisionNodes is not affiliated with the PSF.)
- **Name** (the first parameter, or **F2** / right-click > **Rename...**) gives the node a name of its own for its header, e.g. "Split touching cells". Empty: Python. The name is only a label - changing it does not run the code again. In an exported script it also names the code (`SPLIT_TOUCHING_CELLS_CODE`).
- **Double-click** the node, or right-click > **Edit code...**, opens the code editor.

## Saving a node for later: My Python nodes
- Right-click a Python node > **Save as Python node...**: a name and a description, and the node - its ports, code, the values of its variables, colour order and time limit - is kept for good, in your own folder (like your own templates). The node on the canvas takes that name.
- The palette lists the saved nodes under **Scripting > My Python nodes**: click to select, double-click or drag onto the canvas to insert - like any other node. The description is the tooltip.
- Quick add (Space / Tab on the canvas, or a wire dropped on empty canvas) finds them too: by their name, their description, or "my python" for all of them. From a wire, only the saved nodes whose ports fit it are offered, and the new node gets connected.
- **Tools > My Python nodes...** manages them: insert, **Edit name...** (name and description), **Update from selected node**, **Delete**, **Open folder** (one `.vnpython` file per node, to back them up), **Export selected...** / **Import...** (see below).
- To change the code of a saved node: insert it, edit its code (and try it on your images), then Tools > My Python nodes > **Update from selected node** - or Save as Python node again under the same name, which replaces it.
- An inserted node is a copy: changing the saved node later does not change nodes already in projects.
- Approval stays: code you approved is approved in every copy (the approval belongs to the code's SHA-256). A `.vnpython` file someone else gave you is just code you have not approved yet - it is reviewed before it runs, as always.

## Sharing them: packs (.vnnodes)
- In **Tools > My Python nodes...** select the nodes (Ctrl+click or Shift+click for several) and click **Export selected...**: they are saved into one `.vnnodes` file - to move them to another computer, or give them to a colleague.
- **Import...** reads such a file and shows every node in it before anything is saved: its ports, description, **its code** (unfold Code to read it) and whether exactly that code is already approved on this computer. Uncheck what you do not want.
- A name you already have: **Keep both** imports it as "Name (2)", **Replace mine** overwrites yours. A node identical to one of yours starts unchecked.
- **Importing approves nothing.** A node whose code was not approved here imports fine, but its code runs only after you insert it, read the code and click Approve in the node - like code in a project somebody sent you. Broken entries of a pack (no ports, a damaged file) are left out with a note; the rest still comes in.

## The code editor
- **Open editor...** under the code (or a double-click on the node) opens a large editor: line numbers, colours, Python's indentation (Tab = 4 spaces, Shift+Tab back, a new block after a line ending with `:`), search with Ctrl+F.
- Brackets and quotes close themselves: `(` gives `()` with the cursor inside, typing `)` steps over the one already there, Backspace removes an empty pair, and a bracket typed over selected text puts it in brackets. Inside existing code (something follows the cursor) nothing is added.
- **Ctrl+Enter** (or Ctrl+S) applies the code: the node computes again, and its result appears below the code - what it printed, or its error. The line the error points at is marked in red in the editor, and **Go to line** jumps to it. The mark follows that line while you edit (lines added above it move it down) and is replaced by the next result - Apply computes the node again, so its error, if any, is marked anew; a successful computation removes it.
- Closing the editor applies what was not applied yet - like leaving the code box in the parameters.
- **Examples** (top right): ready-made scikit-image steps - Otsu's threshold with clean-up, superpixels (SLIC), splitting touching objects (watershed), skeleton, local contrast (CLAHE), measuring objects. An example replaces the node's ports and code (it asks first when the code is your own; Ctrl+Z in the main window brings it back); its variables are in the parameters, ready to tune. The examples are part of the app: approved, they run at once.
- Code that is not approved shows the review at the top: the editor is the best place to read all of it.

## Ports
The **Ports** parameter is a list: a row per input and per output, each with a name and a type. **+ Input** and **+ Output** add a row, **✕** removes one (the last output stays: process() must return something). A name is applied when you leave its box, a type at once.

- **Image**: colour (H x W x 3, or x 4 with transparency) or grey (H x W), `uint8`.
- **Gray**: a grey image, H x W, `uint8`.
- **Mask**: in: `bool` (True = object); out: anything, non-zero (above 0.5 for floats) is the object.
- **Labels**: H x W integers (`int32`), 0 = background - like Connected components gives them.
- **Number**: a Python `float`.
- **The code follows the inputs**: the inputs' names are process()'s parameters, so a new, renamed or removed input changes the line `def process(...)` too. Only the line itself: where the code USES a renamed input, rename it yourself. The app changes the line only when it is plain - names and commas (`def process(image, mask):`); with defaults or types in it, or over several lines, change it by hand (the node says when the names do not match). Approved code stays approved: the change is yours.
- **Optional input** (**opt.**): the node runs also when nothing is connected there, and the code gets `None` - check it with `if mask is None:`. Switching it keeps the wire.
- Several outputs: return a tuple in the order of the list, or a dict by name.
- Changing a port's name or type removes its wire.

## Variables in the parameters (like public fields in Unity)
A variable at the top of the code - not indented - with a type is shown in the node's parameters, and you can change it there without touching the code. A new Python node starts with three of them (amount, channel, enabled - a slider, a drop-down and a check box), so the parameters show it at once:

```
sigma: float = 2.0        # 0..10 how strongly to blur
min_size: int = 50        # 0..5000
invert: bool = False
method: str = "otsu"      # otsu | li | yen
_cache = {}               # starts with _: private, not shown
```

- **float** and **int**: a number box, and a slider when the comment starts with a range (`# 0..10`); the rest of the comment is the tooltip.
- **bool**: a check box. **str**: a drop-down when the comment lists the choices (`# a | b | c`), else a text box.
- The value must be plain (a number, True / False, a string in quotes); a variable without a type, or starting with `_`, stays in the code only.
- The code keeps the values written in it; the node sets the variables to the parameters' values before each call of `process()`. ↺ next to a variable returns to the code's value.
- Changing a variable is not changing the code: it needs no new approval.
- The values are read when `process()` runs. Something computed at the top of the code FROM a variable (`kernel = np.ones((size, size))` next to the declaration) is computed once, with the code's own value - compute it inside `process()` instead.

## What the code gets and returns
- **Colour order**: RGB by default - the order of scikit-image. Colour images are converted on the way in and back on the way out. Choose BGR for code that uses OpenCV (cv2).
- Results are converted to the output's type: floats in 0..1 (scikit-image's usual result, e.g. of `filters.sobel`) are scaled to 0..255, other values are clipped to 0..255; `bool` becomes 0 / 255.
- Images are plain numpy arrays: scikit-image takes them as they are (`filters.gaussian(image)`) - there is nothing to convert. Functions that want floats in 0..1 get them from `skimage.util.img_as_float(image)`.
- Every call gets fresh copies of the inputs: changing them in place changes nothing elsewhere.
- What the code prints (`print`, and warnings of numpy or scikit-image) is shown on the node under **Printed** - its last 12 lines, so a print in a loop does not cover the editor.
- An exception fails the node with its message, the lines of your code it went through and what the code printed before it - print debugging works.

## Example: scikit-image
```
from skimage import filters, morphology

def process(image):
    # ports: input image (Gray) -> outputs mask (Mask), edges (Image)
    smooth = filters.gaussian(image, sigma=2)
    mask = smooth > filters.threshold_otsu(smooth)
    mask = morphology.remove_small_objects(mask, 50)
    return mask, filters.sobel(smooth)
```

## Libraries
Any library installed in the chosen interpreter can be imported. The node runs it under the guard (no network, no new processes, no writing outside its temporary folder - see Python nodes: security and risks), so what a library does on the side matters, not what it computes. These were checked by the app's automatic tests, each imported and used under the guard and the Windows AppContainer sandbox (Windows 11, Python 3.12 and 3.13):

| Library | Works | Checked with |
|---|---|---|
| numpy | yes | 2.3, 2.5 |
| scikit-image (`skimage`) | yes | 0.26 |
| SciPy (`scipy.ndimage`...) | yes | 1.16, 1.18 |
| Pillow (`PIL`) | yes | 12, 13 |
| imageio | yes | 2.38 |
| tifffile | yes - files only in the current (temporary) folder | 2026.11 |
| OpenCV (`cv2`, opencv-python / opencv-contrib-python) | yes - set Colour order to BGR | 4.14 |
| matplotlib | yes, drawing into an array: `matplotlib.use("Agg")` before `pyplot`; no windows | 3.10 |
| pandas | yes | 2.3 |
| networkx | yes | 3.7 |
| scikit-learn | partly: PCA, StandardScaler, DBSCAN, RandomForest with `n_jobs=1` work; **KMeans, MiniBatchKMeans and GaussianMixture do not** - they call threadpoolctl, which looks at the process's native libraries (refused); `n_jobs` other than 1 is refused (several processes) | 1.9 |

Not checked, and what to expect from them:
- **PyTorch, TensorFlow**: most likely refused while importing - they load their native libraries with operating-system functions, which the guard does not allow. A worker also has at most 2 GB of memory.
- **Anything that downloads** (pretrained weights, sample data on first use): there is no network. Download in advance, outside the app, and load from a file the code can read.
- **Anything with `n_jobs`, `multiprocessing`, joblib, dask**: use one process (`n_jobs=1`).

On Linux and macOS the guard is the same; the system sandbox there (bubblewrap, sandbox-exec) is checked by the tests with numpy and scikit-image.

When a library is refused, the error says what was refused and which file of which package did it - see "When something does not work" below.

## Approving code
- Code you type into the node is approved by typing it (and stays approved after your edits).
- Code that came with a project, a template or the clipboard does NOT run: the node shows an error and the parameters show **Not approved**. Read the whole code - scroll to its end - and approve it only if you understand it or trust its author. Editing unapproved code does not approve it.
- An approval belongs to the exact text of the code (its SHA-256): your own projects open and run as before, a project changed by someone else needs a new approval. Tools > Python nodes can withdraw all approvals.
- A batch run starts only when the code of every Python node is approved.

## Speed
- Each node call runs in a separate Python process. Starting one takes about a second (Python, numpy, scikit-image); it then stays ready for the next calls, so only the first computation is slow. Cancelling (a changed parameter) stops the process - the next call starts a new one.
- **Time limit**: a call longer than this is stopped and the node fails. A process may use up to 2 GB of memory; at most 4 run at the same time (fewer on small processors).

## When something does not work
- **"Python nodes are not set up" / "No Python interpreter is chosen"**: open Tools > Python nodes, confirm the notice and choose an interpreter (Find interpreters).
- **"The code is not approved"**: the code came from a project, a template or the clipboard. Read it in the parameters and approve it - see Approving code above.
- **"Not installed: scikit-image"** on the node (amber, before the code even runs): the code imports a module the chosen interpreter does not have. VisionNodes reads the `import` lines of the code - without running it - and asks the interpreter whether it can find each module (Python only looks it up; no package's code runs). **Install...** opens Tools > Python nodes with the packages filled in; pip runs only after you confirm its command. The code editor shows the same line. Not seen in advance: a module that a package the code uses needs (pandas needs `python-dateutil`), or one imported at run time (`importlib.import_module("x")`) - these appear in the same line, with Install..., once a run stops on "No module named ...". A package installed only for your user (`pip install --user`) is installed again into the interpreter itself (`--ignore-installed`), as Python nodes do not see your user's packages. After a successful install, nodes that stopped on a missing module compute again by themselves. A module whose pip package has another name is known for the usual ones (skimage = scikit-image, sklearn = scikit-learn, PIL = pillow, cv2 = opencv-python, yaml = pyyaml); for others check the command before you confirm it.
- **ModuleNotFoundError: No module named 'x'**: the package is not in the chosen interpreter. The node's error says which package and gives the pip command that installs it - or type the package in Tools > Python nodes and press Install; afterwards the next computation uses a fresh Python process.
- **A package that works in your own Python is "missing" here**: it is most likely installed only for your user (`pip install --user`, or pip chose it by itself when it could not write into the Python installation - "Defaulting to user installation"). Such packages live in a separate folder (on Windows `%APPDATA%\Python\Python3xx\site-packages`) that Python nodes do NOT see: they run Python in isolated mode, so that only the packages of the environment you chose can run - not everything you ever installed. The same happens to a dependency of scikit-image (e.g. `packaging`): scikit-image is installed, but fails when it is used. Tools > Python nodes warns about it and shows the fix.
- **The fix, best**: a separate venv for VisionNodes - nothing from other projects or your user folder in it. Windows (PowerShell):

```
py -m venv "$env:USERPROFILE\venvs\visionnodes"
& "$env:USERPROFILE\venvs\visionnodes\Scripts\python.exe" -m pip install numpy scikit-image
```

- Linux / macOS (Terminal):

```
python3 -m venv ~/venvs/visionnodes
~/venvs/visionnodes/bin/python -m pip install numpy scikit-image
```

- Then Find interpreters lists it (~/venvs is searched); choose it - and on Windows allow the AppContainer again, the permission belongs to the folders of each interpreter. Ubuntu / Debian: if "ensurepip is not available", install the package `python3-venv` first (`sudo apt install python3-venv`).
- **The fix, quick**: install the package into the interpreter itself, also when it exists for your user: `python -m pip install --ignore-installed <package>`. The exact command - with the full path, in the syntax of your system's terminal - is in the node's error and in Tools > Python nodes.
- **"SecurityBlocked: ... is not allowed in a Python node (in package/file.py, line N)"**: a library did something the guard refuses (see Python nodes: security and risks), and the part in brackets says which file of which package did it - your own line (often just the `import`) is in the traceback. The usual causes: running work in several processes (`n_jobs=-1`, `multiprocessing`, joblib) - use `n_jobs=1`; downloading data or models on first use - not possible, there is no network; a cache written to your home folder - point it to the current (temporary) folder if the library allows it. The worker is restarted after such an error, so a half-imported library does not linger.
- **"partially initialized module 'x' has no attribute ..." (most likely due to a circular import)**: almost never a circular import in your code. An earlier import of `x` failed half-way (a missing dependency, e.g. pandas without python-dateutil), and Python kept the half that was loaded. VisionNodes therefore ends a worker after any failed import and starts a fresh Python; when this error still comes, the node tries once more in a fresh Python by itself. If it stays, the package itself is broken - reinstall it.
- **"externally-managed-environment"** from pip (Ubuntu / Debian's system Python, Homebrew's Python): the system manages that Python and pip may not install into it (PEP 668). Do not force it (`--break-system-packages`); create a venv as above. VisionNodes recognises such a Python and offers the venv command instead of pip.
- **"did not finish within N s"**: the code took longer than the Time limit - raise it, or work on a smaller image (Resize before the node). The first computation after a start or a cancel also starts Python (about a second).
- **"The Python worker stopped unexpectedly"**: usually memory - the process may use up to 2 GB. Its last messages are in the error.

## Export to Python
The exported script contains the node's code and runs it with the same conversions - directly, without the app's isolation and approval. Whoever runs the script runs the code. The script needs the packages the code imports.

The code is near the top of the script, as you wrote it - a constant named after the node (`SPLIT_TOUCHING_CELLS_CODE = r'''` ... `'''[1:-1]`), not mixed into `pipeline()`. Why a string and not plain code in the script: the node's code is run the way the app runs it - its own namespace, `process()` called with the inputs converted the same way, the variables from the panel put in - so the script calls it through the helper `_python_node`, which needs the code as text. `r` keeps backslashes as they are; `[1:-1]` removes the line breaks after the opening and before the closing quotes, so the text is exactly your code. Code that itself contains `'''` is written as a list of lines instead (any text is safe there).
