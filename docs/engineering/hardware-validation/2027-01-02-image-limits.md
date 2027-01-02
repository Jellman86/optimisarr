# What each photo limit takes

Measured on 2 January 2027 on an Apple Silicon Mac, with the FFmpeg and the SSIMULACRA2 tool that ship
in the Mac worker. It is the evidence behind the named limits and the quality hints in **Image
quality**, and behind what the page says about the older SSIM check.

## Method

23 PNG pictures: 10 phone photos and 9 camera photos picked at random from the CLIC 2020 validation
sets, and 4 screenshots of Optimisarr. Each was converted with the same FFmpeg arguments a job uses,
at the same size, and compared with its original twice: by SSIMULACRA2, and by the SSIM check exactly
as verification runs it. Each picture was also shrunk to half its width and height at JPEG 80 and put
through the SSIM check, which scales it back up first.

One more phone photo was picked and left out, because the tool of that day refused its colour profile.
It also refused JPEG files that start with a comment, which FFmpeg writes when a picture has no colour
profile, so those were given the usual JPEG header before scoring. Their picture was not changed.

## Results

For both scores 100 and 1 mean identical, and higher is closer. "4 in 5" is the value that 19 of the
23 pictures reached. Size is the middle one, as a share of the PNG.

| Format | Quality | Score, middle | Score, 4 in 5 | Score, worst | SSIM, middle | SSIM, 4 in 5 | SSIM 0.95 passed | Size |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| JPEG | 40 | 50.9 | 40.4 | 35.7 | 0.884 | 0.819 | 3 of 23 | 3.7% |
| JPEG | 55 | 56.4 | 48.2 | 43.7 | 0.903 | 0.843 | 4 of 23 | 4.1% |
| JPEG | 70 | 62.8 | 57.1 | 50.5 | 0.918 | 0.866 | 4 of 23 | 4.9% |
| JPEG | 80 | 68.1 | 63.8 | 57.0 | 0.934 | 0.895 | 4 of 23 | 5.9% |
| JPEG | 85 | 72.7 | 69.5 | 62.9 | 0.943 | 0.920 | 7 of 23 | 7.1% |
| JPEG | 90 | 75.7 | 73.0 | 66.3 | 0.948 | 0.933 | 10 of 23 | 8.1% |
| JPEG | 95 and 98 | 81.5 | 78.5 | 74.3 | 0.964 | 0.955 | 20 of 23 | 12.0% |
| JPEG | 100 | 84.1 | 81.6 | 79.4 | 0.976 | 0.965 | 22 of 23 | 17.1% |
| WebP | 40 | 55.7 | 46.1 | 42.7 | 0.918 | 0.871 | 4 of 23 | 3.2% |
| WebP | 55 | 61.6 | 54.5 | 50.7 | 0.926 | 0.893 | 4 of 23 | 3.9% |
| WebP | 70 | 67.0 | 61.7 | 57.8 | 0.933 | 0.914 | 4 of 23 | 4.7% |
| WebP | 80 | 72.8 | 69.4 | 66.4 | 0.944 | 0.937 | 9 of 23 | 6.8% |
| WebP | 85 | 77.7 | 74.2 | 71.4 | 0.954 | 0.944 | 15 of 23 | 9.0% |
| WebP | 90 | 81.9 | 79.0 | 78.4 | 0.967 | 0.955 | 22 of 23 | 12.2% |
| WebP | 95 | 86.5 | 84.8 | 82.4 | 0.979 | 0.969 | 22 of 23 | 19.8% |
| WebP | 98 | 88.4 | 86.9 | 83.0 | 0.982 | 0.975 | 22 of 23 | 25.0% |
| WebP | 100 | 88.8 | 87.3 | 83.2 | 0.984 | 0.977 | 22 of 23 | 26.7% |

FFmpeg's JPEG encoder has fewer steps than 100, so 95 and 98 write the same file.

Shrunk to half at JPEG 80, none of the 23 passed SSIM 0.95. They reached 0.68 to 0.94.

## What follows from it

- The named limits are points on the scale that
  [SSIMULACRA2's authors publish](https://github.com/cloudinary/ssimulacra2#usage): 50 is medium
  quality with slightly annoying flaws, 70 is barely noticeable side by side, 80 is not noticeable
  side by side, and 85 is not noticeable when the two are swapped in place. Their highest point, 90,
  is not offered: no JPEG here reached it, and only 5 of 23 WebP files did at quality 100.
- 80 is suggested. WebP gets close to it at quality 90, and reached it in 4 of 5 pictures at 95. JPEG
  did at 100.
- The default quality, 80, is not invisible. It scores about 68 for JPEG and 73 for WebP, where flaws
  are barely noticeable side by side.
- SSIM 0.95, on by default, refuses 19 of 23 pictures at JPEG 80 and nearly everything that is shrunk.
  It compares pixels, so noise and fine texture count against a picture that looks fine. The page says
  so and names the quality that usually passes. The default itself is unchanged.

## Limits of this evidence

It is 23 pictures, two encoders and no human viewers. It says which quality number usually meets a
limit, not how good a photo looks. Originals that are already JPEG or HEIC were not measured: their
own flaws count as part of the original, so they can score a little differently.
