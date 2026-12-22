# Python nodes: security and risks

A Python node runs Python code - your own, or code that came with a project, a template or the clipboard - in the Python interpreter you choose, typically for scikit-image. Python code is a program: whatever it is allowed to do, it can do with your files, your network and your computer. VisionNodes isolates it in several layers, but **no isolation is perfect**. Treat Python code from other people like a macro in an office document or a program downloaded from the internet: run it only when you understand it, or trust its author.

## The rules in short
- **Code you did not approve never runs.** Opening a project, inserting a template, pasting nodes or importing a pack of Python nodes (.vnnodes) never starts their Python code: each piece of code has to be reviewed and approved first. Approvals are kept per code, by its content (a SHA-256 hash): any change - one character - needs a new approval. Code you type yourself is approved by typing it.
- **No network.** Python nodes cannot connect anywhere: not to the internet, not to your local network, not to other programs on this computer. There is no setting to allow it.
- **Use a separate Python environment** (a venv) with only numpy and scikit-image, not the Python of your other work: the code can use everything that is installed there.
- **Read before approving.** Code that downloads, starts programs, reads files outside its inputs or is hard to read (long encoded strings, `exec`, `eval`, `__import__`) is a reason to stop.

## How the code is isolated
- **A separate process**: the code runs in its own Python process, never inside VisionNodes. A crash, an endless loop or a memory blow-up there ends that process, not the app. It talks to VisionNodes only through its standard input and output; images go in and out as plain arrays, checked before they are used.
- **Limits**: each call has a time limit (the process is stopped after it), a memory limit, a limit on the size of its results and on what it writes into its temporary folder. Cancelling a computation stops the process at once.
- **A clean start**: Python runs in isolated mode (no PYTHON* variables, no user site-packages), with an empty temporary folder as its home and working directory, emptied after every call, and a minimal set of environment variables.
- **A guard inside Python** (an audit hook): refuses network access, starting programs, writing outside the temporary folder, loading native libraries or native modules (.pyd / .so) from outside the Python installation - also a copy the code wrote into its own temporary folder - changing the Windows registry and similar. Reading this computer's registry is allowed - libraries do it while they are imported (python-dateutil, which pandas uses, reads the time zones); writing to it, another computer's registry and saving or loading whole parts of it are refused, and the system sandbox refuses registry writes as well. It stops mistakes and ordinary code, but it is **not a security boundary** - determined code can get around it. The boundary is the next layer.
- **The operating system's sandbox**: the system itself enforces the limits, whatever the code does.

## The system sandbox on your system
- **Windows, by default - Low Integrity Level**: Windows refuses writes to your files, your registry and other programs. Reading your files and the network are blocked only by the guard above.
- **Windows, recommended - AppContainer**: the sandbox of Store apps and browser tabs. No network at all, and no access to your files - only to what is shared with it. For this, VisionNodes adds one read-only permission for its own sandbox identity (not for all apps) to the folders of the chosen Python. You allow it in Tools > Python nodes; the same place removes the permission again. A new virtual environment of an allowed Python has to be allowed as well: until then its nodes do not run, and say so.
- **Linux - bubblewrap** (the sandbox of Flatpak): no network, the system read-only, your home folder and every temporary folder replaced by empty ones. Install the package bubblewrap; some distributions also have to allow unprivileged user namespaces. Without it, Python nodes run with a warning and only the layers above protect.
- **macOS - sandbox-exec**: no network, no new processes, writes only into the temporary folder, nothing read from your home folder or external drives except the Python installation.

## What is not protected
- The **Python environment itself** is trusted: a malicious package installed into it runs with the same isolation as your code - and installing it already ran its code without any. That holds for pip in a terminal and for **Install** in Tools > Python nodes alike: pip needs the internet, so it runs outside the sandbox (after you confirmed the exact command). Install only packages you know - check the spelling: look-alike names on PyPI are a known trick.
- **An exported Python script** (Export to Python) runs the nodes' code directly, with none of these layers: whoever runs the script runs the code with all their rights. That is why the export refuses Python nodes whose code is not approved.
- **Values of the code's variables** (the sliders in the parameters) are not code: changing them needs no approval, and they reach the code only as numbers, True / False or text.
- With **Windows Low Integrity Level** or **without a system sandbox**, code that gets around the guard can read your files.
- The code can use the computer's processor and memory up to its limits, and see the images you give it.
- A flaw in Python, numpy, scikit-image or the operating system's sandbox could be used to break out. Keep them updated.

## Where to set it up
Tools > Python nodes: confirm this notice, choose the interpreter, see which sandbox is active, allow or withdraw the AppContainer (Windows) and withdraw all approvals of code at once.
