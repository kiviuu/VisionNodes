using VisionNodes.Core.Scripting;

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

        // ---- the Python node: the worker's own conversions (one text, see PythonWorkerScript.Conversions) ----

        Add("_node_input", PythonWorkerScript.Conversions);

        Add("_python_node", """"
            _python_node_functions = {}

            def _python_node(code, inputs, outputs, rgb, variables=None):
                """
                A Python node: runs process() of the node's code like the app's worker does - the same conversions of the
                inputs (masks as bool, colour as RGB when rgb) and of the results (to the outputs' types). variables: the
                values the node's panel gave the code's variables, set in its module before the call.
                """
                function = _python_node_functions.get(code)
                if function is None:
                    namespace = {"__name__": "visionnodes_user_code"}
                    exec(compile(code, "<node code>", "exec"), namespace)
                    function = namespace.get("process")
                    if not callable(function):
                        raise ValueError("The code must define a function: def process(...)")
                    _python_node_functions[code] = function
                # A copy of every array: the code may change its inputs, other steps still read them.
                # None: an optional input that is not connected - the code gets None, as in the app.
                arguments = {name: None if value is None else float(value) if kind == "Number"
                             else _node_input(np.array(value, copy=True), kind, rgb)
                             for name, (value, kind) in inputs.items()}
                function.__globals__.update(variables or {})
                values = _node_results(function(**arguments), [name for name, _ in outputs])
                results = []
                for value, (name, kind) in zip(values, outputs):
                    value = _node_output(value, kind, name, rgb)
                    if value is None:
                        raise ValueError(f"process() returned None for the output '{name}'.")
                    results.append(value)
                return results
            """", ["_node_input"]);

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

        // ---- frequency domain (Algorithms/FrequencyDomain.cs) ----

        Add("_frequency_magnitude", """"
            def _frequency_magnitude(spectrum, logarithmic=True):
                """The spectrum as a picture: centred, log(1 + |F|) stretched to 0..255."""
                real, imaginary = cv2.split(spectrum)
                magnitude = cv2.magnitude(real, imaginary)
                if logarithmic:
                    magnitude = cv2.log(magnitude + np.float32(1))
                else:
                    # Scaled to the strongest frequency besides the mean (index 0, 0), which is clipped to white.
                    others = magnitude.copy()
                    others[0, 0] = 0
                    magnitude = np.minimum(magnitude, others.max())
                return cv2.normalize(np.fft.fftshift(magnitude), None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8U)
            """");

        Add("_frequency_spectrum", """"
            def _frequency_spectrum(image, logarithmic):
                """FFT spectrum node: (magnitude, phase) of the gray image, centred."""
                spectrum = cv2.dft(_to_gray(image).astype(np.float32), flags=cv2.DFT_COMPLEX_OUTPUT)
                real, imaginary = cv2.split(spectrum)
                phase = np.fft.fftshift(cv2.phase(real, imaginary))
                return _frequency_magnitude(spectrum, logarithmic), _convert_scale(phase, 255 / (2 * math.pi))
            """", ["_to_gray", "_frequency_magnitude", "_convert_scale"], ["import math"]);

        Add("_frequency_distance", """"
            def _frequency_distance(rows, cols, x0, y0):
                """Distance of every pixel from (x0, y0), in float64."""
                y, x = np.indices((rows, cols), dtype=np.float64)
                return np.sqrt((x - x0) * (x - x0) + (y - y0) * (y - y0))
            """");

        Add("_frequency_low_pass", """"
            def _frequency_low_pass(d, shape, cutoff, order):
                if shape == "Ideal":
                    return np.where(d <= cutoff, 1.0, 0.0)
                if shape == "Gaussian":
                    return np.exp(-(d * d) / (2 * cutoff * cutoff))
                return 1 / (1 + np.power(d / cutoff, 2 * order))
            """");

        Add("_frequency_transfer", """"
            def _frequency_transfer(rows, cols, kind, shape, cutoff, bandwidth, order):
                """Low / high / band transfer function H, centred, float32 (Gonzalez & Woods)."""
                d = _frequency_distance(rows, cols, cols // 2, rows // 2)
                if kind in ("BandPass", "BandStop"):
                    if shape == "Ideal":
                        h = np.where((d >= cutoff - bandwidth / 2) & (d <= cutoff + bandwidth / 2), 0.0, 1.0)
                    else:
                        # At the centre / on the ring a fraction is infinite: the limits (1 / 0) come out as in the app.
                        with np.errstate(divide="ignore", over="ignore"):
                            if shape == "Gaussian":
                                q = (d * d - cutoff * cutoff) / (d * bandwidth)
                                h = 1 - np.exp(-(q * q))
                            else:
                                q = d * bandwidth / (d * d - cutoff * cutoff)
                                h = 1 / (1 + np.power(q, 2 * order))
                else:
                    h = _frequency_low_pass(d, shape, cutoff, order)
                if kind in ("HighPass", "BandPass"):
                    h = 1 - h
                return h.astype(np.float32)
            """", ["_frequency_distance", "_frequency_low_pass"]);

        Add("_frequency_notch", """"
            def _frequency_notch(rows, cols, points, shape, radius, order):
                """Notch-reject H, centred, float32: a hole at every point and at its mirror image through the centre."""
                cx, cy = cols // 2, rows // 2
                h = np.ones((rows, cols))
                for px, py in points:
                    if px < 0 or py < 0 or px >= cols or py >= rows:
                        raise ValueError(f"The point ({px}, {py}) lies outside the spectrum ({cols} x {rows}).")
                    d = _frequency_distance(rows, cols, px, py)
                    mirror = _frequency_distance(rows, cols, 2 * cx - px, 2 * cy - py)
                    h = h * ((1 - _frequency_low_pass(d, shape, radius, order)) * (1 - _frequency_low_pass(mirror, shape, radius, order)))
                return h.astype(np.float32)
            """", ["_frequency_distance", "_frequency_low_pass"]);

        Add("_frequency_apply", """"
            def _frequency_apply(image, transfer, stretch):
                """
                Every channel's spectrum times H (centred), back to an image: 8 bits clipped, or stretched to 0..255.
                Also returns the spectrum of the gray image after the filter, as a picture.
                """
                h = np.fft.ifftshift(transfer)[..., None]
                channels = [image] if image.ndim == 2 else cv2.split(image)
                filtered = []
                for channel in channels:
                    spectrum = cv2.dft(channel.astype(np.float32), flags=cv2.DFT_COMPLEX_OUTPUT) * h
                    filtered.append(cv2.idft(spectrum, flags=cv2.DFT_SCALE | cv2.DFT_REAL_OUTPUT))
                merged = filtered[0] if len(filtered) == 1 else cv2.merge(filtered)
                result = (cv2.normalize(merged, None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8U) if stretch
                          else _convert_scale(merged, 1.0))
                gray = cv2.dft(_to_gray(image).astype(np.float32), flags=cv2.DFT_COMPLEX_OUTPUT) * h
                return result, _frequency_magnitude(gray)
            """", ["_to_gray", "_convert_scale", "_frequency_magnitude"]);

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

        Add("_pick_label", """"
            def _pick_label(labels, nearest_to_centre):
                """One object (label > 0): the most pixels, or the nearest to the middle; 0 when there is none."""
                ys, xs = np.nonzero(labels > 0)
                if xs.size == 0:
                    return 0
                ids = labels[ys, xs]
                values, index, areas = np.unique(ids, return_inverse=True, return_counts=True)
                if not nearest_to_centre:
                    return int(values[np.argmax(areas)])  # values ascending: the lower label wins a tie
                rows, cols = labels.shape
                # Doubled coordinates: the middle lies on the integer grid, so the distances are exact.
                dx = 2 * xs.astype(np.int64) - (cols - 1)
                dy = 2 * ys.astype(np.int64) - (rows - 1)
                distance = np.full(values.size, np.iinfo(np.int64).max, dtype=np.int64)
                np.minimum.at(distance, index.ravel(), dx * dx + dy * dy)
                # Nearest first, then more pixels, then the lower label (lexsort: the LAST key is the main one).
                return int(values[np.lexsort((values, -areas, distance))[0]])
            """");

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

        Add("_inpaint", """"
            def _inpaint(image, mask, telea, radius):
                """Fills the mask's white pixels from their surroundings (Telea or Navier-Stokes); no other pixel changes."""
                _require_same_size(image, "Image", mask, "Mask")
                source = image if _channels(image) == 1 else _with_channels(image, 3)
                return cv2.inpaint(source, mask, radius, cv2.INPAINT_TELEA if telea else cv2.INPAINT_NS)
            """", ["_require_same_size", "_channels", "_with_channels"]);

        Add("_draw_mask", """"
            def _draw_mask(image, strokes, invert):
                """A hand-painted 0 / 255 mask of the image's size: per stroke, thick lines through its points, then a circle at each."""
                mask = np.zeros(image.shape[:2], np.uint8)
                for value, radius, points in strokes:
                    for (x0, y0), (x1, y1) in zip(points, points[1:]):
                        cv2.line(mask, (x0, y0), (x1, y1), value, 2 * radius + 1)
                    for x, y in points:
                        cv2.circle(mask, (x, y), radius, value, -1)
                return cv2.bitwise_not(mask) if invert else mask
            """");

        Add("_inpaint_fsr", """"
            def _inpaint_fsr(image, mask, best):
                """Frequency selective reconstruction (xphoto) of the mask's white pixels; no other pixel changes."""
                _require_same_size(image, "Image", mask, "Mask")
                source = image if _channels(image) == 1 else _with_channels(image, 3)
                # xphoto: white = KNOWN pixels, the result array is filled in place, and the known pixels come
                # back changed by +-1 (floating point) - only the masked ones are taken from it.
                rebuilt = np.zeros_like(source)
                cv2.xphoto.inpaint(source, cv2.bitwise_not(mask), rebuilt,
                                   cv2.xphoto.INPAINT_FSR_BEST if best else cv2.xphoto.INPAINT_FSR_FAST)
                result = source.copy()
                result[mask != 0] = rebuilt[mask != 0]
                return result
            """", ["_require_same_size", "_channels", "_with_channels"]);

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

        Add("_evaluate_segmentation", """"
            def _evaluate_segmentation(found, truth, iou_min):
                """Found objects vs the true ones, as the app's Evaluate segmentation: pairs with IoU >= iou_min, best first
                (ties by label numbers), each object used once. Returns the comparison picture (correct green, wrong red,
                missed blue), F1, precision, recall, correct, wrong, missed, mean IoU of the matches, pixel IoU."""
                if found.shape != truth.shape:
                    raise ValueError(f"The found objects {found.shape[::-1]} and the ground truth {truth.shape[::-1]} differ in size.")
                f = found.ravel().astype(np.int64)
                t = truth.ravel().astype(np.int64)
                found_labels, found_areas = np.unique(f[f > 0], return_counts=True)
                truth_labels, truth_areas = np.unique(t[t > 0], return_counts=True)
                area_f = dict(zip(found_labels.tolist(), found_areas.tolist()))
                area_t = dict(zip(truth_labels.tolist(), truth_areas.tolist()))
                both = (f > 0) & (t > 0)
                pairs, overlaps = np.unique(f[both] * (1 << 32) + t[both], return_counts=True)
                candidates = []
                for pair, inter in zip(pairs.tolist(), overlaps.tolist()):
                    a, b = pair >> 32, pair & 0xFFFFFFFF
                    iou = inter / (area_f[a] + area_t[b] - inter)
                    if iou >= iou_min:
                        candidates.append((-iou, a, b))
                candidates.sort()
                matched_f, matched_t, iou_sum = set(), set(), 0.0
                for negative, a, b in candidates:
                    if a not in matched_f and b not in matched_t:
                        matched_f.add(a)
                        matched_t.add(b)
                        iou_sum += -negative
                correct = len(matched_f)
                wrong, missed = len(area_f) - correct, len(area_t) - correct
                any_count = int(np.count_nonzero((f > 0) | (t > 0)))
                precision = (1.0 if missed == 0 else 0.0) if correct + wrong == 0 else correct / (correct + wrong)
                recall = (1.0 if wrong == 0 else 0.0) if correct + missed == 0 else correct / (correct + missed)
                f1 = 1.0 if 2 * correct + wrong + missed == 0 else 2.0 * correct / (2 * correct + wrong + missed)
                comparison = np.zeros(found.shape + (3,), np.uint8)
                comparison[(truth > 0) & ~np.isin(truth, list(matched_t))] = (230, 120, 0)
                good = np.isin(found, list(matched_f))
                comparison[(found > 0) & ~good] = (0, 0, 230)
                comparison[(found > 0) & good] = (0, 200, 0)
                return (comparison, f1, precision, recall, float(correct), float(wrong), float(missed),
                        iou_sum / correct if correct else 0.0, float(both.sum()) / any_count if any_count else 1.0)
            """");

        Add("_active_contour", """"
            def _active_contour(image, start, box, count, force, sigma, alpha, beta, gamma, edge_weight, line_weight, balloon,
                                max_move, iterations, convergence, gvf_mu, gvf_iterations):
                """The app's Active contour: a closed snake of `count` points (Kass, Witkin, Terzopoulos) in scikit-image's
                scheme - (A + gamma I) x' = gamma x + f(x) with A from alpha (elasticity) and beta (rigidity), moves capped
                by max_move * tanh, scikit-image's convergence test - plus the balloon force and Gradient Vector Flow.
                It starts from the outline of the start mask's largest object, or (no mask) from the ellipse in `box`
                (x, y, width, height; width or height 0 = the image minus a 10 % margin). Returns the filled contour
                (mask), the image with the start (red) and the result (green), the force field picture and the number of
                iterations done."""
                gray = _to_gray(image)
                height, width = gray.shape[:2]
                if width < 2 or height < 2:
                    raise ValueError("The image is too small for a snake (at least 2 x 2 pixels).")

                # The start: the largest object's outline, evenly resampled by arc length - or the ellipse in the box.
                if start is not None:
                    if start.shape[:2] != gray.shape[:2]:
                        raise ValueError(f"The start mask ({start.shape[1]} x {start.shape[0]}) and the image "
                                         f"({width} x {height}) differ in size.")
                    contours, _ = cv2.findContours(start, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
                    if not contours:
                        raise ValueError("The start mask is empty: there is no object to start from.")
                    largest = 0
                    for i in range(1, len(contours)):
                        if cv2.contourArea(contours[i]) > cv2.contourArea(contours[largest]):
                            largest = i
                    polygon = contours[largest].reshape(-1, 2).astype(np.float64)
                    following = np.roll(polygon, -1, axis=0)
                    step = following - polygon
                    cumulative = np.concatenate([[0.0], np.cumsum(np.sqrt(step[:, 0] * step[:, 0] + step[:, 1] * step[:, 1]))])
                    total = cumulative[-1]
                    if total <= 0:
                        raise ValueError("The start object is a single pixel: it has no outline to start from.")
                    t = total * np.arange(count) / count
                    segment = np.searchsorted(cumulative[:-1], t, side="right") - 1
                    length = cumulative[segment + 1] - cumulative[segment]
                    fraction = np.where(length > 0, (t - cumulative[segment]) / np.where(length > 0, length, 1.0), 0.0)
                    points = polygon[segment] + (following[segment] - polygon[segment]) * fraction[:, None]
                else:
                    bx, by, bw, bh = box
                    if bw > 0 and bh > 0:
                        x0, y0 = max(bx, 0), max(by, 0)
                        bx, by, bw, bh = x0, y0, max(min(bx + bw, width) - x0, 0), max(min(by + bh, height) - y0, 0)
                    else:
                        bx, by, bw, bh = width // 10, height // 10, width * 8 // 10, height * 8 // 10
                    if bw < 2 or bh < 2:
                        raise ValueError("The box does not overlap the image (or is smaller than 2 x 2 pixels).")
                    angle = 2 * np.pi * np.arange(count) / count
                    points = np.stack([bx + (bw - 1) / 2.0 + (bw - 1) / 2.0 * np.cos(angle),
                                       by + (bh - 1) / 2.0 + (bh - 1) / 2.0 * np.sin(angle)], axis=1)
                n = len(points)
                if n < 8:
                    raise ValueError("A snake needs at least 8 points.")

                # The external force: scikit-image's image energy (w_line I + w_edge sobel(I) on the image in 0..1), or GVF.
                smooth = gray.astype(np.float64) * (1.0 / 255)
                if sigma > 0:
                    smooth = cv2.GaussianBlur(smooth, (0, 0), sigma, sigmaY=sigma, borderType=cv2.BORDER_REPLICATE)
                sobel_h = cv2.Sobel(smooth, cv2.CV_64F, 1, 0, ksize=3, scale=0.25, delta=0, borderType=cv2.BORDER_REFLECT)
                sobel_v = cv2.Sobel(smooth, cv2.CV_64F, 0, 1, ksize=3, scale=0.25, delta=0, borderType=cv2.BORDER_REFLECT)
                edge = np.sqrt((sobel_h * sobel_h + sobel_v * sobel_v) * 0.5)

                def gradient(field, dx, dy):
                    # (f[i+1] - f[i-1]) / 2; the border pixel repeated.
                    return cv2.Sobel(field, cv2.CV_64F, dx, dy, ksize=1, scale=0.5, delta=0, borderType=cv2.BORDER_REPLICATE)

                if force == "edge":
                    energy = cv2.addWeighted(smooth, line_weight, edge, edge_weight, 0)
                    force_x, force_y = gradient(energy, 1, 0), gradient(energy, 0, 1)
                else:
                    top = float(edge.max())
                    scale = 1.0 / top if top > 0 else 0.0
                    energy = cv2.multiply(edge, (scale, scale, scale, scale))
                    start_x, start_y = gradient(energy, 1, 0), gradient(energy, 0, 1)
                    strength = start_x * start_x + start_y * start_y
                    flow_x, flow_y = start_x.copy(), start_y.copy()
                    for _ in range(gvf_iterations):
                        lap = cv2.Laplacian(flow_x, cv2.CV_64F, ksize=1, scale=1, delta=0, borderType=cv2.BORDER_REPLICATE)
                        flow_x = flow_x + (gvf_mu * lap - strength * (flow_x - start_x))
                        lap = cv2.Laplacian(flow_y, cv2.CV_64F, ksize=1, scale=1, delta=0, borderType=cv2.BORDER_REPLICATE)
                        flow_y = flow_y + (gvf_mu * lap - strength * (flow_y - start_y))
                    # Its direction at the strength of the strongest edge (the raw field fades away from the edges).
                    weight = edge_weight * float(np.sqrt(strength).max())
                    magnitude = np.sqrt(flow_x * flow_x + flow_y * flow_y)
                    safe = np.where(magnitude > 0, magnitude, 1.0)
                    force_x = np.where(magnitude > 0, weight * flow_x / safe, 0.0) + line_weight * gradient(smooth, 1, 0)
                    force_y = np.where(magnitude > 0, weight * flow_y / safe, 0.0) + line_weight * gradient(smooth, 0, 1)

                # The internal energy: the cyclic pentadiagonal matrix, inverted once.
                matrix = np.zeros((n, n))
                for row in range(n):
                    for offset, second, fourth in ((-2, 0.0, 1.0), (-1, 1.0, -4.0), (0, -2.0, 6.0), (1, 1.0, -4.0), (2, 0.0, 1.0)):
                        matrix[row, (row + offset) % n] += -alpha * second + beta * fourth
                    matrix[row, row] += gamma
                ok, inverse = cv2.invert(matrix, flags=cv2.DECOMP_LU)
                if ok == 0:
                    raise ValueError("The snake's matrix cannot be inverted: raise gamma.")

                field_x, field_y = force_x.ravel(), force_y.ravel()

                def sample(field, x, y):
                    x0 = np.minimum(np.floor(x).astype(np.int64), width - 2)
                    y0 = np.minimum(np.floor(y).astype(np.int64), height - 2)
                    tx, ty = x - x0, y - y0
                    i = y0 * width + x0
                    return ((field[i] * (1 - tx) + field[i + 1] * tx) * (1 - ty)
                            + (field[i + width] * (1 - tx) + field[i + width + 1] * tx) * ty)

                def tanh(values):
                    # math.tanh (the C library's, as the app's Math.Tanh), not np.tanh: numpy's own differs in the
                    # last bit now and then - and a snake that does not settle amplifies that into whole pixels.
                    return np.fromiter(map(math.tanh, values), np.float64, len(values))

                x = np.clip(points[:, 0], 0, width - 1)
                y = np.clip(points[:, 1], 0, height - 1)
                start_points = points
                saved_x, saved_y = np.zeros((10, n)), np.zeros((10, n))
                done = iterations
                for i in range(iterations):
                    fx, fy = sample(field_x, x, y), sample(field_y, x, y)
                    if balloon != 0:
                        # The unit normal (perpendicular to the chord between the neighbours), turned away from the centre.
                        tx, ty = np.roll(x, -1) - np.roll(x, 1), np.roll(y, -1) - np.roll(y, 1)
                        length = np.sqrt(tx * tx + ty * ty)
                        safe = np.where(length > 0, length, 1.0)
                        nx, ny = np.where(length > 0, ty / safe, 0.0), np.where(length > 0, -tx / safe, 0.0)
                        # Sums one by one (cumsum), as the app adds: np.sum adds pairwise, and a collapsing snake's
                        # orientation can hinge on the last bit.
                        cx, cy = np.cumsum(x)[-1] / n, np.cumsum(y)[-1] / n
                        if np.cumsum(nx * (x - cx) + ny * (y - cy))[-1] < 0:
                            nx, ny = -nx, -ny
                        fx, fy = fx + balloon * nx, fy + balloon * ny
                    solved = cv2.gemm(inverse, np.stack([gamma * x + fx, gamma * y + fy], axis=1), 1, None, 0)
                    x = np.clip(x + max_move * tanh(solved[:, 0] - x), 0, width - 1)
                    y = np.clip(y + max_move * tanh(solved[:, 1] - y), 0, height - 1)
                    j = i % 11
                    if j < 10:
                        saved_x[j], saved_y[j] = x, y
                    elif np.min(np.max(np.abs(saved_x - x) + np.abs(saved_y - y), axis=1)) < convergence:
                        done = i + 1
                        break
                final = np.stack([x, y], axis=1)

                def fixed(p):
                    return np.round(p * 16).astype(np.int32)  # 1/16 pixel for shift 4; half to even, as the app

                mask = np.zeros((height, width), np.uint8)
                cv2.fillPoly(mask, [fixed(final)], 255, cv2.LINE_8, 4)
                overlay = _with_channels(image, 3).copy()
                cv2.polylines(overlay, [fixed(start_points)], True, (0, 0, 255), 1, cv2.LINE_AA, 4)
                cv2.polylines(overlay, [fixed(final)], True, (0, 255, 0), 1, cv2.LINE_AA, 4)

                # The force field: the energy in gray, an arrow every few pixels (length relative to the strongest).
                picture = cv2.cvtColor(cv2.normalize(energy, None, 0, 255, cv2.NORM_MINMAX, cv2.CV_8U), cv2.COLOR_GRAY2BGR)
                grid = max(4, min(width, height) // 20)
                spots = [(gx, gy) for gy in range(grid // 2, height, grid) for gx in range(grid // 2, width, grid)]
                strongest = 0.0
                for gx, gy in spots:
                    i = gy * width + gx
                    strongest = max(strongest, math.sqrt(field_x[i] * field_x[i] + field_y[i] * field_y[i]))
                if strongest > 0:
                    scale = 0.8 * grid / strongest
                    for gx, gy in spots:
                        i = gy * width + gx
                        ex, ey = float(field_x[i]) * scale, float(field_y[i]) * scale
                        if math.sqrt(ex * ex + ey * ey) < 1:
                            continue
                        cv2.arrowedLine(picture, (gx * 16, gy * 16), (int(round((gx + ex) * 16)), int(round((gy + ey) * 16))),
                                        (0, 140, 255), 1, cv2.LINE_AA, 4, 0.3)
                return mask, overlay, picture, float(done)
            """", ["_to_gray", "_with_channels"], ["import math"]);

        Add("_level_set", """"
            def _level_set(image, start, model, start_kind, box, square_size, iterations, smoothing, lambda1, lambda2,
                           balloon, edge_sigma, edge_alpha, threshold):
                """The app's Level set: morphological Chan-Vese or geodesic active contour (Marquez-Neila, Baumela, Alvarez),
                in the order of scikit-image's morphological_chan_vese / morphological_geodesic_active_contour, with
                exact means, the curvature operator restarting with SI o IS, and an early stop when the region is what
                it was two iterations before (from then on it stands still or flips between two states). Chan-Vese on a colour image adds the channels' squared differences (vector Chan-Vese).
                The start: the start mask (not None), the ellipse in `box` or a checkerboard of `square_size`.
                Returns the region (0 / 255), the image with the start (red) and result (green) outlines, the
                stopping image (geodesic; None for Chan-Vese) and the number of iterations done."""
                image = _with_channels(image, 1 if _channels(image) == 1 else 3)
                height, width = image.shape[:2]
                if width < 2 or height < 2:
                    raise ValueError("The image is too small for a level set (at least 2 x 2 pixels).")
                show_start = True
                if start is not None:
                    if start.shape[:2] != image.shape[:2]:
                        raise ValueError(f"The start mask ({start.shape[1]} x {start.shape[0]}) and the image "
                                         f"({width} x {height}) differ in size.")
                    u = (start > 0).astype(np.uint8)
                elif start_kind == "checkerboard":
                    rows, columns = np.mgrid[0:height, 0:width]
                    u = (((rows // square_size) & 1) ^ ((columns // square_size) & 1)).astype(np.uint8)
                    show_start = False
                else:
                    bx, by, bw, bh = box
                    if bw > 0 and bh > 0:
                        x0, y0 = max(bx, 0), max(by, 0)
                        bx, by, bw, bh = x0, y0, max(min(bx + bw, width) - x0, 0), max(min(by + bh, height) - y0, 0)
                    else:
                        bx, by, bw, bh = width // 10, height // 10, width * 8 // 10, height * 8 // 10
                    if bw < 2 or bh < 2:
                        raise ValueError("The box does not overlap the image (or is smaller than 2 x 2 pixels).")
                    u = np.zeros((height, width), np.uint8)
                    # shift 1: halves of a pixel - the centre of an even-sized box lies between two pixels.
                    cv2.ellipse(u, (2 * bx + bw - 1, 2 * by + bh - 1), (bw - 1, bh - 1), 0, 0, 360, 1, -1, cv2.LINE_8, 1)
                start_region = u.copy()

                lines = [np.eye(3, dtype=np.uint8), np.array([[0, 1, 0]] * 3, np.uint8),
                         np.flipud(np.eye(3, dtype=np.uint8)).copy(), np.array([[0, 0, 0], [1, 1, 1], [0, 0, 0]], np.uint8)]

                def sup_inf(v):
                    result = None
                    for line in lines:
                        one = cv2.erode(v, line, borderType=cv2.BORDER_CONSTANT, borderValue=0)
                        result = one if result is None else np.maximum(result, one)
                    return result

                def inf_sup(v):
                    result = None
                    for line in lines:
                        one = cv2.dilate(v, line, borderType=cv2.BORDER_CONSTANT, borderValue=0)
                        result = one if result is None else np.minimum(result, one)
                    return result

                phase = 0
                history = [None, None]  # the regions before the last two iterations
                stopping = None
                done = iterations
                if model == "chan-vese":
                    values = image.astype(np.int64).reshape(height, width, -1)
                    channels = values.shape[2]
                    as_float = values.astype(np.float64)
                else:
                    gray = image if image.ndim == 2 else cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
                    smooth = cv2.GaussianBlur(gray.astype(np.float64) * (1.0 / 255), (0, 0), edge_sigma, sigmaY=edge_sigma,
                                              borderType=cv2.BORDER_REPLICATE)
                    dx = cv2.Sobel(smooth, cv2.CV_64F, 1, 0, ksize=1, scale=0.5, delta=0, borderType=cv2.BORDER_REPLICATE)
                    dy = cv2.Sobel(smooth, cv2.CV_64F, 0, 1, ksize=1, scale=0.5, delta=0, borderType=cv2.BORDER_REPLICATE)
                    g = 1.0 / np.sqrt(1.0 + edge_alpha * np.sqrt(dx * dx + dy * dy))
                    stopping = np.round(g * 255).astype(np.uint8)
                    g_rows, g_columns = np.gradient(g)
                    limit = threshold if threshold > 0 else np.percentile(g, 40)
                    pushed = g > limit / abs(balloon) if balloon != 0 else None
                    square = np.ones((3, 3), np.uint8)

                for iteration in range(iterations):
                    history[iteration % 2] = u.copy()
                    if model == "chan-vese":
                        # The means inside and outside: sums of whole numbers, one division.
                        inside_mask = u != 0
                        count_in = int(np.count_nonzero(inside_mask))
                        count_out = u.size - count_in
                        to_inside = np.zeros((height, width))
                        to_outside = np.zeros((height, width))
                        for k in range(channels):
                            channel = values[:, :, k]
                            sum_in = int(channel[inside_mask].sum())
                            sum_out = int(channel.sum()) - sum_in
                            c1 = sum_in / count_in if count_in > 0 else 0.0
                            c0 = sum_out / count_out if count_out > 0 else 0.0
                            a = as_float[:, :, k] - c1
                            b = as_float[:, :, k] - c0
                            to_inside = to_inside + a * a
                            to_outside = to_outside + b * b
                        rows_gradient, columns_gradient = np.gradient(u.astype(np.float64))
                        band = (rows_gradient != 0) | (columns_gradient != 0)
                        attachment = lambda1 * to_inside - lambda2 * to_outside
                        u[band & (attachment < 0)] = 1
                        u[band & (attachment > 0)] = 0
                    else:
                        if pushed is not None:
                            # The balloon: one step of growth or shrinking - only where the edges are weak.
                            if balloon > 0:
                                moved = cv2.dilate(u, square, borderType=cv2.BORDER_CONSTANT, borderValue=0)
                            else:
                                moved = cv2.erode(u, square, borderType=cv2.BORDER_CONSTANT, borderValue=0)
                            u[pushed] = moved[pushed]
                        du_rows, du_columns = np.gradient(u.astype(np.float64))
                        attachment = 0.0 + g_rows * du_rows
                        attachment = attachment + g_columns * du_columns
                        u[attachment > 0] = 1
                        u[attachment < 0] = 0
                    for _ in range(smoothing):
                        u = sup_inf(inf_sup(u)) if phase == 0 else inf_sup(sup_inf(u))
                        phase ^= 1
                    if iteration >= 1 and np.array_equal(u, history[(iteration + 1) % 2]):
                        done = iteration + 1
                        break

                mask = (u * 255).astype(np.uint8)
                overlay = _with_channels(image, 3).copy()
                if show_start:
                    contours, _ = cv2.findContours(start_region, cv2.RETR_LIST, cv2.CHAIN_APPROX_NONE)
                    cv2.drawContours(overlay, contours, -1, (0, 0, 255), 1, cv2.LINE_8)
                contours, _ = cv2.findContours(mask, cv2.RETR_LIST, cv2.CHAIN_APPROX_NONE)
                cv2.drawContours(overlay, contours, -1, (0, 255, 0), 1, cv2.LINE_8)
                return mask, overlay, stopping, float(done)
            """", ["_with_channels", "_channels"]);

        Add("_segmentation_overlap", """"
            def _segmentation_overlap(found, truth):
                """The foreground as one mask, as the app's Evaluate segmentation: Dice, the area difference (pixels, and percent
                of the true area), the Hausdorff distance of the outlines and its 95th percentile (medpy's definition: the
                outline = the mask minus its erosion with a 3 x 3 cross, the image border counts as background). None where a
                value has no meaning: a percentage of an empty truth, a distance to a missing outline."""
                a = np.where(found > 0, 255, 0).astype(np.uint8)
                b = np.where(truth > 0, 255, 0).astype(np.uint8)
                found_area, truth_area = int(np.count_nonzero(a)), int(np.count_nonzero(b))
                shared = int(np.count_nonzero(a & b))
                dice = 1.0 if found_area + truth_area == 0 else 2.0 * shared / (found_area + truth_area)
                difference = float(found_area - truth_area)
                if truth_area:
                    percent = 100.0 * (found_area - truth_area) / truth_area
                else:
                    percent = 0.0 if found_area == 0 else None
                if found_area == 0 or truth_area == 0:
                    none = 0.0 if found_area == truth_area else None
                    return dice, difference, percent, none, none
                cross = cv2.getStructuringElement(cv2.MORPH_CROSS, (3, 3))

                def outline(mask):
                    return cv2.subtract(mask, cv2.erode(mask, cross, borderType=cv2.BORDER_CONSTANT, borderValue=0))

                def distances(source, target):
                    # The exact Euclidean distance to the nearest pixel of the target outline (its zero pixels).
                    distance = cv2.distanceTransform(cv2.bitwise_not(target), cv2.DIST_L2, cv2.DIST_MASK_PRECISE)
                    return distance[source > 0].astype(np.float64)

                outline_a, outline_b = outline(a), outline(b)
                both_ways = np.concatenate([distances(outline_a, outline_b), distances(outline_b, outline_a)])
                return dice, difference, percent, float(both_ways.max()), float(np.percentile(both_ways, 95))
            """");

        Add("_read_ground_truth", """"
            def _read_ground_truth(folder, pattern, stem, ext, frame, regions=True):
                """The true objects of one image, as the app's Ground truth node: the file named by pattern ({name},
                {ext}, {frame}; * and ? match anything) read as stored, then one object per connected region of one
                value (regions) or per value. Returns the label map (int32)."""
                folder = Path(folder)
                name = (pattern.replace("{name}", stem).replace("{ext}", ext)
                        .replace("{frame}", "" if frame is None else str(frame)))
                if "*" in name or "?" in name:
                    matches = sorted((p for p in folder.glob(name) if p.suffix.lower() in IMAGE_EXTENSIONS),
                                     key=lambda p: str(p).lower())
                    if not matches:
                        raise FileNotFoundError(f"No ground truth for '{stem}': no image matches '{name}' in '{folder}'.")
                    path = matches[0]
                else:
                    path = folder / name
                    if not path.is_file():
                        raise FileNotFoundError(f"No ground truth for '{stem}': '{name}' is not in '{folder}'.")
                raw = cv2.imdecode(np.fromfile(str(path), dtype=np.uint8), cv2.IMREAD_UNCHANGED)
                if raw is None:
                    raise ValueError(f"'{path.name}' is not a readable image.")
                if raw.ndim == 2:
                    key = raw.astype(np.int32)
                else:
                    if raw.dtype != np.uint8:
                        raise ValueError("A colour ground truth image must have 8 bits per channel.")
                    key = raw[:, :, 0].astype(np.int32) + raw[:, :, 1].astype(np.int32) * 256 + raw[:, :, 2].astype(np.int32) * 65536
                values = np.unique(key[key > 0])
                labels = np.zeros(key.shape, np.int32)
                if not regions:
                    labels[key > 0] = np.searchsorted(values, key[key > 0]) + 1
                    return labels
                start = 0
                for value in values.tolist():
                    mask = (key == value).astype(np.uint8)
                    count, parts = cv2.connectedComponents(mask, connectivity=8, ltype=cv2.CV_32S)
                    labels[mask > 0] = parts[mask > 0] + start
                    start += count - 1
                return labels
            """", ["_image_files"], ["from pathlib import Path"]);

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

        Add("_yolo", """"
            _YOLO_NETS = {}


            def _yolo_net(path):
                """The model, loaded once per file - and again when the file has changed (e.g. trained again)."""
                stat = os.stat(path)
                key = (os.path.abspath(path), stat.st_mtime_ns, stat.st_size)
                net = _YOLO_NETS.get(key)
                if net is None:
                    # From bytes: OpenCV's own file reading cannot open non-ASCII paths on Windows.
                    net = cv2.dnn.readNetFromONNX(np.fromfile(path, dtype=np.uint8))
                    _YOLO_NETS[key] = net
                return net


            def _yolo_mask(coefficients, protos, box, scale_x, scale_y, left, top, input_w, input_h):
                """
                An object's mask inside its box (0 / 255): the prototypes under the box weighted by its coefficients
                (summed in float64, one prototype after the other - as the app), scaled to the box by warpAffine.
                """
                count, height, width = protos.shape
                x, y, w, h = box
                rx, ry = width / input_w, height / input_h
                a, b = scale_x * rx, ((x + 0.5) * scale_x + left) * rx - 0.5
                c, d = scale_y * ry, ((y + 0.5) * scale_y + top) * ry - 0.5
                u0 = min(max(int(math.floor(b)) - 1, 0), width - 1)
                u1 = min(max(int(math.ceil(a * (w - 1) + b)) + 2, u0 + 1), width)
                v0 = min(max(int(math.floor(d)) - 1, 0), height - 1)
                v1 = min(max(int(math.ceil(c * (h - 1) + d)) + 2, v0 + 1), height)
                logits = np.zeros((v1 - v0, u1 - u0), np.float64)
                for j in range(count):
                    logits += float(coefficients[j]) * protos[j, v0:v1, u0:u1].astype(np.float64)
                transform = np.array([[a, 0.0, b - u0], [0.0, c, d - v0]], np.float64)
                scaled = cv2.warpAffine(logits, transform, (w, h), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP,
                                        borderMode=cv2.BORDER_REPLICATE)
                return cv2.compare(scaled, 0.0, cv2.CMP_GT)


            def _yolo(image, path, input_w, input_h, names, confidence, overlap, keep, segment):
                """
                A YOLO model (ONNX) on the image: overlay, objects (labels, 1 = most confident), count, table (+ Area for
                segmentation). Letterbox as Ultralytics does it; outputs [1, 4 + classes (+ m), boxes] (v8 / 11) or
                [1, boxes, 6 (+ m)] (end-to-end), plus the mask prototypes [1, m, h, w] of a segmentation model.
                """
                h, w = image.shape[:2]
                scale = min(input_h / h, input_w / w)
                new_w, new_h = int(round(w * scale)), int(round(h * scale))
                dw, dh = (input_w - new_w) / 2.0, (input_h - new_h) / 2.0
                left, top = int(round(dw - 0.1)), int(round(dh - 0.1))
                right, bottom = int(round(dw + 0.1)), int(round(dh + 0.1))
                bgr = _with_channels(image, 3)
                resized = bgr if (bgr.shape[1], bgr.shape[0]) == (new_w, new_h) else \
                    cv2.resize(bgr, (new_w, new_h), interpolation=cv2.INTER_LINEAR)
                padded = cv2.copyMakeBorder(resized, top, bottom, left, right, cv2.BORDER_CONSTANT, value=(114, 114, 114))
                net = _yolo_net(path)
                net.setInput(cv2.dnn.blobFromImage(padded, 1 / 255.0, swapRB=True, crop=False))
                outputs = net.forward(net.getUnconnectedOutLayersNames())
                output = next((o for o in outputs if o.ndim == 3), None)
                protos = next((o for o in outputs if o.ndim == 4), None)
                if output is None or output.shape[0] != 1:
                    raise ValueError(f"The model's output has the shape {[list(o.shape) for o in outputs]}; a YOLO model gives "
                                     f"[1, 4 + classes, boxes] or [1, boxes, 6] (and the mask prototypes [1, 32, h, w] for segmentation).")
                if segment and protos is None:
                    raise ValueError("This model gives no masks (no mask prototypes among its outputs): it is a detection "
                                     "model - use the YOLO detector.")
                m = 0 if protos is None else protos.shape[1]
                rows, columns = output.shape[1], output.shape[2]
                data = output[0]
                candidates = []  # (index, class, score, x1, y1, x2, y2, (x, y, width, height), coefficients)

                def add(index, cls, score, x1, y1, x2, y2, coefficients):
                    # Input pixels -> image pixels, clipped, rounded half to even (as the app); empty boxes are dropped.
                    x1 = min(max((x1 - left) / scale, 0.0), float(w))
                    y1 = min(max((y1 - top) / scale, 0.0), float(h))
                    x2 = min(max((x2 - left) / scale, 0.0), float(w))
                    y2 = min(max((y2 - top) / scale, 0.0), float(h))
                    l, t, r, b = int(round(x1)), int(round(y1)), int(round(x2)), int(round(y2))
                    if r > l and b > t:
                        candidates.append((index, cls, score, x1, y1, x2, y2, (l, t, r - l, b - t), coefficients))

                if columns == 6 + m and rows > columns:
                    for i in range(rows):
                        score, cls = float(data[i, 4]), int(data[i, 5])
                        if score >= confidence and (keep is None or cls in keep):
                            add(i, cls, score, float(data[i, 0]), float(data[i, 1]), float(data[i, 2]), float(data[i, 3]),
                                data[i, 6:6 + m])
                else:
                    classes = rows - 4 - m
                    if classes < 1:
                        raise ValueError(f"The model's output has {rows} rows per box; a detection model has 4 + one per class.")
                    best = np.argmax(data[4:4 + classes], axis=0)
                    best_score = data[4:4 + classes][best, np.arange(columns)].astype(np.float64)
                    for i in np.nonzero(best_score >= confidence)[0]:
                        cls = int(best[i])
                        if keep is None or cls in keep:
                            cx, cy, bw, bh = (float(data[k, i]) for k in range(4))
                            add(int(i), cls, float(best_score[i]), cx - bw / 2, cy - bh / 2, cx + bw / 2, cy + bh / 2,
                                data[4 + classes:4 + classes + m, i])
                    # Non-maximum suppression class by class (OpenCV's, on the unrounded boxes).
                    kept = []
                    for cls in sorted({c[1] for c in candidates}):
                        members = [c for c in candidates if c[1] == cls]
                        indices = cv2.dnn.NMSBoxes([(c[3], c[4], c[5] - c[3], c[6] - c[4]) for c in members],
                                                   [c[2] for c in members], 0.0, overlap)
                        kept.extend(members[int(i)] for i in np.array(indices).flatten())
                    candidates = kept
                candidates.sort(key=lambda c: (-c[2], c[1], c[0]))
                found = candidates[:300]
                masks = [None] * len(found)
                if segment:
                    proto_data = protos[0]
                    masks = [_yolo_mask(c[8], proto_data, c[7], new_w / w, new_h / h, left, top, input_w, input_h) for c in found]

                overlay = bgr.copy()
                labels = np.zeros((h, w), np.int32)
                thickness = max(1, min(h, w) // 250)
                text_thickness = max(1, thickness // 2)
                for rank in range(len(found) - 1, -1, -1):  # the least confident first: the most confident ends on top
                    _, cls, score, _, _, _, _, (x, y, bw, bh), _ = found[rank]
                    colour = _CLASS_COLOURS[cls % len(_CLASS_COLOURS)]
                    mask = masks[rank]
                    if mask is not None:
                        # Half way to the class colour, in whole numbers: (pixel + colour + 1) // 2.
                        part, inside = overlay[y:y + bh, x:x + bw], mask > 0
                        part[inside] = ((part[inside].astype(np.uint16) + np.array(colour, np.uint16) + 1) // 2).astype(np.uint8)
                        labels[y:y + bh, x:x + bw][inside] = rank + 1
                    else:
                        labels[y:y + bh, x:x + bw] = rank + 1
                    cv2.rectangle(overlay, (x, y), (x + bw - 1, y + bh - 1), colour, thickness)
                    text_y = y - 3 * thickness if y >= 12 * thickness else y + bh + 11 * thickness
                    name = names[cls] if cls < len(names) else f"class {cls}"
                    percent = int(math.floor(score * 100.0 + 0.5))
                    cv2.putText(overlay, f"{name} {percent}%", (x, text_y), cv2.FONT_HERSHEY_SIMPLEX, 0.4 * thickness,
                                colour, text_thickness)
                rows_out = [[float(c[1]), c[2], float(c[7][0]), float(c[7][1]), float(c[7][2]), float(c[7][3])] for c in found]
                columns_out = ["Class", "Confidence", "X", "Y", "Width", "Height"]
                if segment:
                    columns_out.append("Area")
                    for row, mask in zip(rows_out, masks):
                        row.append(float(np.count_nonzero(mask)))
                return overlay, labels, float(len(found)), Table(columns_out, rows_out)
            """", ["_with_channels", "_dataset_preview", "Table"], ["import math", "import os"]);

        Add("_yolo_classify", """"
            def _yolo_classify(image, path, input_w, input_h, names, top):
                """
                A YOLO classification model (ONNX) on the image: overlay ("name 92%"), class, confidence, table of the
                most likely classes. The image covers the input (shrunk with INTER_AREA, enlarged bilinearly) and its
                middle is cut out - Ultralytics' Resize + CenterCrop.
                """
                bgr = _with_channels(image, 3)
                h, w = bgr.shape[:2]
                if w * input_h <= h * input_w:
                    scaled_w, scaled_h = input_w, max(input_h, int(input_w * h / w))
                else:
                    scaled_w, scaled_h = max(input_w, int(input_h * w / h)), input_h
                if (scaled_w, scaled_h) != (w, h):
                    shrink = scaled_w < w or scaled_h < h
                    resized = cv2.resize(bgr, (scaled_w, scaled_h), interpolation=cv2.INTER_AREA if shrink else cv2.INTER_LINEAR)
                else:
                    resized = bgr
                left, top_edge = int(round((scaled_w - input_w) / 2.0)), int(round((scaled_h - input_h) / 2.0))
                crop = np.ascontiguousarray(resized[top_edge:top_edge + input_h, left:left + input_w])
                net = _yolo_net(path)
                net.setInput(cv2.dnn.blobFromImage(crop, 1 / 255.0, swapRB=True, crop=False))
                output = net.forward()
                if output.ndim != 2 or output.shape[0] != 1:
                    raise ValueError(f"The model's output has the shape {list(output.shape)}; a YOLO classification model gives "
                                     f"[1, classes]. For a detection or segmentation model use the YOLO detector or YOLO segmentation.")
                scores = sorted(((-float(p), c) for c, p in enumerate(output[0])))
                if not scores:
                    raise ValueError("The model gives no classes.")
                best_probability, best = -scores[0][0], scores[0][1]
                overlay = bgr.copy()
                name = names[best] if best < len(names) else f"class {best}"
                _caption(overlay, f"{name} {int(math.floor(best_probability * 100.0 + 0.5))}%")
                rows = [[float(c), -p] for p, c in scores[:top]]
                return overlay, float(best), best_probability, Table(["Class", "Confidence"], rows)
            """", ["_yolo", "_with_channels", "_caption", "Table"], ["import math"]);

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

        // ---- background subtraction (Algorithms/BackgroundSubtraction.cs: BackgroundModel) ----

        Add("_background_model", """"
            def _background_model(method, history, threshold, shadows):
                """MOG2 or KNN like the app's: threshold 0 = the method's default; shadows: detected (and left out of the objects)."""
                if method == "Knn":
                    return cv2.createBackgroundSubtractorKNN(history, threshold if threshold > 0 else 400.0, shadows)
                return cv2.createBackgroundSubtractorMOG2(history, threshold if threshold > 0 else 16.0, shadows)
            """");

        Add("_background_apply", """"
            def _background_apply(model, image):
                """Learns from the frame: its moving objects (0 / 255, shadows left out) and the background so far."""
                raw = model.apply(image)
                return cv2.threshold(raw, 127, 255, cv2.THRESH_BINARY)[1], model.getBackgroundImage()
            """");

        Add("_video_frames_background", """"
            def _video_frames_background(path, frames, model, warmup):
                """
                Like _video_frames, with background subtraction: the model starts warmup frames before the first wanted
                frame and learns from EVERY frame in order (also the skipped ones). Yields (frame number, image, moving
                objects, background).
                """
                capture = cv2.VideoCapture(str(path))
                try:
                    position = max(0, frames[0] - warmup) if frames else 0
                    capture.set(cv2.CAP_PROP_POS_FRAMES, position)
                    for wanted in frames:
                        while position < wanted:
                            ok, skipped = capture.read()
                            if not ok or skipped is None:
                                return
                            model.apply(skipped)
                            position += 1
                        ok, image = capture.read()
                        position += 1
                        if not ok or image is None:
                            return  # the container's frame count was an estimate
                        moving, background = _background_apply(model, image)
                        yield wanted, image, moving, background
                finally:
                    capture.release()
            """", ["_background_apply"]);

        Add("_read_video_frame_background", """"
            def _read_video_frame_background(path, frame, model, warmup):
                """One frame after the model learned from the warmup frames before it: image, time, moving objects, background."""
                capture = cv2.VideoCapture(str(path))
                try:
                    if not capture.isOpened():
                        raise ValueError(f"'{Path(path).name}' cannot be opened as a video.")
                    fps = capture.get(cv2.CAP_PROP_FPS)
                    start = max(0, frame - warmup)
                    capture.set(cv2.CAP_PROP_POS_FRAMES, start)
                    for position in range(start, frame + 1):
                        ok, image = capture.read()
                        if not ok or image is None:
                            raise ValueError(f"The video has no frame {position}.")
                        if position < frame:
                            model.apply(image)
                    moving, background = _background_apply(model, image)
                    return image, frame / fps if fps > 0 else 0.0, moving, background
                finally:
                    capture.release()
            """", ["_background_apply"], ["from pathlib import Path"]);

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
            def _dataset_objects(labels_per_class, polygons, classes=None):
                """The annotated objects of every class, as the app finds them: (class, (x, y, w, h), area, outlines).
                Map by map, sorted by label; `classes` names the class of every map (default: map i = class i - with
                corrections, extra layers follow the class maps). Outlines (only with polygons) are the outer contours
                simplified to 1 px, largest first - a line or a single pixel gets its box as four corners."""
                objects = []
                for map_index, labels in enumerate(labels_per_class):
                    if labels is None:
                        continue
                    class_index = map_index if classes is None else classes[map_index]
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

        Add("_apply_corrections", """"
            def _apply_corrections(labels_per_class, correction, size):
                """The label maps with the review window's corrections of one image, as layers (maps, classes): the
                class maps, then extra maps for the objects that were moved, re-classed or added - the app's
                AnnotationCorrections.Apply step by step. Why layers: one label map cannot hold two OVERLAPPING objects
                (a pixel has one label), so a new object goes into the first extra layer of its class where it is free.
                An edited object is found again by its class and box: the best overlap of at least 0.5."""
                classes = list(range(len(labels_per_class)))
                if correction is None or not (correction["edits"] or correction["added"]):
                    return list(labels_per_class), classes
                maps = [None if labels is None else labels.copy() for labels in labels_per_class]  # never the pipeline's
                height, width = size
                extra = []  # (map, class) of the extra layers, in the order they are made

                def box_mask(box):
                    x, y, w, h = box
                    mask = np.zeros((height, width), bool)
                    x0, y0, x1, y1 = max(x, 0), max(y, 0), min(x + w, width), min(y + h, height)
                    if x1 > x0 and y1 > y0:
                        mask[y0:y1, x0:x1] = True
                    return mask

                def overlap(a, b):
                    iw = min(a[0] + a[2], b[0] + b[2]) - max(a[0], b[0])
                    ih = min(a[1] + a[3], b[1] + b[3]) - max(a[1], b[1])
                    common = float(iw * ih) if iw >= 0 and ih >= 0 else 0.0
                    union = float(a[2] * a[3]) + float(b[2] * b[3]) - common
                    return 0.0 if union <= 0 else common / union

                def add_object(class_index, mask):
                    if not mask.any():
                        return  # a box completely outside the picture
                    for layer, layer_class in extra:
                        if layer_class == class_index and not (layer[mask] != 0).any():
                            layer[mask] = int(layer.max()) + 1
                            return
                    layer = np.zeros((height, width), np.int32)
                    layer[mask] = 1
                    extra.append((layer, class_index))

                found = {}  # per class: the objects before its first edit - two edits must not claim one object
                for class_index, box, removed, new_class, new_box in correction["edits"]:
                    if not 0 <= class_index < len(maps) or maps[class_index] is None:
                        continue
                    labels = maps[class_index]
                    if class_index not in found:
                        found[class_index] = [(label, (x, y, w, h)) for label, _, x, y, w, h in _label_regions(labels)]
                    best, best_overlap = None, 0.5
                    for region in found[class_index]:  # by label; a later one wins a tie, like the app
                        value = overlap(region[1], box)
                        if value >= best_overlap:
                            best, best_overlap = region, value
                    if best is None:
                        continue  # the pipeline no longer finds this object: nothing to correct
                    found[class_index].remove(best)
                    mask = labels == best[0]
                    target = class_index if new_class is None else new_class
                    if not removed and 0 <= target < len(maps):
                        add_object(target, box_mask(new_box) if new_box is not None else mask)
                    labels[mask] = 0  # gone from where it was found
                for class_index, box in correction["added"]:
                    if 0 <= class_index < len(maps):
                        add_object(class_index, box_mask(box))
                return maps + [layer for layer, _ in extra], classes + [c for _, c in extra]
            """", ["_label_regions"]);

        Add("_dataset_preview", """"
            _CLASS_COLOURS = [(0, 165, 255), (255, 128, 0), (0, 200, 0), (200, 0, 200),
                              (0, 220, 220), (220, 220, 0), (80, 80, 255), (255, 255, 255)]


            def _dataset_preview(image, objects, names, polygons, all_outlines, caption=None):
                """The picture with what the data set gets: boxes or outlines and class names, one colour per class
                (and for classification the image's class in the top left corner)."""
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
                if caption is not None:
                    _caption(result, caption)
                return result


            def _image_class(objects, names, background):
                """Classification: the class whose objects cover the most pixels (lower number on a tie), else background."""
                if not objects:
                    return background
                pixels = {}
                for class_index, _, area, _ in objects:
                    pixels[class_index] = pixels.get(class_index, 0) + area
                best = min(pixels, key=lambda c: (-pixels[c], c))
                return names[best] if best < len(names) else f"class {best}"
            """", ["_caption"]);

        Add("_caption", """"
            def _caption(image, text):
                """White text with a black edge in the top left corner (drawn into the image)."""
                thickness = max(1, min(image.shape[0], image.shape[1]) // 250)
                origin, scale = (4 * thickness, 16 * thickness), 0.5 * thickness
                cv2.putText(image, text, origin, cv2.FONT_HERSHEY_SIMPLEX, scale, (0, 0, 0), thickness + 2)
                cv2.putText(image, text, origin, cv2.FONT_HERSHEY_SIMPLEX, scale, (255, 255, 255), thickness)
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

        // ---- the data set writer (the command line part, like the app's batch run) ----

        Add("_DotNetRandom", """"
            class _DotNetRandom:
                """.NET's System.Random(seed): the same numbers as the app, which plans the train / val split and draws
                the augmentation with it. The seeded algorithm is Knuth's subtractive generator, kept unchanged by .NET;
                C#'s int arithmetic wraps at 32 bits, so every step here does too."""

                _MBIG = 2147483647

                def __init__(self, seed):
                    def i32(v):
                        return (v + 2 ** 31) % 2 ** 32 - 2 ** 31
                    subtraction = 2147483647 if seed == -2147483648 else abs(seed)
                    mj = i32(161803398 - subtraction)
                    table = [0] * 56
                    table[55] = mj
                    mk, ii = 1, 0
                    for _ in range(1, 55):
                        ii += 21
                        if ii >= 55:
                            ii -= 55
                        table[ii] = mk
                        mk = i32(mj - mk)
                        if mk < 0:
                            mk = i32(mk + self._MBIG)
                        mj = table[ii]
                    for _ in range(1, 5):
                        for i in range(1, 56):
                            n = i + 30
                            if n >= 55:
                                n -= 55
                            table[i] = i32(table[i] - table[1 + n])
                            if table[i] < 0:
                                table[i] = i32(table[i] + self._MBIG)
                    self._table, self._next, self._nextp = table, 0, 21

                def _sample(self):
                    self._next = 1 if self._next + 1 >= 56 else self._next + 1
                    self._nextp = 1 if self._nextp + 1 >= 56 else self._nextp + 1
                    value = self._table[self._next] - self._table[self._nextp]
                    value = (value + 2 ** 31) % 2 ** 32 - 2 ** 31
                    if value == self._MBIG:
                        value -= 1
                    if value < 0:
                        value += self._MBIG
                    self._table[self._next] = value
                    return value * (1.0 / self._MBIG)

                def next_double(self):
                    return self._sample()

                def next(self, max_value):
                    return int(self._sample() * max_value)
            """");

        Add("_plan_split", """"
            def _plan_split(count, percent, keep_together, seed):
                """Which items go to validation (True), as the app plans it: groups of keep_together consecutive items,
                exactly round(groups * percent / 100) of them shuffled into val, never an empty side."""
                groups = (count + keep_together - 1) // keep_together
                validation = math.floor(groups * min(max(percent, 0), 100) / 100 + 0.5)  # C#: round half away from zero
                if percent > 0 and validation == 0 and groups > 1:
                    validation = 1
                validation = min(validation, max(groups - 1, 0))
                order = list(range(groups))
                random = _DotNetRandom(seed)
                for i in range(groups - 1, 0, -1):  # Fisher-Yates
                    j = random.next(i + 1)
                    order[i], order[j] = order[j], order[i]
                in_validation = set(order[:validation])
                return [i // keep_together in in_validation for i in range(count)]
            """", ["_DotNetRandom"], ["import math"]);

        Add("_copy_seed", """"
            def _copy_seed(seed, index, copy):
                """The seed of augmented copy number `copy` of item `index` (SplitMix64's mixing, 64-bit like the app)."""
                mask = 0xFFFFFFFFFFFFFFFF
                x = ((seed & 0xFFFFFFFF) * 0x9E3779B97F4A7C15 ^ (index & 0xFFFFFFFF) * 0xC2B2AE3D27D4EB4F
                     ^ (copy & 0xFFFFFFFF) * 0x165667B19E3779F9) & mask
                x ^= x >> 33
                x = (x * 0xFF51AFD7ED558CCD) & mask
                x ^= x >> 33
                return x & 0x7FFFFFFF
            """");

        Add("_augment", """"
            def _augment(image, labels_per_class, settings, seed):
                """An augmented copy of the image and of every label map (None stays None), all moved by the same
                transform - the app's Augmentation.Apply step by step, with the same OpenCV functions."""
                random = _DotNetRandom(seed)

                def spread(limit):
                    return 0.0 if limit <= 0 else (random.next_double() * 2 - 1) * limit

                height, width = image.shape[:2]
                flip = settings["flip"] and random.next_double() < 0.5
                angle = spread(settings["rotate"])
                scale = 1 + spread(settings["zoom"]) / 100
                shift_x = spread(settings["shift"]) / 100 * width
                shift_y = spread(settings["shift"]) / 100 * height
                brightness = spread(settings["brightness"])
                contrast = 1 + spread(settings["contrast"]) / 100
                saturation = 1 + spread(settings["saturation"]) / 100
                hue = spread(settings["hue"])
                blur = 0.0 if settings["blur"] <= 0 else random.next_double() * settings["blur"]
                noise = 0.0 if settings["noise"] <= 0 else random.next_double() * settings["noise"]

                # Geometry: one affine transform for the image and every label map; black / label 0 outside.
                matrix = None
                if flip or angle != 0 or scale != 1 or shift_x != 0 or shift_y != 0:
                    matrix = cv2.getRotationMatrix2D(((width - 1) / 2, (height - 1) / 2), angle, scale)
                    matrix[0, 2] += shift_x
                    matrix[1, 2] += shift_y
                    if flip:
                        matrix[0, :] = -matrix[0, :]
                        matrix[0, 2] += width - 1

                def warp(source, interpolation):
                    if matrix is None:
                        return source.copy()
                    return cv2.warpAffine(source, matrix, (width, height), flags=interpolation,
                                          borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0, 0))

                result = warp(image, cv2.INTER_LINEAR)
                moved_labels = []
                for labels in labels_per_class:
                    if labels is None:
                        moved_labels.append(None)
                        continue
                    moved = warp(labels, cv2.INTER_NEAREST)
                    if settings["min_visible"] > 0:
                        # Objects mostly pushed out of the picture lose their label.
                        names, counts = np.unique(labels[labels > 0], return_counts=True)
                        before = dict(zip(names.tolist(), counts.tolist()))
                        names, counts = np.unique(moved[moved > 0], return_counts=True)
                        dropped = [n for n, c in zip(names.tolist(), counts.tolist())
                                   if c < before.get(n, 0) * scale * scale * settings["min_visible"] / 100]
                        if dropped:
                            moved[np.isin(moved, dropped)] = 0
                    moved_labels.append(moved)

                # Colour and quality, in the app's order.
                if contrast != 1 or brightness != 0:
                    result = _convert_scale(result, contrast, brightness + 128 * (1 - contrast))
                if result.ndim == 3 and result.shape[2] >= 3 and (saturation != 1 or hue != 0):
                    bgr = cv2.cvtColor(result, cv2.COLOR_BGRA2BGR) if result.shape[2] == 4 else result
                    h, s, v = cv2.split(cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV))
                    if hue != 0:
                        shifted = h.astype(np.int16) + (round(hue / 2) + 180)  # round(): half to even, like C# Math.Round
                        shifted[shifted >= 180] -= 180
                        shifted[shifted >= 180] -= 180
                        h = shifted.astype(np.uint8)
                    if saturation != 1:
                        s = _convert_scale(s, saturation)
                    bgr = cv2.cvtColor(cv2.merge([h, s, v]), cv2.COLOR_HSV2BGR)
                    result = cv2.merge([*cv2.split(bgr), result[:, :, 3]]) if result.shape[2] == 4 else bgr
                if blur >= 0.3:
                    result = cv2.GaussianBlur(result, (0, 0), blur)
                if noise > 0:
                    values = result.astype(np.float32)
                    gaussian = np.empty_like(values)
                    cv2.setRNGSeed((seed & 0xFFFFFFFF) % 2147483647 + 1)
                    cv2.randn(gaussian, (0.0,) * 4, (noise,) * 4)
                    result = np.clip(np.rint(values + gaussian), 0, 255).astype(np.uint8)
                return result, moved_labels
            """", ["_DotNetRandom", "_convert_scale"]);

        Add("_yolo_number", """"
            def _yolo_number(value):
                """A YOLO coordinate as the app writes it (.NET "0.######"): 15 significant digits, then at most six
                decimals rounded half away from zero, no trailing zeros."""
                value = min(max(value, 0.0), 1.0)
                rounded = Decimal(format(value, ".15g")).quantize(Decimal("0.000001"), rounding=ROUND_HALF_UP)
                return format(rounded, "f").rstrip("0").rstrip(".") or "0"
            """", imports: ["from decimal import Decimal, ROUND_HALF_UP"]);

        Add("_DatasetWriter", """"
            class _DatasetWriter:
                """Writes a training data set like the app's batch run: images/train|val, YOLO .txt files and data.yaml or
                COCO annotations/instances_*.json, augmented copies of training images, merged with earlier runs - with
                the review window's corrections (by file name, see _apply_corrections) and without left-out images."""

                SPLITS = ("train", "val")
                IMAGE_EXTENSIONS = (".png", ".jpg", ".jpeg", ".tiff", ".tif", ".bmp")

                def __init__(self, folder, coco, polygons, classes, extension, copies, augment, seed, classification=False,
                             background=None, corrections=None, source=None):
                    self._refuse_source_inside(Path(folder), source, classification)
                    self.folder, self.coco, self.polygons, self.classes = Path(folder), coco, polygons, classes
                    self.extension, self.copies, self.augment, self.seed = extension, copies, augment, seed
                    self.classification, self.background = classification, background
                    self.corrections = {k.lower(): v for k, v in (corrections or {}).items()}  # file names: case ignored
                    self.entries = []
                    self.existing = {}
                    if classification:
                        for split in self.SPLITS:
                            (self.folder / split).mkdir(parents=True, exist_ok=True)
                        return
                    for split in self.SPLITS:
                        (self.folder / "images" / split).mkdir(parents=True, exist_ok=True)
                        if not coco:
                            (self.folder / "labels" / split).mkdir(parents=True, exist_ok=True)
                    if coco:
                        (self.folder / "annotations").mkdir(parents=True, exist_ok=True)
                        for split in self.SPLITS:
                            path = self._coco_path(split)
                            self.existing[split] = json.loads(path.read_text(encoding="utf-8")) if path.exists() else None

                def _refuse_source_inside(self, folder, source, classification):
                    """Source images inside the data set's image folders would be replaced or deleted by the run."""
                    if source is None:
                        return
                    images = Path(source).resolve()
                    images = images if images.is_dir() else images.parent
                    split_folder = images.parent if classification else images
                    root = folder.resolve() if classification else folder.resolve() / "images"
                    if any(os.path.normcase(split_folder) == os.path.normcase(root / split) for split in self.SPLITS):
                        raise SystemExit(f"The source images are inside the data set ('{images}'), where the run replaces and "
                                         "deletes files of the same names. Use another folder for --dataset.")

                def _coco_path(self, split):
                    return self.folder / "annotations" / f"instances_{split}.json"

                def write(self, index, stem, image, labels_per_class, split):
                    """One item: its image and annotations, and for a training item its augmented copies. The corrections
                    change the label maps first, so the copies and both formats see the corrected objects."""
                    correction = self.corrections.get(stem.lower())
                    excluded = correction is not None and correction["excluded"]
                    if self.classification:
                        self._write_classified(index, stem, image, labels_per_class, split, correction, excluded)
                        return
                    # Left out: also what an earlier run wrote of it goes (no image path to keep).
                    self._remove_earlier(stem, None if excluded else self.folder / "images" / split / (stem + self.extension))
                    if excluded:
                        return
                    maps, classes = _apply_corrections(labels_per_class, correction, image.shape[:2])
                    self._write_image(index, 0, split, stem, image, maps, classes)
                    if split == "train" and self.augment is not None:
                        for copy in range(1, self.copies + 1):
                            copy_image, copy_labels = _augment(image, maps, self.augment, _copy_seed(self.seed, index, copy))
                            self._write_image(index, copy, split, f"{stem}_aug{copy}", copy_image, copy_labels, classes)

                def _write_classified(self, index, stem, image, labels_per_class, split, correction, excluded):
                    """Classification: the image and its copies into the folder of its class (the copies keep it)."""
                    maps, classes = _apply_corrections(labels_per_class, correction, image.shape[:2])
                    image_class = None if excluded else _image_class(_dataset_objects(maps, False, classes), self.classes,
                                                                     self.background)
                    path = None if image_class is None else self.folder / split / image_class / (stem + self.extension)
                    copy_name = re.compile(re.escape(stem) + r"_aug\d+$", re.IGNORECASE)
                    for old_split in self.SPLITS:
                        split_folder = self.folder / old_split
                        class_folders = [f for f in split_folder.iterdir() if f.is_dir()] if split_folder.is_dir() else []
                        for class_folder in class_folders:
                            for extension in self.IMAGE_EXTENSIONS:
                                old = class_folder / (stem + extension)
                                if old != path and old.exists():
                                    old.unlink()
                            for file in class_folder.glob(stem + "_aug*"):
                                if copy_name.match(file.stem):
                                    file.unlink()
                    if path is None:
                        return
                    path.parent.mkdir(parents=True, exist_ok=True)
                    _write_image(path, image)
                    if split == "train" and self.augment is not None:
                        for copy in range(1, self.copies + 1):
                            copy_image, _ = _augment(image, maps, self.augment, _copy_seed(self.seed, index, copy))
                            _write_image(path.parent / f"{stem}_aug{copy}{self.extension}", copy_image)

                def _write_image(self, index, copy, split, stem, image, labels_per_class, classes):
                    objects = _dataset_objects(labels_per_class, self.polygons, classes)
                    path = self.folder / "images" / split / (stem + self.extension)
                    _write_image(path, image)
                    height, width = image.shape[:2]
                    if not self.coco:
                        lines = []
                        for class_index, (x, y, w, h), _, outlines in objects:
                            if self.polygons:
                                numbers = [n for px, py in outlines[0].reshape(-1, 2).tolist()
                                           for n in (_yolo_number(px / width), _yolo_number(py / height))]
                            else:
                                numbers = [_yolo_number((x + w / 2) / width), _yolo_number((y + h / 2) / height),
                                           _yolo_number(w / width), _yolo_number(h / height)]
                            lines.append(" ".join([str(class_index), *numbers]) + "\n")
                        label_path = self.folder / "labels" / split / (stem + ".txt")
                        label_path.write_text("".join(lines), encoding="utf-8", newline="")
                        objects = []
                    self.entries.append((index, copy, split, path.name, width, height, objects))

                def _remove_earlier(self, stem, image_path):
                    """What an earlier run left of this item: the other split, another format, old augmented copies."""
                    copy_name = re.compile(re.escape(stem) + r"_aug\d+$", re.IGNORECASE)
                    for split in self.SPLITS:
                        for extension in self.IMAGE_EXTENSIONS:
                            path = self.folder / "images" / split / (stem + extension)
                            if path != image_path and path.exists():
                                path.unlink()
                        labels = self.folder / "labels" / split
                        if (labels / (stem + ".txt")).exists():
                            (labels / (stem + ".txt")).unlink()
                        for folder in (self.folder / "images" / split, labels):
                            if folder.is_dir():
                                for file in folder.glob(stem + "_aug*"):
                                    if copy_name.match(file.stem):
                                        file.unlink()

                def finish(self):
                    """After the run: data.yaml (YOLO) or the merged COCO files (classification: nothing - the folders say it)."""
                    if self.classification:
                        return
                    if not self.coco:
                        names = "".join(f"  {i}: '{name.replace(chr(39), chr(39) * 2)}'\n" for i, name in enumerate(self.classes))
                        (self.folder / "data.yaml").write_text(
                            "# Created by VisionNodes. Train with e.g.: yolo detect train data=data.yaml model=yolo11n.pt\n"
                            "train: images/train\nval: images/val\nnames:\n" + names, encoding="utf-8", newline="")
                        return
                    replaced = {Path(e[3]).stem.lower() for e in self.entries if e[1] == 0}
                    for split in self.SPLITS:
                        entries = sorted((e for e in self.entries if e[2] == split), key=lambda e: (e[0], e[1]))
                        existing = self.existing[split]
                        if not entries and existing is None:
                            continue
                        self._coco_path(split).write_text(
                            json.dumps(self._coco(existing, entries, replaced), indent=2), encoding="utf-8")

                def _coco(self, existing, entries, replaced):
                    def is_replaced(stem):
                        match = re.match(r"^(?P<stem>.+)_aug\d+$", stem)
                        return stem.lower() in replaced or (match is not None and match["stem"].lower() in replaced)

                    images, annotations, kept = [], [], set()
                    next_image, next_annotation = 1, 1
                    for image in (existing or {}).get("images", []):
                        next_image = max(next_image, image.get("id", 0) + 1)
                        if not is_replaced(Path(image.get("file_name", "")).stem):
                            images.append(image)
                            kept.add(image.get("id"))
                    for annotation in (existing or {}).get("annotations", []):
                        next_annotation = max(next_annotation, annotation.get("id", 0) + 1)
                        if annotation.get("image_id") in kept:
                            annotations.append(annotation)
                    for _, _, _, file_name, width, height, objects in entries:
                        image_id, next_image = next_image, next_image + 1
                        images.append({"id": image_id, "file_name": file_name, "width": width, "height": height})
                        for class_index, (x, y, w, h), area, outlines in objects:
                            annotation = {"id": next_annotation, "image_id": image_id, "category_id": class_index + 1,
                                          "bbox": [x, y, w, h], "area": area, "iscrowd": 0}
                            if self.polygons:
                                annotation["segmentation"] = [o.reshape(-1).tolist() for o in outlines]
                            annotations.append(annotation)
                            next_annotation += 1
                    return {"info": {"description": "Created by VisionNodes"}, "images": images, "annotations": annotations,
                            "categories": [{"id": i + 1, "name": n, "supercategory": "none"} for i, n in enumerate(self.classes)]}
            """", ["_dataset_objects", "_dataset_preview", "_augment", "_copy_seed", "_yolo_number", "_write_image",
                "_apply_corrections"],
            ["import json", "import os", "import re", "from pathlib import Path"]);

        // ---- files (the command line part) ----

        Add("_read_image", """"
            def _read_image(path, deep="stretch"):
                """Reads an image as the app does: gray stays gray, colour becomes BGR (transparency dropped), and a
                16-bit image becomes 8-bit: "stretch" (0.5 % .. 99.5 % of its values), "full" (darkest .. brightest)
                or "divide" (by 256, OpenCV's own way)."""
                data = np.fromfile(str(path), dtype=np.uint8)  # np.fromfile + imdecode: also non-ASCII paths on Windows
                image = cv2.imdecode(data, cv2.IMREAD_ANYCOLOR | cv2.IMREAD_ANYDEPTH) if data.size else None
                if image is None:
                    raise ValueError(f"'{Path(path).name}' is not a supported image.")
                if image.dtype == np.uint8:
                    return image
                if image.dtype == np.uint16 and deep != "divide":
                    values = image.ravel()
                    low, high = int(values.min()), int(values.max())
                    if deep == "stretch":
                        # The k-th smallest value, k = floor(p * (n - 1)): the same steps as the app (no interpolation).
                        seen = np.cumsum(np.bincount(values, minlength=65536))
                        pick = lambda share: int(np.searchsorted(seen, math.floor(share * (values.size - 1)) + 1))
                        if pick(0.995) > pick(0.005):
                            low, high = pick(0.005), pick(0.995)
                    if high > low:
                        alpha = 255.0 / (high - low)
                        return cv2.addWeighted(image, alpha, image, 0, -low * alpha, dtype=cv2.CV_8U)
                return cv2.imdecode(data, cv2.IMREAD_ANYCOLOR)  # OpenCV's own conversion
            """", imports: ["import math", "from pathlib import Path"]);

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

        Add("_VideoResult", """"
            class _VideoResult:
                """The results as ONE video, in order - as the app's batch run writes a video result. The size comes
                from the first frame; frames are made 8-bit BGR, scaled to that size, and padded with a black row /
                column to an even size (the encoders cut an odd one off)."""

                def __init__(self, path, fourcc, fps):
                    self.path, self.fourcc, self.fps = Path(path), fourcc, fps
                    self.writer, self.size = None, None

                def write(self, image):
                    if image.dtype != np.uint8:
                        image = np.clip(np.rint(image), 0, 255).astype(np.uint8)
                    if image.ndim == 2:
                        image = cv2.cvtColor(image, cv2.COLOR_GRAY2BGR)
                    elif image.shape[2] == 4:
                        image = cv2.cvtColor(image, cv2.COLOR_BGRA2BGR)
                    if self.writer is None:
                        self.size = (image.shape[1], image.shape[0])
                        even = (self.size[0] + self.size[0] % 2, self.size[1] + self.size[1] % 2)
                        self.path.parent.mkdir(parents=True, exist_ok=True)
                        self.writer = cv2.VideoWriter(str(self.path), cv2.VideoWriter_fourcc(*self.fourcc), self.fps, even)
                        if not self.writer.isOpened():
                            raise ValueError(f"The video '{self.path.name}' cannot be written.")
                    if (image.shape[1], image.shape[0]) != self.size:
                        image = cv2.resize(image, self.size, interpolation=cv2.INTER_AREA)
                    if self.size[0] % 2 or self.size[1] % 2:
                        image = cv2.copyMakeBorder(image, 0, self.size[1] % 2, 0, self.size[0] % 2, cv2.BORDER_CONSTANT, value=0)
                    self.writer.write(image)

                def close(self):
                    if self.writer is not None:
                        self.writer.release()
            """", imports: ["from pathlib import Path"]);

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
