# Colorize labels

Shows every object of a label map in its own colour - to look at a segmentation or to save it as an image.

## How it works
Label 0 (background) is black and -1 (watershed borders) white. Every other label gets a colour from the colour wheel, chosen with the golden ratio so that consecutive numbers get very different hues. The same label always gets the same colour.

## Tips
- The preview of any Labels output already uses these colours. The node is needed where an image is expected: Output, Arithmetic...
- To see the labels on top of the photo use **Label overlay**.
