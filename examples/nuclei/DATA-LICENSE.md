# Data license

The images in `images/` and the masks in `ground-truth/` come from the image set **BBBC039** (nuclei of U2OS cells,
Hoechst stain, fluorescence microscopy) of the Broad Bioimage Benchmark Collection:
https://bbbc.broadinstitute.org/BBBC039

They are released under **CC0 1.0** (public domain dedication): https://creativecommons.org/publicdomain/zero/1.0/
This applies to the data only. The VisionNodes project file and the text files in this folder are part of
VisionNodes and fall under its license ([LICENSE.md](../../LICENSE.md)).

As the collection asks, the source is cited:

> We used image set BBBC039v1 Caicedo et al. 2018, available from the Broad Bioimage Benchmark Collection
> [Ljosa et al., Nature Methods, 2012].

## What was changed

* Only 20 images are included: the first 20 (alphabetically) of the 50 images in the set's `test.txt` list.
* The images were converted from 16-bit TIFF to 16-bit PNG. The conversion is lossless: the pixel values are the
  same; PNG only takes less space.
* The files were renamed. The masks are unchanged apart from their names.

## Ground truth format

Each mask is an RGBA PNG. The red channel holds 0 for the background and 1, 2 or 3 for a nucleus: touching nuclei
always get different values, so one nucleus = one connected region of one value (a "colouring", not a label map).

## Original file names

| File | Original file (images: `.tif`, masks: `.png`) |
| --- | --- |
| u2os_01 | IXMtest_A09_s1_w1CE70AD49-290D-4312-82E6-CDC717F32637 |
| u2os_02 | IXMtest_A12_s7_w1EAEEA614-51ED-43B3-A4FF-088730911E4C |
| u2os_03 | IXMtest_A16_s2_w15AF20A10-82AE-48FA-AC50-7AE8AC3AA544 |
| u2os_04 | IXMtest_A22_s8_w1E2AFE190-831D-4D9C-961E-3AA2ECB3599D |
| u2os_05 | IXMtest_B02_s9_w124B5080D-EBE1-47D2-B147-C0F342039EDF |
| u2os_06 | IXMtest_B04_s2_w17C6C7F8D-98F7-422B-92CD-EA61EE813325 |
| u2os_07 | IXMtest_B05_s5_w10296BEF4-0F48-4EC8-BC24-6C604871398B |
| u2os_08 | IXMtest_C07_s5_w12C9F2926-A017-4962-8660-72C9C20C86E4 |
| u2os_09 | IXMtest_C14_s8_w1612E3D43-FA7E-4FFB-BE53-F34A3A0CAFCD |
| u2os_10 | IXMtest_C23_s2_w10533E965-3DC3-4556-9C26-EA8DD4F8DE61 |
| u2os_11 | IXMtest_D01_s1_w181AE787C-B5EE-4150-A90E-2FE43165C32E |
| u2os_12 | IXMtest_D06_s8_w1BE84C8EF-4CD0-4B56-8267-4E662F57AC25 |
| u2os_13 | IXMtest_D08_s7_w1F476A544-A07C-4E9B-A6CB-BAEF4CD6F64E |
| u2os_14 | IXMtest_D10_s2_w1BB72A093-72AB-476C-9513-2FF43BFB2134 |
| u2os_15 | IXMtest_D20_s3_w19D371AF3-0189-48A3-AF3B-D108DE6A017F |
| u2os_16 | IXMtest_E07_s1_w1641C6847-142B-463F-8B08-5B3296615572 |
| u2os_17 | IXMtest_F03_s5_w1FE22EC7D-720A-4848-888A-6AFE1E1C85B0 |
| u2os_18 | IXMtest_F04_s5_w1D94DA1A2-873C-44B3-80EB-36DC2A97E9A3 |
| u2os_19 | IXMtest_F08_s7_w117D78658-1BA7-495D-9EAA-E4FA155861AC |
| u2os_20 | IXMtest_F12_s8_w1DBD80811-5297-4415-ACD1-EC9286BE76A4 |
