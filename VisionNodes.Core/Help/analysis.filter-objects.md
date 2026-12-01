# Filter objects

Keeps only the objects whose chosen feature lies between **Minimum** and **Maximum**; the others become background. The number of kept objects is shown on the node.

## How it works
For every row of the Features table the value of **Feature** is checked; the labels of the objects outside the range are then erased from the label map. Kept objects keep their numbers, so the table and the overlay still match.

## Tips
- Keep round objects: Feature Circularity, Minimum 0.8.
- Remove objects that are probably two touching ones: Feature Solidity, Minimum 0.9.
- Keep only elongated objects (fibres, rods): Feature Elongation, Minimum 3.
- Connect the Labels and the Features that belong together: the same label map must feed Object features and this node.
- Select labels (All) turns the kept objects into a mask again.
