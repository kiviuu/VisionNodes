# Group

Several nodes collapsed into one. A group keeps a long pipeline readable: "Clean the mask" instead of five morphology nodes. It computes exactly what its nodes computed before.

## Making and undoing a group
- **Group**: select the nodes and press Ctrl+G (or right-click > Group). Every wire that crossed the border of the selection now enters or leaves the group through one of its connectors.
- **Ungroup**: right-click the group > Ungroup (Ctrl+Shift+G). The nodes come back in its place, wired as before.
- **Edit inside**: double-click the group (or right-click > Open group). The path above the canvas shows where you are; click a part of it, or press Backspace, to go back out.

## Inside a group
- **Group input** and **Group output** are the group's connectors seen from inside. Rewire anything between them - the wires outside the group must stay valid, otherwise the change is refused and the status bar says why.
- A group input accepts the widest image type its content can work with. A group starting with a blur accepts colour; a group starting with Otsu needs a gray image.
- **New ports**: drag a wire from any node inside onto the **+** of Group output - the group gets a new output, named and typed after that wire (an image, a count, a table...). In the same way, a wire from a node's input to the **+** of Group input adds a new input.
- **Rename a port**: double-click its name - on the group outside, or on Group input / Group output inside (or right-click it > Rename port...). Wires stay connected.
- **Remove ports**: right-click Group input or Group output > Remove ports not connected inside.

## Parameters on the group
- **Name**: shown on the header and in the path. Also: select the group and press F2 (or right-click > Rename group...).
- Inside the group, right-click a parameter in the panel > **Show on the group**: it then appears here too, and changing it changes the inner node. Right-click it here > **Remove from the group** hides it again.

## Tips
- Bypass (M) works on a whole group: it then passes its input on unchanged.
- Groups can be copied, pasted, saved in templates and put into other groups.
- Each node inside keeps its own preview, time and cache: changing one parameter inside recomputes only what comes after it.
