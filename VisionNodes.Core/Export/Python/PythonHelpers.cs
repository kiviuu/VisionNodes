namespace VisionNodes.Core.Export.Python;

/// <summary>A Python function the generated script may need, with what it needs itself.</summary>
/// <param name="Name">The function's name (also the key).</param>
/// <param name="Code">Its source, starting with "def" (or a module-level assignment), without indentation.</param>
/// <param name="Requires">Other helpers it calls - they are added before it.</param>
/// <param name="Imports">Import lines it needs beyond cv2 and numpy.</param>
internal sealed record PythonHelper(string Name, string Code, string[] Requires, string[] Imports);

/// <summary>
/// The Python counterparts of the app's own code (Core/Algorithms and the nodes' Evaluate methods). Each mirrors
/// its C# original step by step - same OpenCV calls, same rounding, same order of operations - so that the
/// script computes the same pixels. The golden tests (PythonExportGoldenTests) run them against the app.
/// </summary>
/// <remarks>
/// Only the helpers a script really uses are written into it. Rounding notes, because they matter for exact
/// results: OpenCV's saturate_cast and numpy's rint round halves to EVEN; C#'s Math.Round(x) does too, but
/// Math.Round(x, MidpointRounding.AwayFromZero) does not - see _lookup_table.
/// </remarks>
internal static class PythonHelpers
{
    private static readonly Dictionary<string, PythonHelper> All = new(StringComparer.Ordinal);

    public static PythonHelper Get(string name) =>
        All.TryGetValue(name, out PythonHelper? helper) ? helper : throw new KeyNotFoundException($"No Python helper '{name}'.");

    private static void Add(string name, string code, string[]? requires = null, string[]? imports = null) =>
        All.Add(name, new PythonHelper(name, code.Replace("\r\n", "\n").Trim('\n'), requires ?? [], imports ?? []));

    static PythonHelpers()
    {
        // ---- basics ----

        Add("Table", """"
            # A table of numbers (Object features, detections): column names and one list of values per row.
            Table = namedtuple("Table", ["columns", "rows"])
            """", imports: ["from collections import namedtuple"]);

        Add("_channels", """"
            def _channels(image):
                """Number of channels: OpenCV gives gray images as 2-D arrays."""
                return 1 if image.ndim == 2 else image.shape[2]
            """");

        Add("_with_channels", """"
            def _with_channels(image, channels):
                """The image with 1, 3 or 4 channels, converting gray / BGR / BGRA when needed."""
                current = _channels(image)
                if current == channels:
                    return image
                codes = {(1, 3): cv2.COLOR_GRAY2BGR, (1, 4): cv2.COLOR_GRAY2BGRA,
                         (3, 4): cv2.COLOR_BGR2BGRA, (4, 3): cv2.COLOR_BGRA2BGR}
                if (current, channels) not in codes:
                    raise ValueError(f"Cannot convert {current} channels to {channels}.")
                return cv2.cvtColor(image, codes[(current, channels)])
            """", ["_channels"]);

        Add("_same_channels", """"
            def _same_channels(a, b):
                """Both images with the larger of their channel counts (gray + colour -> both colour)."""
                channels = max(_channels(a), _channels(b))
                return _with_channels(a, channels), _with_channels(b, channels)
            """", ["_with_channels"]);

        Add("_require_same_size", """"
            def _require_same_size(a, name_a, b, name_b):
                if a.shape[:2] != b.shape[:2]:
                    raise ValueError(f"'{name_a}' is {a.shape[1]} x {a.shape[0]} but '{name_b}' is "
                                     f"{b.shape[1]} x {b.shape[0]}: both must have the same size.")
            """");

        Add("_to_gray", """"
            def _to_gray(image):
                """Gray version of an image (a gray image is returned as it is)."""
                channels = _channels(image)
                if channels == 1:
                    return image
                if channels not in (3, 4):
                    raise ValueError(f"Unsupported number of channels: {channels}.")
                return cv2.cvtColor(image, cv2.COLOR_BGRA2GRAY if channels == 4 else cv2.COLOR_BGR2GRAY)
            """", ["_channels"]);

        Add("_convert_scale", """"
            def _convert_scale(image, alpha, beta=0.0):
                """Like OpenCV's Mat.convertTo(CV_8U, alpha, beta): scale in float32, round half to even, clip to 0..255."""
                scaled = image.astype(np.float32) * np.float32(alpha) + np.float32(beta)
                return np.clip(np.rint(scaled), 0, 255).astype(np.uint8)
            """");

        Add("_lookup_table", """"
            def _lookup_table(values):
                """256 values -> a uint8 table for cv2.LUT: rounded half AWAY from zero (as the app's C#), clipped."""
                values = np.asarray(values, dtype=np.float64)
                rounded = np.sign(values) * np.floor(np.abs(values) + 0.5)
                return np.clip(rounded, 0, 255).astype(np.uint8)
            """");

        Add("_curve_table", """"
            def _curve_table(points):
                """Tone curve: straight lines between the points (in, out), flat before the first and after the last."""
                values = []
                for level in range(256):
                    if level <= points[0][0]:
                        values.append(float(points[0][1]))
                        continue
                    for (x0, y0), (x1, y1) in zip(points, points[1:]):
                        if level <= x1:
                            values.append(y0 + float(y1 - y0) * (level - x0) / (x1 - x0))
                            break
                    else:
                        values.append(float(points[-1][1]))
                return _lookup_table(values)
            """", ["_lookup_table"]);

        // ---- labels ----

        Add("_label_color", """"
            def _label_color(label):
                """The app's colour of a label (B, G, R): golden-ratio hues, 0 = black, negative = white."""
                if label == 0:
                    return (0, 0, 0)
                if label < 0:
                    return (255, 255, 255)
                h = (label * 0.618033988749895 % 1.0) * 6
                sector = int(h) % 6
                f = h - math.floor(h)
                v, s = 0.95, 0.65
                p, q, t = v * (1 - s), v * (1 - f * s), v * (1 - (1 - f) * s)
                r, g, b = [(v, t, p), (q, v, p), (p, v, t), (p, q, v), (t, p, v), (v, p, q)][sector]
                return (int(b * 255), int(g * 255), int(r * 255))
            """", imports: ["import math"]);

        Add("_colorize_labels", """"
            def _colorize_labels(labels):
                """Every label in its own colour (background black, watershed borders -1 white)."""
                top = max(int(labels.max()), 0) if labels.size else 0
                palette = np.array([_label_color(label) for label in range(top + 1)], dtype=np.uint8)
                colours = palette[np.clip(labels, 0, None)]
                colours[labels < 0] = 255
                return colours
            """", ["_label_color"]);

        Add("_label_regions", """"
            def _label_regions(labels):
                """Every label > 0 in ascending order: (label, pixel count, x, y, width, height of its box)."""
                regions = []
                for label in np.unique(labels[labels > 0]):
                    ys, xs = np.nonzero(labels == label)
                    x0, y0 = int(xs.min()), int(ys.min())
                    regions.append((int(label), len(xs), x0, y0, int(xs.max()) - x0 + 1, int(ys.max()) - y0 + 1))
                return regions
            """");

        // ---- point operations / filters ----

        Add("_sharpen", """"
            def _sharpen(image, amount, radius, threshold):
                """Unsharp mask: image + amount x (image - blurred); differences below threshold stay unchanged."""
                blurred = cv2.GaussianBlur(image, (0, 0), radius)
                result = cv2.addWeighted(image, 1 + amount, blurred, -amount, 0)
                if threshold > 0:
                    flat = cv2.absdiff(image, blurred) < threshold
                    np.copyto(result, image, where=flat)
                return result
            """");

        Add("_derivative", """"
            def _derivative(image, dx, dy, kernel_size):
                """A normalized derivative (Sobel / Scharr kernels) as float32."""
                kernel_x, kernel_y = cv2.getDerivKernels(dx, dy, kernel_size, normalize=True, ktype=cv2.CV_32F)
                return cv2.sepFilter2D(image, cv2.CV_32F, kernel_x, kernel_y)
            """");

        Add("_denoise_nlm", """"
            def _denoise_nlm(image, strength, colour_strength, patch_size, search_size):
                """Non-local means: the gray version for gray images, the colour one otherwise."""
                if _channels(image) == 1:
                    return cv2.fastNlMeansDenoising(image, None, strength, patch_size, search_size)
                return cv2.fastNlMeansDenoisingColored(_with_channels(image, 3), None, strength, colour_strength,
                                                       patch_size, search_size)
            """", ["_with_channels"]);

        Add("_add_noise", """"
            def _add_noise(image, kind, sigma, seed):
                """Gaussian, uniform or speckle noise from OpenCV's random generator, seeded as in the app."""
                values = image.astype(np.float32)
                noise = np.empty_like(values)
                cv2.setRNGSeed(seed)
                if kind == "gaussian":
                    cv2.randn(noise, (0.0,) * 4, (sigma,) * 4)
                    values = values + noise
                elif kind == "uniform":
                    a = sigma * math.sqrt(3)
                    cv2.randu(noise, (-a,) * 4, (a,) * 4)
                    values = values + noise
                else:  # speckle: noise proportional to the value
                    cv2.randn(noise, (0.0,) * 4, (sigma / 255,) * 4)
                    values = values + values * noise
                return np.clip(np.rint(values), 0, 255).astype(np.uint8)
            """", imports: ["import math"]);

        Add("_salt_and_pepper", """"
            def _salt_and_pepper(image, amount, salt_share, seed):
                """Random pixels white (salt) or black (pepper)."""
                random = np.empty(image.shape[:2], dtype=np.float32)
                cv2.setRNGSeed(seed)
                cv2.randu(random, 0.0, 1.0)
                salt = random < np.float32(amount * salt_share)
                pepper = (random < np.float32(amount)) & ~salt
                result = image.copy()
                result[salt] = 255
                result[pepper] = 0
                return result
            """");

        Add("_histogram_plot", """"
            def _histogram_plot(image):
                """512 x 240 plot of the histogram: one curve for gray, blue / green / red curves for colour."""
                width, height = 512, 240
                channels = _channels(image)
                histograms = [cv2.calcHist([image], [c], None, [256], [0, 256])[:, 0] for c in range(channels)]
                top = max(np.float32(1), max(h.max() for h in histograms))
                plot = np.full((height, width, 3), 32, dtype=np.uint8)
                colours = [(230, 230, 230)] if channels == 1 else [(255, 120, 60), (80, 220, 80), (60, 80, 255)]
                for counts, colour in zip(histograms, colours):
                    points = np.array([[i * width // 256, height - 1 - int(counts[i] / top * (height - 10))]
                                       for i in range(256)], dtype=np.int32)
                    cv2.polylines(plot, [points], False, colour, 1, cv2.LINE_AA)
                return plot
            """", ["_channels"]);

        // ---- morphology / segmentation ----

        Add("_fill_holes", """"
            def _fill_holes(mask):
                """Fills the background that is not connected to the image border."""
                padded = cv2.copyMakeBorder(mask, 1, 1, 1, 1, cv2.BORDER_CONSTANT, value=0)
                cv2.floodFill(padded, None, (0, 0), 255)
                holes = cv2.bitwise_not(padded)[1:-1, 1:-1]
                return cv2.bitwise_or(mask, holes)
            """");

        Add("_hit_or_miss", """"
            def _hit_or_miss(mask, kernels):
                """Pixels whose neighbourhood matches ANY of the kernels (1 = foreground, -1 = background, 0 = any)."""
                result = np.zeros(mask.shape[:2], dtype=np.uint8)
                for kernel in kernels:
                    result = cv2.bitwise_or(result, cv2.morphologyEx(mask, cv2.MORPH_HITMISS, kernel))
                return result
            """");

        Add("_remove_small_objects", """"
            def _remove_small_objects(mask, minimum_area, connectivity):
                """Deletes the objects with fewer pixels than minimum_area."""
                count, labels, stats, _ = cv2.connectedComponentsWithStats(mask, connectivity=connectivity, ltype=cv2.CV_32S)
                keep = stats[:, cv2.CC_STAT_AREA] >= minimum_area
                keep[0] = False  # the background
                return np.where(keep[labels], 255, 0).astype(np.uint8)
            """");

        Add("_distance_transform", """"
            def _distance_transform(mask, distance_type, mask_size, normalize, scale):
                """Distance to the nearest background pixel, as 8-bit, plus the largest distance."""
                distance = cv2.distanceTransform(mask, distance_type, mask_size)
                largest = float(distance.max()) if distance.size else 0.0
                if normalize:
                    result = cv2.normalize(distance, None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8U)
                else:
                    result = _convert_scale(distance, scale)
                return result, largest
            """", ["_convert_scale"]);

        Add("_watershed", """"
            def _watershed(image, seeds, mask):
                """Floods the image from the seed labels inside the mask; borders between regions = -1."""
                _require_same_size(image, "Image", seeds, "Seeds")
                _require_same_size(image, "Image", mask, "Mask")
                markers = seeds.astype(np.int32) + 1
                markers[(seeds == 0) & (mask != 0)] = 0  # no seed, inside the mask: to be flooded
                cv2.watershed(_with_channels(image, 3), markers)
                borders = markers == -1
                markers -= 1
                markers[borders] = -1
                if markers.shape[0] >= 3 and markers.shape[1] >= 3:
                    # OpenCV marks the image frame as border: give it the values next to it instead.
                    markers = cv2.copyMakeBorder(markers[1:-1, 1:-1], 1, 1, 1, 1, cv2.BORDER_REPLICATE)
                return markers
            """", ["_require_same_size", "_with_channels"]);

        Add("_label_overlay", """"
            def _label_overlay(image, labels, opacity, outline, numbers):
                """The labelled objects over the image: a transparent colour fill, an outline and the label numbers."""
                _require_same_size(image, "Image", labels, "Labels")
                background = _with_channels(image, 3)
                colours = _colorize_labels(labels)
                objects = labels != 0
                result = background.copy()
                blended = cv2.addWeighted(background, 1 - opacity, colours, opacity, 0)
                result[objects] = blended[objects]
                if outline > 0:
                    values = labels.astype(np.float32)
                    element = cv2.getStructuringElement(cv2.MORPH_RECT, (2 * outline + 1, 2 * outline + 1))
                    edges = ((cv2.erode(values, element) != values) | (cv2.dilate(values, element) != values)) & objects
                    result[edges] = colours[edges]
                if numbers:
                    font = cv2.FONT_HERSHEY_SIMPLEX
                    scale = max(0.4, min(result.shape[1], result.shape[0]) / 900.0)
                    thickness = max(1, int(round(scale * 1.5)))  # round() halves to even, as C#'s Math.Round
                    for label, _, x, y, w, h in _label_regions(labels):
                        text = str(label)
                        (text_w, text_h), _ = cv2.getTextSize(text, font, scale, thickness)
                        origin = (x + w // 2 - text_w // 2, y + h // 2 + text_h // 2)
                        cv2.putText(result, text, origin, font, scale, (0, 0, 0), thickness + 2, cv2.LINE_AA)
                        cv2.putText(result, text, origin, font, scale, (255, 255, 255), thickness, cv2.LINE_AA)
                return result
            """", ["_require_same_size", "_with_channels", "_colorize_labels", "_label_regions"]);

        Add("_kmeans", """"
            def _kmeans(image, k, attempts):
                """K-means of the pixel values: labels 1..k ordered by brightness, and the image in the cluster colours."""
                if _channels(image) == 4:
                    image = _with_channels(image, 3)
                rows, cols = image.shape[:2]
                channels = _channels(image)
                samples = image.reshape(rows * cols, channels).astype(np.float32)
                cv2.setRNGSeed(0x5EED)  # the app's fixed seed: the same image always gives the same clusters
                criteria = (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 20, 1.0)
                _, best_labels, centers = cv2.kmeans(samples, k, None, criteria, attempts, cv2.KMEANS_PP_CENTERS)
                # Sum of the channels as the app does it: accumulated in double, compared as float32.
                brightness = [float(np.float32(sum(float(v) for v in centers[c]))) for c in range(k)]
                by_brightness = sorted(range(k), key=lambda c: brightness[c])
                cluster_of_pixel = best_labels.reshape(rows, cols)
                labels = np.zeros((rows, cols), dtype=np.int32)
                posterized = np.zeros_like(image)
                for rank, cluster in enumerate(by_brightness):
                    members = cluster_of_pixel == cluster
                    labels[members] = rank + 1
                    posterized[members] = np.clip(np.rint(centers[cluster].astype(np.float64)), 0, 255)
                return labels, posterized
            """", ["_with_channels"]);

        Add("_region_growing", """"
            def _region_growing(image, seeds, tolerance, fixed_range, connectivity):
                """Union of the flood fills from every seed (x, y): pixels within tolerance per channel."""
                if not seeds:
                    raise ValueError("No seed yet: give at least one start pixel (x, y).")
                height, width = image.shape[:2]
                for x, y in seeds:
                    if x < 0 or y < 0 or x >= width or y >= height:
                        raise ValueError(f"The seed ({x}, {y}) lies outside the image ({width} x {height}).")
                if _channels(image) == 4:
                    image = _with_channels(image, 3)
                flags = connectivity | (255 << 8) | cv2.FLOODFILL_MASK_ONLY | (cv2.FLOODFILL_FIXED_RANGE if fixed_range else 0)
                region = np.zeros((height, width), dtype=np.uint8)
                for x, y in seeds:
                    mask = np.zeros((height + 2, width + 2), dtype=np.uint8)
                    cv2.floodFill(image, mask, (x, y), 0, (tolerance,) * 4, (tolerance,) * 4, flags)
                    region = cv2.bitwise_or(region, mask[1:-1, 1:-1])
                return region
            """", ["_with_channels"]);

        Add("_grabcut", """"
            def _grabcut(image, box, iterations):
                """GrabCut from a box (x, y, w, h); w or h 0 = the image minus a 10 % margin. Returns the object mask."""
                image = _with_channels(image, 3)
                height, width = image.shape[:2]
                x, y, w, h = box
                if w > 0 and h > 0:
                    x0, y0 = max(x, 0), max(y, 0)
                    x1, y1 = min(x + w, width), min(y + h, height)
                    x, y, w, h = x0, y0, max(x1 - x0, 0), max(y1 - y0, 0)
                else:
                    x, y, w, h = width // 10, height // 10, width * 8 // 10, height * 8 // 10
                if w < 2 or h < 2:
                    raise ValueError("The box does not overlap the image.")
                mask = np.zeros((height, width), dtype=np.uint8)
                background_model = np.zeros((1, 65), dtype=np.float64)
                object_model = np.zeros((1, 65), dtype=np.float64)
                cv2.setRNGSeed(0x5EED)  # the colour models start from a random k-means
                cv2.grabCut(image, mask, (x, y, w, h), background_model, object_model, iterations, cv2.GC_INIT_WITH_RECT)
                return np.where((mask & 1) != 0, 255, 0).astype(np.uint8)
            """", ["_with_channels"]);

        Add("_saliency", """"
            def _saliency(image, method):
                """Saliency map (0..255) and the salient part as a mask (Otsu). Needs opencv-contrib-python."""
                source = _with_channels(image, 3) if _channels(image) == 4 else image
                detector = (cv2.saliency.StaticSaliencySpectralResidual_create() if method == "spectral_residual"
                            else cv2.saliency.StaticSaliencyFineGrained_create())
                ok, raw = detector.computeSaliency(source)
                if not ok or raw is None or raw.size == 0:
                    raise RuntimeError("OpenCV could not compute the saliency map.")
                saliency_map = cv2.normalize(raw, None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8U)
                if saliency_map.shape[:2] != image.shape[:2]:
                    saliency_map = cv2.resize(saliency_map, (image.shape[1], image.shape[0]), interpolation=cv2.INTER_LINEAR)
                _, salient = cv2.threshold(saliency_map, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
                return saliency_map, salient
            """", ["_with_channels"]);

        // ---- analysis ----

        Add("_compare", """"
            def _compare(a, b, tolerance):
                """|A - B| and the numbers: PSNR, SSIM, MSE, largest difference, changed % (SSIM needs contrib)."""
                _require_same_size(a, "A", b, "B")
                left, right = _same_channels(a, b)
                channels = _channels(left)
                difference = cv2.absdiff(left, right)
                mse = cv2.norm(left, right, cv2.NORM_L2SQR) / (float(left.shape[0] * left.shape[1]) * channels)
                psnr = cv2.PSNR(left, right, 255)
                ssim_values, _ = cv2.quality.QualitySSIM_compute(left, right)
                ssim = sum(ssim_values[c] for c in range(channels)) / channels
                largest_difference = cv2.norm(left, right, cv2.NORM_INF)
                largest = difference if channels == 1 else difference.max(axis=2)
                changed = 100.0 * np.count_nonzero(largest > tolerance) / largest.size
                return difference, psnr, ssim, mse, largest_difference, changed
            """", ["_require_same_size", "_same_channels"]);

        Add("_contours_overlay", """"
            def _contours_overlay(image, mask, shape, colour, thickness, holes, precision):
                """Draws every object's contour / hull / polygon / box / rotated box / circle / ellipse over the image."""
                _require_same_size(image, "Image", mask, "Mask")
                result = _with_channels(image, 3).copy()
                with_holes = holes and shape == "contour"
                contours, hierarchy = cv2.findContours(mask, cv2.RETR_CCOMP if with_holes else cv2.RETR_EXTERNAL,
                                                       cv2.CHAIN_APPROX_NONE)
                parents = [] if hierarchy is None else [int(h[3]) for h in hierarchy[0]]
                numbers, count = [0] * len(contours), 0
                for i, parent in enumerate(parents):
                    if parent < 0:
                        count += 1
                        numbers[i] = count
                for i, contour in enumerate(contours):
                    number = numbers[parents[i]] if parents[i] >= 0 else numbers[i]
                    c = _label_color(number) if colour is None else colour
                    if shape == "contour":
                        cv2.drawContours(result, contours, i, c, thickness, cv2.LINE_8)
                    elif shape == "convex_hull":
                        cv2.polylines(result, [cv2.convexHull(contour)], True, c, thickness, cv2.LINE_AA)
                    elif shape == "polygon":
                        epsilon = precision / 100 * cv2.arcLength(contour, True)
                        cv2.polylines(result, [cv2.approxPolyDP(contour, epsilon, True)], True, c, thickness, cv2.LINE_AA)
                    elif shape == "bounding_box":
                        cv2.rectangle(result, cv2.boundingRect(contour), c, thickness, cv2.LINE_8)
                    elif shape == "rotated_box":
                        corners = [(int(round(float(x))), int(round(float(y)))) for x, y in cv2.boxPoints(cv2.minAreaRect(contour))]
                        cv2.polylines(result, [np.array(corners, dtype=np.int32)], True, c, thickness, cv2.LINE_AA)
                    elif shape == "enclosing_circle":
                        (x, y), radius = cv2.minEnclosingCircle(contour)
                        centre = (int(round(float(x))), int(round(float(y))))
                        cv2.circle(result, centre, int(round(float(radius))), c, thickness, cv2.LINE_AA)
                    else:  # ellipse; fewer than 5 points (or a degenerate fit): the contour itself
                        ellipse = cv2.fitEllipse(contour) if len(contour) >= 5 else None
                        if ellipse is not None and all(s > 0 and math.isfinite(s) for s in ellipse[1]):
                            cv2.ellipse(result, ellipse, c, thickness, cv2.LINE_AA)
                        else:
                            cv2.drawContours(result, contours, i, c, thickness, cv2.LINE_8)
                return result
            """", ["_require_same_size", "_with_channels", "_label_color"], ["import math"]);

        Add("_measure_objects", """"
            def _measure_objects(mask):
                """Objects (8-connected), total area, mean area, mean perimeter (outer contour length)."""
                count, labels, stats, _ = cv2.connectedComponentsWithStats(mask, connectivity=8, ltype=cv2.CV_32S)
                contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
                perimeters = [0.0] * count
                for contour in contours:
                    x, y = contour[0][0]
                    perimeters[labels[y, x]] = cv2.arcLength(contour, True)
                objects = count - 1
                total_area = float(sum(int(stats[label, cv2.CC_STAT_AREA]) for label in range(1, count)))
                total_perimeter = sum(perimeters[1:])
                mean_area = total_area / objects if objects else 0.0
                mean_perimeter = total_perimeter / objects if objects else 0.0
                return float(objects), total_area, mean_area, mean_perimeter
            """");

        Add("_object_features", """"
            def _object_features(labels, hu_moments):
                """One row per object (label): area, perimeter, centroid, box, shape factors, orientation (+ Hu moments)."""
                columns = ["Label", "Area", "Perimeter", "Centroid X", "Centroid Y", "Box X", "Box Y", "Box width",
                           "Box height", "Equivalent diameter", "Circularity", "Solidity", "Elongation", "Eccentricity",
                           "Orientation"]
                if hu_moments:
                    columns += [f"Hu {i}" for i in range(1, 8)]
                rows = []
                for label, area, x, y, w, h in _label_regions(labels):
                    mask = np.where(labels[y:y + h, x:x + w] == label, 255, 0).astype(np.uint8)
                    m = cv2.moments(mask, binaryImage=True)
                    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
                    perimeter = sum(cv2.arcLength(c, True) for c in contours)
                    polygon_area = sum(cv2.contourArea(c) for c in contours)
                    hull = cv2.convexHull(np.concatenate(contours))
                    hull_area = cv2.contourArea(hull) if len(hull) >= 3 else 0.0
                    circularity = 4 * math.pi * polygon_area / (perimeter * perimeter) if perimeter > 0 else math.nan
                    solidity = polygon_area / hull_area if hull_area > 0 else math.nan
                    a, b, c = m["mu20"] / m["m00"], m["mu11"] / m["m00"], m["mu02"] / m["m00"]
                    common = math.sqrt(4 * b * b + (a - c) * (a - c))
                    major, minor = (a + c + common) / 2, (a + c - common) / 2
                    elongation = math.sqrt(major / minor) if minor > 1e-12 else math.nan
                    eccentricity = math.sqrt(1 - minor / major) if major > 1e-12 else math.nan
                    orientation = -0.5 * math.atan2(2 * b, a - c) * 180 / math.pi
                    row = [float(label), float(area), perimeter, x + m["m10"] / m["m00"], y + m["m01"] / m["m00"],
                           float(x), float(y), float(w), float(h), math.sqrt(4 * area / math.pi), circularity, solidity,
                           elongation, eccentricity, orientation]
                    if hu_moments:
                        row += [float(v) for v in cv2.HuMoments(m).flatten()]
                    rows.append(row)
                return Table(columns, rows)
            """", ["_label_regions", "Table"], ["import math"]);

        Add("_filter_objects", """"
            def _filter_objects(labels, table, column, low, high):
                """Keeps the objects whose value in the table column lies in low..high. Returns the labels and the count."""
                if "Label" not in table.columns or column not in table.columns:
                    raise ValueError(f"The table has no '{column}' column: connect the Features output of Object features.")
                label_index, value_index = table.columns.index("Label"), table.columns.index(column)
                kept = {int(row[label_index]) for row in table.rows if low <= row[value_index] <= high}
                result = labels.copy()
                result[(result > 0) & ~np.isin(result, list(kept))] = 0  # watershed borders (-1) stay
                return result, float(len(kept))
            """");

        // ---- detection ----

        Add("_hough_lines", """"
            def _hough_lines(edges, image, votes, min_length, max_gap, thickness):
                """Line segments of an edge mask (probabilistic Hough), drawn on the image; also as a table."""
                _require_same_size(edges, "Edges", image, "Image")
                found = cv2.HoughLinesP(edges, 1, math.pi / 180, votes, minLineLength=min_length, maxLineGap=max_gap)
                overlay = _with_channels(image, 3).copy()
                rows = []
                for x1, y1, x2, y2 in ([] if found is None else found[:, 0]):
                    x1, y1, x2, y2 = int(x1), int(y1), int(x2), int(y2)
                    cv2.line(overlay, (x1, y1), (x2, y2), (0, 0, 255), thickness, cv2.LINE_AA)
                    dx, dy = float(x2 - x1), float(y2 - y1)
                    angle = math.atan2(-dy, dx) * 180 / math.pi
                    angle = angle - 180 if angle > 90 else angle + 180 if angle <= -90 else angle
                    rows.append([float(x1), float(y1), float(x2), float(y2), math.sqrt(dx * dx + dy * dy), angle])
                return overlay, float(len(rows)), Table(["X1", "Y1", "X2", "Y2", "Length", "Angle"], rows)
            """", ["_require_same_size", "_with_channels", "Table"], ["import math"]);

        Add("_hough_circles", """"
            def _hough_circles(image, min_distance, edge_threshold, votes, min_radius, max_radius):
                """Circles (Hough gradient), drawn on the image; also as a table."""
                found = cv2.HoughCircles(_to_gray(image), cv2.HOUGH_GRADIENT, 1, min_distance, param1=edge_threshold,
                                         param2=votes, minRadius=min_radius, maxRadius=max_radius)
                overlay = _with_channels(image, 3).copy()
                rows = []
                for x, y, radius in ([] if found is None else found[0]):
                    centre = (int(round(float(x))), int(round(float(y))))
                    cv2.circle(overlay, centre, int(round(float(radius))), (0, 220, 0), 2, cv2.LINE_AA)
                    cv2.circle(overlay, centre, 2, (0, 0, 255), -1, cv2.LINE_AA)
                    rows.append([float(x), float(y), float(radius)])
                return overlay, float(len(rows)), Table(["X", "Y", "Radius"], rows)
            """", ["_to_gray", "_with_channels", "Table"]);

        Add("_corners", """"
            def _corners(image, max_corners, quality, min_distance, harris):
                """The strongest corners (Shi-Tomasi or Harris), marked on the image; also as a table."""
                found = cv2.goodFeaturesToTrack(_to_gray(image), max_corners, quality, min_distance, mask=None,
                                                blockSize=3, useHarrisDetector=harris, k=0.04)
                overlay = _with_channels(image, 3).copy()
                rows = []
                for x, y in ([] if found is None else found[:, 0]):
                    cv2.circle(overlay, (int(round(float(x))), int(round(float(y)))), 4, (0, 0, 255), 2, cv2.LINE_AA)
                    rows.append([float(x), float(y)])
                return overlay, float(len(rows)), Table(["X", "Y"], rows)
            """", ["_to_gray", "_with_channels", "Table"]);

        Add("_template_match", """"
            def _template_match(image, template, squared_difference, threshold, max_matches):
                """Where the template appears: overlay with boxes, the score map (0..255), the best score, a table."""
                if template.shape[1] > image.shape[1] or template.shape[0] > image.shape[0]:
                    raise ValueError(f"The template ({template.shape[1]} x {template.shape[0]}) is larger than "
                                     f"the image ({image.shape[1]} x {image.shape[0]}).")
                left, right = _same_channels(image, template)
                if squared_difference:
                    scores = 1 - cv2.matchTemplate(left, right, cv2.TM_SQDIFF_NORMED)  # similarity: higher = better
                else:
                    scores = cv2.matchTemplate(left, right, cv2.TM_CCOEFF_NORMED)
                score_map = _convert_scale(scores, 255)
                best = float(cv2.minMaxLoc(scores)[1])
                overlay = _with_channels(image, 3).copy()
                h, w = right.shape[:2]
                rows = []
                for _ in range(max_matches):
                    _, score, _, (x, y) = cv2.minMaxLoc(scores)
                    if score < threshold:
                        break
                    cv2.rectangle(overlay, (x, y, w, h), (0, 230, 255), 2)
                    rows.append([float(x), float(y), float(w), float(h), float(score)])
                    cv2.rectangle(scores, (x - w // 2, y - h // 2, w, h), -1, -1)  # no second match on the same spot
                return overlay, score_map, best, Table(["X", "Y", "Width", "Height", "Score"], rows)
            """", ["_same_channels", "_convert_scale", "_with_channels", "Table"]);

        // ---- geometry ----

        Add("_keep_mask", """"
            def _keep_mask(source, result):
                """A mask stays a mask: if the source had only 0 and 255, interpolated edges are thresholded back."""
                is_mask = source.ndim == 2 and source.dtype == np.uint8 and not np.any((source > 0) & (source < 255))
                return cv2.threshold(result, 127, 255, cv2.THRESH_BINARY)[1] if is_mask else result
            """");

        Add("_crop", """"
            def _crop(image, x, y, width, height):
                """The rectangle (x, y, width, height) clipped to the image; width / height 0 = to the edge."""
                h, w = image.shape[:2]
                left, top = max(0, x), max(0, y)
                right = min(w, x + width) if width > 0 else w
                bottom = min(h, y + height) if height > 0 else h
                if right <= left or bottom <= top:
                    raise ValueError(f"The rectangle ({x}, {y}, {width} x {height}) lies outside the image ({w} x {h}).")
                return image[top:bottom, left:right].copy()
            """");

        Add("_resize", """"
            def _resize(image, mode, scale, width, height, interpolation):
                """Scaled by a factor ("scale"), to an exact size ("exact") or to fit inside width x height ("fit")."""
                h, w = image.shape[:2]
                if mode == "exact":
                    size = (width, height)
                else:
                    factor = scale if mode == "scale" else min(width / w, height / h)
                    size = (max(1, int(round(w * factor))), max(1, int(round(h * factor))))  # round(): halves to even, as C#
                return _keep_mask(image, cv2.resize(image, size, interpolation=interpolation))
            """", ["_keep_mask"]);

        Add("_rotate", """"
            def _rotate(image, angle, enlarge, interpolation, border, value):
                """Turned by angle degrees (counter-clockwise) around the centre; enlarge = the canvas grows to fit."""
                h, w = image.shape[:2]
                centre = (w / 2, h / 2)
                matrix = cv2.getRotationMatrix2D(centre, angle, 1.0)
                if enlarge:
                    cos, sin = abs(matrix[0, 0]), abs(matrix[0, 1])
                    new_w, new_h = int(round(h * sin + w * cos)), int(round(h * cos + w * sin))
                    # Left to right, as the app adds them (floating point: the order can change the last digit).
                    matrix[0, 2] = matrix[0, 2] + new_w / 2.0 - centre[0]
                    matrix[1, 2] = matrix[1, 2] + new_h / 2.0 - centre[1]
                    w, h = new_w, new_h
                result = cv2.warpAffine(image, matrix, (w, h), flags=interpolation, borderMode=border, borderValue=value)
                return _keep_mask(image, result)
            """", ["_keep_mask"]);

        Add("_pad", """"
            def _pad(image, mode, size, border, value):
                """Padded to a square ("square") or to at least size = (width, height) ("to_size"), centred."""
                h, w = image.shape[:2]

                def centre(missing):
                    return missing // 2, missing - missing // 2

                if mode == "square":
                    (top, bottom), (left, right) = centre(max(0, w - h)), centre(max(0, h - w))
                else:
                    (top, bottom), (left, right) = centre(max(0, size[1] - h)), centre(max(0, size[0] - w))
                return cv2.copyMakeBorder(image, top, bottom, left, right, border, value=value)
            """");

        // ---- video ----

        Add("_video_plan", """"
            def _video_plan(path, first, last, step):
                """The frame numbers to process - every step-th from first to last (0 = the end) - and the frame rate."""
                capture = cv2.VideoCapture(str(path))
                if not capture.isOpened():
                    raise ValueError(f"'{Path(path).name}' cannot be opened as a video.")
                count, fps = int(capture.get(cv2.CAP_PROP_FRAME_COUNT)), capture.get(cv2.CAP_PROP_FPS)
                capture.release()
                if count <= 0:
                    raise ValueError("The video does not tell how many frames it has.")
                end = min(last, count - 1) if last > 0 else count - 1
                if first < 0 or first > end:
                    raise ValueError(f"The first frame ({first}) lies after the last one ({end}); the video has {count} frames.")
                return list(range(first, end + 1, step)), fps
            """", imports: ["from pathlib import Path"]);

        Add("_video_frames", """"
            def _video_frames(path, frames):
                """(frame number, image) for the given frames, read IN ORDER: the frames between are only grabbed."""
                capture = cv2.VideoCapture(str(path))
                try:
                    position = frames[0] if frames else 0
                    capture.set(cv2.CAP_PROP_POS_FRAMES, position)  # one jump to the first wanted frame
                    for wanted in frames:
                        while position < wanted:
                            if not capture.grab():
                                return
                            position += 1
                        ok, image = capture.read()
                        position += 1
                        if not ok or image is None:
                            return  # the container's frame count was an estimate
                        yield wanted, image
                finally:
                    capture.release()
            """");

        Add("_read_video_frame", """"
            def _read_video_frame(path, frame):
                """One frame of a video (seeking to it) and its time in seconds."""
                capture = cv2.VideoCapture(str(path))
                try:
                    if not capture.isOpened():
                        raise ValueError(f"'{Path(path).name}' cannot be opened as a video.")
                    fps = capture.get(cv2.CAP_PROP_FPS)
                    capture.set(cv2.CAP_PROP_POS_FRAMES, frame)
                    ok, image = capture.read()
                    if not ok or image is None:
                        raise ValueError(f"The video has no frame {frame}.")
                    return image, frame / fps if fps > 0 else 0.0
                finally:
                    capture.release()
            """", imports: ["from pathlib import Path"]);

        Add("_dataset_objects", """"
            def _dataset_objects(labels_per_class, polygons):
                """The annotated objects of every class, as the app finds them: (class, (x, y, w, h), area, outlines).
                Per class sorted by label; outlines (only with polygons) are the outer contours simplified to 1 px,
                largest first - a line or a single pixel gets its box as four corners."""
                objects = []
                for class_index, labels in enumerate(labels_per_class):
                    if labels is None:
                        continue
                    for label in np.unique(labels[labels > 0]):
                        ys, xs = np.nonzero(labels == label)
                        x, y = int(xs.min()), int(ys.min())
                        w, h = int(xs.max()) - x + 1, int(ys.max()) - y + 1
                        outlines = []
                        if polygons:
                            mask = np.where(labels[y:y + h, x:x + w] == label, 255, 0).astype(np.uint8)
                            contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE, offset=(x, y))
                            outlines = [p for p in (cv2.approxPolyDP(c, 1.0, True) for c in contours) if len(p) >= 3]
                            outlines.sort(key=cv2.contourArea, reverse=True)  # stable, like the app's OrderByDescending
                            if not outlines:
                                outlines = [np.array([[[x, y]], [[x + w, y]], [[x + w, y + h]], [[x, y + h]]], dtype=np.int32)]
                        objects.append((class_index, (x, y, w, h), len(xs), outlines))
                return objects
            """");

        Add("_dataset_preview", """"
            _CLASS_COLOURS = [(0, 165, 255), (255, 128, 0), (0, 200, 0), (200, 0, 200),
                              (0, 220, 220), (220, 220, 0), (80, 80, 255), (255, 255, 255)]


            def _dataset_preview(image, objects, names, polygons, all_outlines):
                """The picture with what the data set gets: boxes or outlines and class names, one colour per class."""
                if image.ndim == 2:
                    result = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)
                elif image.shape[2] == 4:
                    result = cv2.cvtColor(image, cv2.COLOR_BGRA2BGR)
                else:
                    result = image.copy()
                thickness = max(1, min(result.shape[0], result.shape[1]) // 250)
                text_thickness = max(1, thickness // 2)
                for class_index, (x, y, w, h), _, outlines in objects:
                    colour = _CLASS_COLOURS[class_index % len(_CLASS_COLOURS)]
                    if polygons:
                        cv2.polylines(result, outlines if all_outlines else outlines[:1], True, colour, thickness)
                    else:
                        cv2.rectangle(result, (x, y), (x + w - 1, y + h - 1), colour, thickness)
                    text_y = y - 3 * thickness if y >= 12 * thickness else y + h + 11 * thickness
                    name = names[class_index] if class_index < len(names) else f"class {class_index}"
                    cv2.putText(result, name, (x, text_y), cv2.FONT_HERSHEY_SIMPLEX, 0.4 * thickness, colour, text_thickness)
                return result
            """");

        Add("_read_camera_frame", """"
            def _read_camera_frame(device, width, height):
                """One frame of a camera (opened and closed again - slow; the command line keeps it open)."""
                capture = _open_camera(device, width, height)
                try:
                    ok, image = capture.read()
                    if not ok or image is None:
                        raise ValueError(f"Camera {device} delivered no picture.")
                    return image
                finally:
                    capture.release()
            """", requires: ["_open_camera"]);

        Add("_open_camera", """"
            def _open_camera(device, width, height):
                """Opens a camera, with the wished resolution when given (0 = the camera's default)."""
                capture = cv2.VideoCapture(device)
                if not capture.isOpened():
                    raise SystemExit(f"Camera {device} cannot be opened: is it connected, and not used by another application?")
                if width > 0 and height > 0:
                    capture.set(cv2.CAP_PROP_FRAME_WIDTH, width)
                    capture.set(cv2.CAP_PROP_FRAME_HEIGHT, height)
                return capture
            """");

        // ---- files (the command line part) ----

        Add("_read_image", """"
            def _read_image(path):
                """Reads an image as the app does: gray stays gray, colour becomes BGR (transparency dropped)."""
                data = np.fromfile(str(path), dtype=np.uint8)  # np.fromfile + imdecode: also non-ASCII paths on Windows
                image = cv2.imdecode(data, cv2.IMREAD_ANYCOLOR) if data.size else None
                if image is None:
                    raise ValueError(f"'{Path(path).name}' is not a supported image.")
                return image
            """", imports: ["from pathlib import Path"]);

        Add("_image_files", """"
            IMAGE_EXTENSIONS = {".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp"}


            def _image_files(location, patterns=""):
                """The image itself, or every image of a folder (optionally only those matching "*.png;scan_*")"""
                location = Path(location)
                if location.is_file():
                    return [location]
                if not location.is_dir():
                    raise FileNotFoundError(f"'{location}' is neither an image nor a folder.")
                wanted = [p.strip() for p in patterns.split(";") if p.strip()]
                files = {f for pattern in wanted for f in location.glob(pattern) if f.is_file()} if wanted else \
                    {f for f in location.iterdir() if f.is_file() and f.suffix.lower() in IMAGE_EXTENSIONS}
                return sorted(files, key=lambda f: f.name.lower())
            """", imports: ["from pathlib import Path"]);

        Add("_write_table", """"
            def _write_table(path, table):
                """A Table as CSV: a header row with the column names, then one line per row."""
                path = Path(path)
                path.parent.mkdir(parents=True, exist_ok=True)
                with open(path, "w", newline="", encoding="utf-8") as file:
                    writer = csv.writer(file)
                    writer.writerow(table.columns)
                    writer.writerows(table.rows)
            """", imports: ["import csv", "from pathlib import Path"]);

        Add("_write_image", """"
            def _write_image(path, image, jpeg_quality=95):
                """Writes an image as the app does; a label map is written in its colours."""
                path = Path(path)
                if image.dtype == np.int32:
                    image = _colorize_labels(image)
                parameters = [cv2.IMWRITE_JPEG_QUALITY, jpeg_quality] if path.suffix.lower() in (".jpg", ".jpeg") else []
                ok, data = cv2.imencode(path.suffix.lower(), image, parameters)
                if not ok:
                    raise ValueError(f"OpenCV could not encode the image as '{path.suffix}'.")
                path.parent.mkdir(parents=True, exist_ok=True)
                data.tofile(str(path))
            """", ["_colorize_labels"], ["from pathlib import Path"]);
    }
}
