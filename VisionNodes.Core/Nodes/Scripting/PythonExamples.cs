using VisionNodes.Core.Scripting;

namespace VisionNodes.Core.Nodes.Scripting;

/// <summary>A ready-made Python node: its ports and its code. Part of the app, so its code is approved.</summary>
public sealed record PythonExample(string Name, string Description, string Signature, string Code);

/// <summary>
/// The built-in examples of the Python node (the code editor's Examples menu): common scikit-image steps, each a
/// working starting point that shows another kind of signature - and variables to tune in the panel.
/// </summary>
/// <remarks>
/// Written for scikit-image 0.2x and NumPy 2 without deprecated calls - a deprecation warning would show on the node
/// as "Printed". Tested in Python (PythonExamplesTests): each runs and prints nothing.
/// </remarks>
public static class PythonExamples
{
    public static IReadOnlyList<PythonExample> All { get; } =
    [
        new("Threshold (Otsu) and clean-up",
            "Blur, Otsu's threshold, remove small objects; counts the objects.",
            "image: Gray -> mask: Mask, count: Number",
            """
            import numpy as np
            from skimage import filters, measure

            sigma: float = 1.0          # 0..10 blur before the threshold
            min_size: int = 64          # 0..10000 objects smaller than this (pixels) are removed
            dark_objects: bool = False  # the objects are darker than the background

            def process(image):
                smooth = filters.gaussian(image, sigma=sigma) if sigma > 0 else image / 255.0
                level = filters.threshold_otsu(smooth)
                mask = smooth < level if dark_objects else smooth > level
                # Remove small objects: label them, measure every label's size, keep the large ones.
                labels = measure.label(mask)
                sizes = np.bincount(labels.ravel())
                keep = sizes >= min_size
                keep[0] = False  # 0 is the background
                return keep[labels], float(np.count_nonzero(keep))
            """),

        new("Superpixels (SLIC)",
            "Splits the image into regions of similar colour; returns them as labels and drawn on the image.",
            "image: Image -> regions: Labels, boundaries: Image",
            """
            from skimage import segmentation

            segments: int = 200         # 10..2000 roughly how many regions
            compactness: float = 10.0   # 0.1..100 higher: rounder regions, lower: they follow the colours more

            def process(image):
                colour = image.ndim == 3
                regions = segmentation.slic(image[..., :3] if colour else image, n_segments=segments,
                                            compactness=compactness, start_label=1,
                                            channel_axis=-1 if colour else None)
                return regions, segmentation.mark_boundaries(image[..., :3] if colour else image, regions)
            """),

        new("Split touching objects (watershed)",
            "Separates objects of a mask that touch each other: one marker per object centre, then a watershed.",
            "mask: Mask -> objects: Labels, count: Number",
            """
            import numpy as np
            from scipy import ndimage as ndi
            from skimage import feature, segmentation

            min_distance: int = 7       # 1..100 smallest distance between two object centres (pixels)

            def process(mask):
                distance = ndi.distance_transform_edt(mask)
                # One marker at every local maximum of the distance: the centres of the objects.
                peaks = feature.peak_local_max(distance, min_distance=min_distance, labels=ndi.label(mask)[0],
                                               exclude_border=False)
                markers = np.zeros(mask.shape, dtype=np.int32)
                markers[tuple(peaks.T)] = np.arange(1, len(peaks) + 1)
                objects = segmentation.watershed(-distance, markers, mask=mask)
                return objects, float(len(peaks))
            """),

        new("Skeleton",
            "Thins the objects of a mask to lines one pixel wide; the length is the number of skeleton pixels.",
            "mask: Mask -> skeleton: Mask, length: Number",
            """
            from skimage import morphology

            method: str = "zhang"       # zhang | lee

            def process(mask):
                skeleton = morphology.skeletonize(mask, method=method)
                return skeleton, float(skeleton.sum())
            """),

        new("Local contrast (CLAHE)",
            "Adaptive histogram equalisation: stronger contrast in dark and bright parts, without blowing out the rest.",
            "image: Image -> result: Image",
            """
            from skimage import exposure

            clip_limit: float = 0.01    # 0.001..0.1 higher: stronger contrast
            tiles: int = 8              # 1..32 tiles per side - the size of the "local" part

            def process(image):
                rows, cols = image.shape[:2]
                size = (max(rows // tiles, 1), max(cols // tiles, 1))
                if image.ndim == 3:
                    image = image[..., :3]  # the colour, without transparency
                return exposure.equalize_adapthist(image, kernel_size=size, clip_limit=clip_limit)
            """),

        new("Measure objects",
            "Labels the objects of a mask and measures them: how many, their mean area and mean roundness.",
            "mask: Mask -> objects: Labels, count: Number, mean_area: Number, roundness: Number",
            """
            import math
            import numpy as np
            from skimage import measure

            def process(mask):
                objects = measure.label(mask)
                regions = measure.regionprops(objects)
                if not regions:
                    return objects, 0.0, 0.0, 0.0
                areas = [r.area for r in regions]
                # Roundness 4 pi A / P^2: 1 for a circle, less for anything else.
                roundness = [4 * math.pi * r.area / r.perimeter ** 2 for r in regions if r.perimeter > 0]
                return objects, float(len(regions)), float(np.mean(areas)), float(np.mean(roundness)) if roundness else 0.0
            """)
    ];

    private static readonly HashSet<string> Hashes = All.Select(e => PythonCodeTrust.Hash(e.Code)).ToHashSet();

    /// <summary>This text is one of the examples' code, unchanged: part of the app, approved.</summary>
    public static bool IsExample(string code) => Hashes.Contains(PythonCodeTrust.Hash(code));
}
