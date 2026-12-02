# Reroute

A point on a wire: it lets you route a wire around other nodes, so a crowded graph stays readable. It passes its input on unchanged and costs nothing - it is skipped when the graph is computed and left out of a Python export.

## Use
- **Add**: double-click a wire where the point should be. Drag the point's ring to move it.
- **Wire on**: drag a new wire out of the point to feed more nodes from it - like from the output it is connected to.
- **Remove**: select it and press Delete - the wire stays, only the point goes.

## Tips
- A point carries the kind of data of the wire it was put on (an image, a label map, a number or a table).
- Ctrl+L (Arrange nodes) also moves reroute points; you can place them again afterwards.
