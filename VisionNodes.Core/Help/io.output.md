# Output

The result of the pipeline. Whatever is connected here is shown in the preview when no node is selected, and saved for every image by a batch run.

## Batch settings
- **Batch: folder**: where the results go. Created if missing; files with the same name are overwritten. With a **Dataset** node it may stay empty: the run then writes only the data set.
- **Batch: file name**: `{name}` = source file name without extension, `{ext}` = its extension, `{index}` = position in the folder (01, 02... padded so that the files sort correctly). Example: `{name}_mask`.
- **Batch: format**: PNG is lossless - use it for masks. JPEG files are small but the pixel values change. The **video** formats write ONE video of all results instead, in the order of the images / frames (see below).
- **Batch: frame rate**: frames per second of a video result. 0 = automatic: a Video source's own rate divided by its "Every n-th frame", so the film plays at the real speed; 10 for an image folder.
- **Batch: measurements CSV**: writes measurements.csv with one row per image and one column per Number output of the graph (object counts, Otsu thresholds...).

## A video as the result
Pick **Mp4Video**, **AviVideo** or **MkvVideo** in **Batch: format**: a batch run over a video then gives a film with the result drawn in (e.g. Label overlay -> Output), a run over an image folder a time-lapse.
- **Mp4Video** (MPEG-4): small files, plays almost everywhere. Lossy.
- **AviVideo** (Motion JPEG): nearly lossless, larger files.
- **MkvVideo** (FFV1): lossless - the exact pixel values, for masks you want to measure later. Plays in VLC / ffmpeg; system players often cannot.
- The file is named by **Batch: file name** with `{name}` = the source video's name (or the folder's): `clip.mp4`. A video that would overwrite its own source is refused.
- The frames are written in order although they are computed in parallel. Gray images and masks become colour frames. Every frame has the size of the first one; an odd width or height gets one black row / column (video encoders work on even sizes).
- A frame that fails is left out - the error is in the run's list and in measurements.csv.

## Tips
- The settings are checked before anything runs: two files that would get the same name, or a result that would overwrite its own source, are reported first.
- measurements.csv uses commas and dots (the international CSV format). In a Polish Excel open it with Data > From Text/CSV instead of a double-click.
- A label map cannot be connected directly: use **Colorize labels** first.
- **Save image...** on the node exports the current result once.
