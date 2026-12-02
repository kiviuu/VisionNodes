# Output

The result of the pipeline. Whatever is connected here is shown in the preview when no node is selected, and saved for every image by a batch run.

## Batch settings
- **Batch: folder**: where the results go. Created if missing; files with the same name are overwritten. With a **Dataset** node it may stay empty: the run then writes only the data set.
- **Batch: file name**: `{name}` = source file name without extension, `{ext}` = its extension, `{index}` = position in the folder (01, 02... padded so that the files sort correctly). Example: `{name}_mask`.
- **Batch: format**: PNG is lossless - use it for masks. JPEG files are small but the pixel values change.
- **Batch: measurements CSV**: writes measurements.csv with one row per image and one column per Number output of the graph (object counts, Otsu thresholds...).

## Tips
- The settings are checked before anything runs: two files that would get the same name, or a result that would overwrite its own source, are reported first.
- measurements.csv uses commas and dots (the international CSV format). In a Polish Excel open it with Data > From Text/CSV instead of a double-click.
- A label map cannot be connected directly: use **Colorize labels** first.
- **Save image...** on the node exports the current result once.
