# What each soundtrack limit takes

Measured on 2 January 2027 on an Apple Silicon Mac, with the FFmpeg and the Zimtohrli tool that ship
in the Mac worker. It is the evidence behind the named limits and the bitrate hints in **Soundtrack
quality** and **Audio quality**.

## Method

36 soundtracks were picked at random from a private library: 26 from films and episodes (AAC, AC-3 and
E-AC-3; stereo, 5.1 and 7.1) and 10 lossless FLAC music files. From each, three 15-second pieces were
cut at 12%, 50% and 85% of its length and mixed to 48 kHz stereo. Every piece was encoded with
FFmpeg's `aac`, `libopus` and `libmp3lame`, decoded again, and compared with the same cut by
Zimtohrli. A soundtrack's result is the worst of its channels and pieces, as in the real check.

No titles, paths or media are kept in this repository.

## Results

Distance, where 0 is identical and lower is closer. "4 in 5" is the distance that 29 of the 36
stayed within.

| Codec | kbps | Middle | 4 in 5 | Worst |
| --- | --- | --- | --- | --- |
| AAC | 64 | 0.00544 | 0.00641 | 0.00771 |
| AAC | 96 | 0.00252 | 0.00280 | 0.00345 |
| AAC | 128 | 0.00178 | 0.00194 | 0.00240 |
| AAC | 160 | 0.00140 | 0.00153 | 0.00191 |
| AAC | 192 | 0.00122 | 0.00132 | 0.00164 |
| AAC | 256 | 0.00108 | 0.00121 | 0.00141 |
| AAC | 320 | 0.00103 | 0.00114 | 0.00140 |
| Opus | 64 | 0.00131 | 0.00165 | 0.00226 |
| Opus | 96 | 0.00061 | 0.00068 | 0.00078 |
| Opus | 128 | 0.00033 | 0.00036 | 0.00043 |
| Opus | 160 | 0.00022 | 0.00025 | 0.00029 |
| Opus | 192 | 0.00015 | 0.00017 | 0.00019 |
| MP3 | 128 | 0.00063 | 0.00106 | 0.00146 |
| MP3 | 192 | 0.00029 | 0.00046 | 0.00063 |
| MP3 | 256 | 0.00020 | 0.00031 | 0.00035 |
| MP3 | 320 | 0.00017 | 0.00023 | 0.00024 |

## What follows from it

- The limits offered before were 0, 0.0001, 0.001, 0.01 and 0.1. The first two refused every
  conversion here. 0.001 refused most AAC files even at 320 kbps. The last two passed everything.
- The useful range is 0.0005 to 0.005, where four of the five named stops sit. **Faults only**, at
  0.01, passes every conversion here and only catches a file that went wrong.
- 0.002 is suggested because AAC, the default codec, meets it at 128 kbps in 31 of 36 soundtracks. It
  is about six times stricter than 0.012. In a
  [public set of listening tests](https://github.com/google/zimtohrli/blob/main/CORRELATION.md)
  (`perceptual_audio`) that distance best separated the differences people heard from those they did
  not, and was right 74% of the time.

## Limits of this evidence

It is one library, one AAC encoder and 45 seconds per soundtrack. The real check listens to up to 90
seconds, so its worst result can be a little higher. It says which bitrate usually meets a number, not
how good a soundtrack sounds. Nothing below 64 kbps was measured for AAC and Opus, or below
128 kbps for MP3.
