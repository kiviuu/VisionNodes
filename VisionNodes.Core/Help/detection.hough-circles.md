# Hough circles

Finds circles and draws them on the image; the table lists the centre and radius of each.

## How it works
The gradient method: edges are found inside (Canny with **Edge threshold**); every edge pixel votes along its gradient direction for possible centres. Centres with at least **Votes** votes are kept (at least **Min distance** apart), and each gets the radius between **Min radius** and **Max radius** best supported by the edges around it.

## Tips
- Blur first (Gaussian, sigma 1-2): the method is sensitive to noise and hard pixel edges.
- Set the radius range as tight as you can: it is the most effective way to avoid false circles.
- Too many circles: raise Votes or Min distance. None found: lower Votes or Edge threshold.
- The radius is an estimate: a few pixels off is normal.

## OpenCV
- [HoughCircles](https://docs.opencv.org/4.x/dd/d1a/group__imgproc__feature.html)
- [Tutorial: Hough circle transform](https://docs.opencv.org/4.x/da/d53/tutorial_py_houghcircles.html)
