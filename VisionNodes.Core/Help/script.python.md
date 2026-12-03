# Python

Runs your own Python code as a step of the pipeline - mainly to use scikit-image (or anything else numpy-based) next to the app's nodes. The code defines a function `process(...)`: its parameters are the node's inputs, what it returns are the node's outputs.

Python code can do anything your user account can. It runs isolated and only after you approve it - read **Python nodes: security and risks** in this help before you start.

## Setting it up
- Tools > Python nodes: confirm the notice, then **Find interpreters** lists the Pythons on this computer (nothing is started to find them). Choose one - best a venv with only numpy and scikit-image (`python -m venv`, then `pip install numpy scikit-image`).
- The window shows which packages are missing, with the pip command to install them, and which system sandbox Python nodes run in.
- **Install** there runs pip for you: the box holds what is missing - or type any package your code needs (e.g. `scikit-learn`). You see the exact command and confirm it first, then pip's output. pip runs outside the sandbox (it needs the internet), as if you typed the command in a terminal; only plain package names are accepted. Not offered for a Python the system manages (PEP 668) - use a venv there.
- Every Python node shows the same as a **shield** with the sandbox's name: green - no network and none of your files (AppContainer, bubblewrap, sandbox-exec); amber - partial (Windows Low Integrity: your files cannot be changed, but they can be read); red - no system sandbox; grey - Python nodes are not set up. Hover over it for what is and is not protected.

## Name, logo and the node's menu
- A Python node shows the **Python logo** in its header, so it stands out from the app's own nodes. ("Python" and the Python logos are trademarks of the Python Software Foundation; VisionNodes is not affiliated with the PSF.)
- **Name** (the first parameter, or **F2** / right-click > **Rename...**) gives the node a name of its own for its header, e.g. "Split touching cells". Empty: Python. The name is only a label - changing it does not run the code again. In an exported script it also names the code (`SPLIT_TOUCHING_CELLS_CODE`).
- **Double-click** the node, or right-click > **Edit code...**, opens the code editor.

## Saving a node for later: My Python nodes
- Right-click a Python node > **Save as Python node...**: a name and a description, and the node - its ports, code, the values of its variables, colour order and time limit - is kept for good, in your own folder (like your own templates). The node on the canvas takes that name.
- The palette lists the saved nodes under **Scripting > My Python nodes**: click to select, double-click or drag onto the canvas to insert - like any other node. The description is the tooltip.
- Quick add (Space / Tab on the canvas, or a wire dropped on empty canvas) finds them too: by their name, their description, or "my python" for all of them. From a wire, only the saved nodes whose ports fit it are offered, and the new node gets connected.
- **Tools > My Python nodes...** manages them: insert, **Edit name...** (name and description), **Update from selected node**, **Delete**, **Open folder** (to back them up or copy them to another computer - one `.vnpython` file per node).
- To change the code of a saved node: insert it, edit its code (and try it on your images), then Tools > My Python nodes > **Update from selected node** - or Save as Python node again under the same name, which replaces it.
- An inserted node is a copy: changing the saved node later does not change nodes already in projects.
- Approval stays: code you approved is approved in every copy (the approval belongs to the code's SHA-256). A `.vnpython` file someone else gave you is just code you have not approved yet - it is reviewed before it runs, as always.

## The code editor
- **Open editor...** under the code (or a double-click on the node) opens a large editor: line numbers, colours, Python's indentation (Tab = 4 spaces, Shift+Tab back, a new block after a line ending with `:`), search with Ctrl+F.
- Brackets and quotes close themselves: `(` gives `()` with the cursor inside, typing `)` steps over the one already there, Backspace removes an empty pair, and a bracket typed over selected text puts it in brackets. Inside existing code (something follows the cursor) nothing is added.
- **Ctrl+Enter** (or Ctrl+S) applies the code: the node computes again, and its result appears below the code - what it printed, or its error. **Go to line** jumps to the line of your code the error points at.
- Closing the editor applies what was not applied yet - like leaving the code box in the parameters.
- **Examples** (top right): ready-made scikit-image steps - Otsu's threshold with clean-up, superpixels (SLIC), splitting touching objects (watershed), skeleton, local contrast (CLAHE), measuring objects. An example replaces the node's ports and code (it asks first when the code is your own; Ctrl+Z in the main window brings it back); its variables are in the parameters, ready to tune. The examples are part of the app: approved, they run at once.
- Code that is not approved shows the review at the top: the editor is the best place to read all of it.

## Ports: the signature
The **Signature** parameter declares the ports: inputs, an arrow, outputs - each as `name: Type`.

```
image: Image, mask: Mask -> result: Image, count: Number
```

- **Image**: colour (H x W x 3, or x 4 with transparency) or grey (H x W), `uint8`.
- **Gray**: a grey image, H x W, `uint8`.
- **Mask**: in: `bool` (True = object); out: anything, non-zero (above 0.5 for floats) is the object.
- **Labels**: H x W integers (`int32`), 0 = background - like Connected components gives them.
- **Number**: a Python `float`.
- A name without a type is an Image. The names are process()'s parameter names. Changing a port's name or type removes its wire.
- **Optional input**: a `?` at the end (`mask: Mask?`). The node runs also when nothing is connected there, and the code gets `None` - check it with `if mask is None:`. Adding or removing the `?` keeps the wire.
- Several outputs: return a tuple in the order of the signature, or a dict by name.

## Variables in the parameters (like public fields in Unity)
A variable at the top of the code - not indented - with a type is shown in the node's parameters, and you can change it there without touching the code:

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
- Every call gets fresh copies of the inputs: changing them in place changes nothing elsewhere.
- What the code prints (`print`, and warnings of numpy or scikit-image) is shown on the node under **Printed** - its last 12 lines, so a print in a loop does not cover the editor.
- An exception fails the node with its message, the lines of your code it went through and what the code printed before it - print debugging works.

## Example: scikit-image
```
from skimage import filters, morphology

def process(image):
    # signature: image: Gray -> mask: Mask, edges: Image
    smooth = filters.gaussian(image, sigma=2)
    mask = smooth > filters.threshold_otsu(smooth)
    mask = morphology.remove_small_objects(mask, 50)
    return mask, filters.sobel(smooth)
```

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
- **"externally-managed-environment"** from pip (Ubuntu / Debian's system Python, Homebrew's Python): the system manages that Python and pip may not install into it (PEP 668). Do not force it (`--break-system-packages`); create a venv as above. VisionNodes recognises such a Python and offers the venv command instead of pip.
- **"did not finish within N s"**: the code took longer than the Time limit - raise it, or work on a smaller image (Resize before the node). The first computation after a start or a cancel also starts Python (about a second).
- **"The Python worker stopped unexpectedly"**: usually memory - the process may use up to 2 GB. Its last messages are in the error.

## Export to Python
The exported script contains the node's code and runs it with the same conversions - directly, without the app's isolation and approval. Whoever runs the script runs the code. The script needs the packages the code imports.

The code is near the top of the script, as you wrote it - a constant named after the node (`SPLIT_TOUCHING_CELLS_CODE = r'''` ... `'''[1:-1]`), not mixed into `pipeline()`. Why a string and not plain code in the script: the node's code is run the way the app runs it - its own namespace, `process()` called with the inputs converted the same way, the variables from the panel put in - so the script calls it through the helper `_python_node`, which needs the code as text. `r` keeps backslashes as they are; `[1:-1]` removes the line breaks after the opening and before the closing quotes, so the text is exactly your code. Code that itself contains `'''` is written as a list of lines instead (any text is safe there).
