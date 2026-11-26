# Compressed decoder test fixtures

`naudio-vorbis-generated-stereo.ogg` and `naudio-vorbis-generated-mono.ogg` are copied from the generated tone corpus in [naudio/Vorbis](https://github.com/naudio/Vorbis/tree/master/NAudio.Vorbis.Tests/TestFiles). The upstream fixture-generation script synthesizes sine waves, then encodes them with `oggenc`; they are not excerpts from recordings and contain no third-party recording material. The upstream project is MIT-licensed. SoundForge uses these files only as deterministic decoder test inputs.

MP3, FLAC and M4A test inputs are generated at test runtime from a synthetic PCM sine wave using the Windows Media Foundation encoders through NAudio. No compressed fixture is required for those formats.
