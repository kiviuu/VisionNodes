# K-means clustering

Groups the pixels into **K** clusters of similar colour (or gray level), without any threshold to choose by hand.

## How it works
Every pixel is a point in colour space (3 values, or 1 for a gray image). K-means alternates two steps until nothing changes much: assign every pixel to the nearest cluster centre, then move every centre to the mean of its pixels. It is run **Attempts** times from different starting points (k-means++), and the best result is kept.

Outputs:
- **Clusters**: labels 1..K, numbered by brightness - 1 is the darkest cluster.
- **Posterized**: every pixel painted with the mean colour of its cluster (colour quantization).

The starting points are random, but seeded: the same image always gives the same result.

## Tips
- K = 2 on a gray image is like automatic thresholding; K = 3-5 on colour images separates the main colours.
- Select labels (Range: one cluster number) turns one cluster into a mask.
- Cost grows with the number of pixels x K x Attempts: large photos take seconds.
- Clusters are about colour only, not position: two separate objects of the same colour are one cluster - split them with Connected components.

## OpenCV
- [kmeans](https://docs.opencv.org/4.x/d5/d38/group__core__cluster.html)
- [Tutorial: k-means clustering in OpenCV](https://docs.opencv.org/4.x/d1/d5c/tutorial_py_kmeans_opencv.html)
