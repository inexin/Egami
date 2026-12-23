# egami-video command reference

Every egami-video command with its arguments and options, as `egami-video <command> --help` prints them. The options of all
commands (`-v`, `-vv`, `-q`, `--limit`, `--progress`, `--progress-format`) are listed once, at the top. [The egami-video
command](index.md) explains the conventions they share; `run` takes [egami's steps](../cli/steps.md).

```text
Description:
  Inspect, remux, cut, join and convert video and audio files, and export and make frames, with Egami.Video, a fully managed video library.

Usage:
  egami-video [command] [options]

Options:
  -v, --verbose                         Write information to standard error.
  -vv, --debug                          Write debugging detail to standard error.
  -q, --quiet                           Write only errors to standard error: no warnings and no progress line.
  --limit <name=value,...>              Safety limits for decoded frames, such as pixels=100M,memory=2GB (names: pixels, width, height, frames, memory, metadata). EGAMI_LIMITS sets them too.
  --progress <file|->                   Write progress to a file, or - for standard output: key=value lines as ffmpeg -progress writes them, or JSON with --progress-format json.
  --progress-format <keys|json>         How --progress writes: keys (the default, ffmpeg's key=value blocks) or json (one object per line).
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  -?, -h, --help                        Show help and usage information
  --version                             Show version information

Commands:
  info <inputs>                 Show what media files hold: container, duration, tracks and codecs, tags, chapters and attachments; with options, packets and frames. Like ffprobe.
  remux <inputs>                Copy tracks into another container without decoding: change AVI to Matroska, pick tracks, keep tags, chapters and attachments.
  trim <inputs>                 Cut a part out of files: every track from --from up to --to, with timestamps starting at 0; subtitle cues shown across the cut are clipped to it. Without --smart or --reencode nothing is decoded and the cut starts at the video keyframe at or before --from, like ffmpeg -ss -to -c copy.
  concat <inputs>               Join clips with the same tracks and codecs into one file without decoding, one after another in the order given (globs sorted by name).
  segment <inputs>              Split files into parts without decoding, at video keyframes: -o names the parts with {part} (from 1), such as out-{part:000}.mkv; a folder takes {name}-{part:000}.{ext}. --hls and --dash write streaming segments and playlists into a folder.
  hls <inputs>                  Encode a video to a bitrate ladder in one pass and write it as HLS into the folder -o names: master.m3u8 with a folder each variant (720p/), audio rendition (audio-en/) and the subtitles. Each audio track is encoded once in AAC and shared; text subtitle tracks become WebVTT. The --live, --event, --encrypt, --byte-range, --iframes, --program-date-time and --master options work as with segment --hls.
  timestamps <inputs>           Change packet timestamps without decoding: shift tracks, re-time video to a constant frame rate, repair broken timestamps or start at 0. With --track, --shift, --rate and --fix change only those tracks; every track is written.
  extract <inputs>              Copy a track into its own file without decoding (VP8, VP9 and AV1 to IVF, PCM to WAV, FLAC to FLAC, Opus and Vorbis to Ogg, the rest to Matroska), or write attachments and cover art as files.
  embed <inputs>                Add tracks from other files, attachments and cover art to a file without decoding, and set track languages, names and defaults. Track numbers count the output's tracks from 1.
  metadata <inputs>             Write tags, chapters, track names and languages and attachment names as JSON, or copy a file with them changed from such a JSON or with --set, --remove and --chapter.
  subs                          Convert SRT, WebVTT and ASS files, shift and sync their timing, copy subtitle tracks out of and into media files, and burn them into the picture.
  frames <inputs>               Write video frames as images: every frame, one every few seconds, at given times, keyframes or a few evenly spaced.
  encode <inputs>               Make a clip from images, an image sequence or a Y4M stream, with Motion JPEG, VP8 or uncompressed video, and audio from another file.
  run <inputs-and-steps>        Run egami's steps over every frame of a video, separated by +, and encode it again: 'egami-video run in.mkv crop 0 60 1920 960 + resize 1280x + save out.mkv'. 'egami-video run --list' lists the steps; audio and subtitles are copied, and frames keep their times.
  thumbnail <inputs>            Write a representative frame of each video as an image: a typical frame of its opening, not a black or empty one, or the frame at --at.
  scenes <inputs>               Find the cuts between shots: list where each scene starts (frame, time and how sharp the cut is), and optionally write a frame of each.
  analyze <inputs>              Look for black, frozen, silent, cropped, interlaced and duplicate stretches, scene cuts, signal levels and loudness in one pass, as ffmpeg's detection filters do.
  waveform <inputs>             Draw the waveform of each file's audio as an image: the min to max outline of each column with the RMS level inside, as editors and podcast players show it.
  spectrum <inputs>             Draw the spectrogram of each file's audio as an image: frequency up, time across, level as color.
  generate <source> <file>      Write a test clip or sound: moving pattern with frame number and timecode, color bars, a solid color or a gradient, with or without a tone; or a sine, silence, noise or sweep on its own.
  sheet <inputs>                Make a contact sheet: a grid of evenly spaced frames, with their times and a title if asked.
  animate <inputs>              Make an animated GIF, WebP or PNG (APNG) from a stretch of video, at a frame rate and size of your choice.
  hash <inputs>                 Hash every decoded frame or packet of each track, in the layout of ffmpeg -f framemd5, to check that decoding matches.
  compare <reference> <inputs>  Measure PSNR and SSIM per plane between a reference clip and others, frame by frame in presentation order, as ffmpeg's psnr and ssim filters do.
  verify <inputs>               Check FFV1 files for damage without decoding: every slice's CRC and footer and the configuration CRC. Exit code 1 when a file is damaged.
  audio <inputs>                Decode audio to WAV, FLAC, Ogg FLAC, Opus, AIFF, CAF, AAC or ALAC, or encode a video file's audio again while copying its video unchanged: resample, remix and change the sample format.
  join <inputs>                 Join clips of any size, frame rate and audio into one, fitted to one canvas, with an optional transition between them; everything is encoded again. For clips that already match, concat copies without decoding.
  fade <input>                  Fade a clip in from a colour and out to it, picture and sound together; like ffmpeg's fade and afade.
  overlay <main> <over>         Draw one clip over another, such as a logo or a keyed presenter, with an opacity and a time window; like ffmpeg's overlay (with chromakey and despill for --key).
  pip <main> <inset>            Show a second clip small in a corner of the first (picture-in-picture), with a time window and fades.
  stack <inputs>                Show clips side by side, one above the other, or in a grid; like ffmpeg's hstack, vstack and xstack.
  speed <input> <factor>        Play a clip faster or slower: the picture takes the nearest frames, and the sound keeps its pitch; like ffmpeg's setpts with atempo.
  reverse <input>               Play a clip backwards, picture and sound, holding only one keyframe interval at a time; like ffmpeg's reverse and areverse, which hold the whole clip.
  loop <input>                  Play a clip several times in a row; like ffmpeg's loop and aloop.
  freeze <input>                Hold one frame of a clip still for a while, with silence, then go on; --at end holds the last frame, like ffmpeg's tpad.
  slideshow <images>            Make a video of images shown one after another, with transitions and an optional pan and zoom; like ffmpeg's loop=1, zoompan and xfade, but with sub-pixel motion.
  stabilize <input>             Take the shake out of a clip in two passes: measure the camera's motion (corners tracked with Lucas-Kanade, a RANSAC fit), smooth its path with a Gaussian, and warp each frame onto it; like ffmpeg's vidstabdetect and vidstabtransform.
  edit <file>                   Render an edit file: clips on a track with transitions, layers over it and effects with time windows. Every other editing command writes one with --save-edit.
  formats                       List the containers and codecs egami-video reads and writes, like ffmpeg -formats and -codecs.
  hwprobe                       List the GPUs whose video engines Egami.Video.Hardware can use, with the codecs, profiles and limits of each.
  ffmpeg <arguments>            Run an ffmpeg command line with egami-video: 'egami-video ffmpeg -i in.avi -c copy out.mkv'. --explain prints the native command instead. Takes -i, -f, -y, -n, -ss, -to, -t, -itsoffset, -framerate, -map, -c, -codec, -c:v, -c:a, -c:s, -vcodec, -acodec, -scodec, -an, -vn, -sn, -dn, -r, -s, -frames:v, -vframes, -q:v, -qscale:v, -ar, -ac, -sample_fmt, -metadata, -map_metadata, -map_chapters, -vf, -filter:v, -af, -filter:a, -lavfi, -filter_complex (psnr, ssim, showwavespic, showspectrumpic, and the editing filters), -loop 1 on an image, -segment_time, -segment_times, -f hls with -hls_time, -hls_list_size, -hls_playlist_type, -hls_flags (delete_segments, single_file, iframes_only, program_date_time, independent_segments), -hls_key_info_file, -hls_enc, -hls_segment_type fmp4 and -master_pl_name, and a ladder with -var_stream_map, -s:v:N and -b:v:N (VP9 or AV1), -update, -progress, -stats, -nostats, -stats_period, -hide_banner, -loglevel, -v, -nostdin, %d patterns and pipe:; filters scale, crop, pad, transpose, hflip, vflip, fps, thumbnail, select (scene), tile; subtitles and ass (burn-in, with filename, original_size, fontsdir, charenc, stream_index and force_style); -filter_complex "[0:v][0:s]overlay" (or [1:s] for a second input) to burn a subtitle stream in; to -f null the detection filters blackdetect, freezedetect, cropdetect, idet, signalstats, blurdetect, blockdetect, silencedetect, volumedetect, astats and ebur128; the audio filters volume, afade, atempo, adelay, apad, atrim, asetpts, highpass, lowpass, bandpass, bandreject, allpass, equalizer, bass, lowshelf, treble, highshelf, acompressor, agate, alimiter, loudnorm, silenceremove in -af; the editing filters fade, setpts (a constant factor), reverse, loop, tpad (clone), fps, scale, xfade, concat, overlay, hstack, vstack, xstack (grid), zoompan, chromakey, colorkey, despill, hflip and vflip (with enable), subtitles and ass, deshake, vidstabdetect and vidstabtransform; audio afade, acrossfade, amix, atempo, volume, areverse and aloop, with enable='between(t,a,b)', rendered as one edit; -f lavfi sources testsrc, testsrc2, smptebars, smptehdbars, color, sine, anullsrc and anoisesrc; anything else stops with exit code 2.
  ffprobe <arguments>           Run an ffprobe command line with egami-video: 'egami-video ffprobe -of json -show_streams in.mkv'. --explain prints the native command instead. Takes -i, -show_streams, -show_format, -show_packets, -show_frames, -show_chapters, -select_streams, -show_entries, -of, -print_format, -output_format (json, csv, compact, default, flat, xml), -v, -loglevel, -hide_banner, -pretty; anything else stops with exit code 2.
  mcp                           Serve egami-video's commands as tools to an AI assistant over the Model Context Protocol, on standard input and output. Tools read and write only inside the folders the assistant opened and those given with --allow, and never replace an input unless asked.
```

## info

```text
Description:
  Show what media files hold: container, duration, tracks and codecs, tags, chapters and attachments; with options, packets and frames. Like ffprobe.

Usage:
  egami-video info <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -t, --track <track>                       Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                           Leave out audio tracks.
  -sn, --no-subtitles                       Leave out subtitle tracks.
  -r, --recursive                           Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                        How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                               Stop at the first file that fails.
  -a, --all                                 Also read every packet: packet and keyframe counts, start times, sizes and bit rates per track.
  --headers                                 Also show the codec headers of each track's first frame (profile, size, color and so on).
  --packets                                 List every packet: track, timestamps, duration, size and flags.
  --frames                                  Decode and list every frame: track, timestamp, duration, size or samples.
  -f, --format <text|json|csv|xml|ffprobe>  How to write: text (the default), json, csv (packet and frame lists), xml (the json fields), or ffprobe (JSON with ffprobe's field names).
  --json                                    Write JSON (schema 1); the same as --format json.
  --csv                                     Write CSV; the same as --format csv.
  --variant <index|720p|max-bandwidth>      Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                       Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## remux

```text
Description:
  Copy tracks into another container without decoding: change AVI to Matroska, pick tracks, keep tags, chapters and attachments.

Usage:
  egami-video remux <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --fragment <length>                   Write fragmented MP4, for streaming and browsers' Media Source Extensions: fragments start at the first video keyframe after this long (2s without a value), or at every one with --fragment=keyframe. Give a length as --fragment=4s.
  --timecode <HH:MM:SS:FF>              QuickTime (.mov) only: write a timecode track starting at this SMPTE timecode, such as 01:00:00:00, or 01:00:00;00 (';' before the frames) for drop-frame timecode at 29.97 or 59.94 frames a second. It counts at the first video track's frame rate and replaces the input's timecode; without it, a .mov input's timecode is kept.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## trim

```text
Description:
  Cut a part out of files: every track from --from up to --to, with timestamps starting at 0; subtitle cues shown across the cut are clipped to it. Without --smart or --reencode nothing is decoded and the cut starts at the video keyframe at or before --from, like ffmpeg -ss -to -c copy.

Usage:
  egami-video trim <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --from <time>                         Where the cut starts: seconds, [HH:]MM:SS[.mmm] or a frame number such as #250; the copy starts at the video keyframe at or before it.
  --to <time>                           Where the cut ends, written as for --from; nothing that starts at or after it is kept.
  --duration <time>                     How long the cut is, counted from --from, instead of --to.
  --smart                               Cut on the exact frame: encode again only the VP8, VP9 or AV1 frames from --from up to the next keyframe, matching the stream at its own quantizer, and copy every other packet. Audio is cut at the sample where the container can say so (PCM, MP4, Matroska Opus).
  --reencode                            Cut on the exact frame by encoding the whole cut's video again, with the same codec at the source's quantizer.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## concat

```text
Description:
  Join clips with the same tracks and codecs into one file without decoding, one after another in the order given (globs sorted by name).

Usage:
  egami-video concat <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## segment

```text
Description:
  Split files into parts without decoding, at video keyframes: -o names the parts with {part} (from 1), such as out-{part:000}.mkv; a folder takes {name}-{part:000}.{ext}. --hls and --dash write streaming segments and playlists into a folder.

Usage:
  egami-video segment <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --every <time>                        Split every so often, such as 10 or 1:00; each part starts at the first video keyframe at or after its split point.
  --at <times>                          Split at these times, separated by commas, such as 1:00,2:30 or #250,#500; each part starts at the first video keyframe at or after its split point.
  --keep-timestamps                     Keep the input's timestamps in every part instead of starting each part at 0.
  --scenes                              Split at scene changes, as the scenes command finds them; each part starts at the video keyframe at or before its scene's first frame, and the gap is reported.
  --threshold <0-1>                     With --scenes: how sharp a change starts a scene, from 0 to 1. Default 0.15.
  --min-length <time>                   With --scenes: the shortest scene. Default 0.6s.
  --exact                               With --scenes: start every part on its scene's first frame, by smart cut (trim --smart): only the frames from there up to the next keyframe are encoded again.
  --hls                                 Write HLS: CMAF segments of the audio and video tracks into the folder -o names, with master.m3u8 and a playlist a track. --every sets the segment length (6s by default).
  --dash                                Write DASH: the same CMAF segments with manifest.mpd; give it with --hls for both from one set of segments.
  --live <segments>                     With --hls: write a live playlist, a window of the last N segments rewritten after each one (it ends with EXT-X-ENDLIST when the input does).
  --event                               With --hls: write an event playlist, rewritten after each segment and keeping every one.
  --delete-old                          With --live: delete the segments that left the window, once another window has passed.
  --encrypt <keyfile|auto>              With --hls: encrypt the segments with AES-128: auto makes a random key, written as key1.key next to the playlists; a file gives the 16-byte key (raw, or 32 hex digits).
  --key-uri <key-uri>                   With --encrypt: the key's URI in the playlists. With a key file it is the key's own (default: its file name, and the key is copied next to the playlists); with auto, what goes before key1.key.
  --key-rotation <N>                    With --encrypt auto: start a new random key every N segments (key2.key, key3.key and so on).
  --byte-range                          With --hls: put each track in one file (video1.mp4) that the playlists address with byte ranges, instead of a file a segment.
  --iframes                             With --hls: add an I-frame playlist for each video track, for scrubbing and trick play.
  --subs <file>                         With --hls: add a subtitle file (.srt, .vtt, .ass) as a WebVTT subtitle rendition; give it once a file. Text subtitle tracks of the input are added anyway.
  --program-date-time <time>            With --hls: write EXT-X-PROGRAM-DATE-TIME, from this time (ISO 8601) or, without one, from now.
  --master <name>                       With --hls: the multivariant playlist's file name. Default master.m3u8.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## hls

```text
Description:
  Encode a video to a bitrate ladder in one pass and write it as HLS into the folder -o names: master.m3u8 with a folder each variant (720p/), audio rendition (audio-en/) and the subtitles. Each audio track is encoded once in AAC and shared; text subtitle tracks become WebVTT. The --live, --event, --encrypt, --byte-range, --iframes, --program-date-time and --master options work as with segment --hls.

Usage:
  egami-video hls <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --ladder <auto|heights>               The variants: auto (the default: 2160, 1440, 1080, 720, 480 and 360 lines, as many as fit in the source), or heights separated by commas, each with its bitrate if wanted, such as 1080,720,480 or 1080:5M,720:2500k.
  --max-height <lines>                  With --ladder auto: the tallest variant, such as 720.
  -c, --codec <codec>                   The video codec: h264 when egami-video has its encoder, else vp9 (the default), av1 or hevc.
  --every <time>                        How long each segment lasts: every variant gets a keyframe at each segment's start. Default 6s.
  --effort <0-10>                       How hard the encoders work, 0 (fastest) to 10 (smallest); the codec's default otherwise.
  --audio-bitrate <bits/s>              The AAC bitrate, such as 128k; the encoder's default otherwise. Audio already in AAC is copied.
  --live <segments>                     With --hls: write a live playlist, a window of the last N segments rewritten after each one (it ends with EXT-X-ENDLIST when the input does).
  --event                               With --hls: write an event playlist, rewritten after each segment and keeping every one.
  --delete-old                          With --live: delete the segments that left the window, once another window has passed.
  --encrypt <keyfile|auto>              With --hls: encrypt the segments with AES-128: auto makes a random key, written as key1.key next to the playlists; a file gives the 16-byte key (raw, or 32 hex digits).
  --key-uri <key-uri>                   With --encrypt: the key's URI in the playlists. With a key file it is the key's own (default: its file name, and the key is copied next to the playlists); with auto, what goes before key1.key.
  --key-rotation <N>                    With --encrypt auto: start a new random key every N segments (key2.key, key3.key and so on).
  --byte-range                          With --hls: put each track in one file (video1.mp4) that the playlists address with byte ranges, instead of a file a segment.
  --iframes                             With --hls: add an I-frame playlist for each video track, for scrubbing and trick play.
  --program-date-time <time>            With --hls: write EXT-X-PROGRAM-DATE-TIME, from this time (ISO 8601) or, without one, from now.
  --master <name>                       With --hls: the multivariant playlist's file name. Default master.m3u8.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## timestamps

```text
Description:
  Change packet timestamps without decoding: shift tracks, re-time video to a constant frame rate, repair broken timestamps or start at 0. With --track, --shift, --rate and --fix change only those tracks; every track is written.

Usage:
  egami-video timestamps <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --shift <time>                        Move timestamps later, or earlier with a minus sign: seconds or [HH:]MM:SS[.mmm], such as 1.5, -1.5 or --shift=-0:01.
  --rate <fps>                          Re-time video packets to a constant frame rate in presentation order, such as 25 or 30000/1001; audio stays as it is.
  --fix                                 Repair duplicated or out-of-order timestamps and missing durations: decode order, strictly increasing times per track (subtitle cues may start together), durations from the frame rate or the next packet.
  --start-at-zero                       Move every track by the same amount so the earliest packet starts at 0.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## extract

```text
Description:
  Copy a track into its own file without decoding (VP8, VP9 and AV1 to IVF, PCM to WAV, FLAC to FLAC, Opus and Vorbis to Ogg, the rest to Matroska), or write attachments and cover art as files.

Usage:
  egami-video extract <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --attachment <name|index|all>         Write attachments as files instead of a track: by name, by index counted from 0, or all.
  --cover                               Write the cover art as a file instead of a track.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## embed

```text
Description:
  Add tracks from other files, attachments and cover art to a file without decoding, and set track languages, names and defaults. Track numbers count the output's tracks from 1.

Usage:
  egami-video embed <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --add <file[:tracks]>                 Add the tracks of another file, all of them or those a track spec after ':' picks (audio.flac, other.mkv:a:1).
  --attach <file>                       Add a file as an attachment, such as a font for subtitles.
  --cover <image>                       Add a JPEG, PNG or WebP image as cover art, replacing any cover art the input has.
  --language <track=language>           Set an output track's language, such as 2=eng or a:0=nor.
  --name <track=name>                   Set an output track's name, such as s:0=Commentary.
  --default <track>                     Make an output track the default one of its kind; the others of that kind are not.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## metadata

```text
Description:
  Write tags, chapters, track names and languages and attachment names as JSON, or copy a file with them changed from such a JSON or with --set, --remove and --chapter.

Usage:
  egami-video metadata <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --load <file.json>                    Take tags, chapters, track fields and attachments from a JSON file as metadata writes it; keys it leaves out stay.
  --clear                               Drop the tags, chapters, track names, languages and attachments that --load's JSON leaves out (all of them without --load).
  --set <KEY=value>                     Set a file tag, such as TITLE=Holiday; repeat it for more.
  --remove <KEY>                        Remove a file tag; repeat it for more.
  --chapter <start[-end]=title>         Add a chapter, such as 1:30-2:45=Intro or 90=Part two; repeat it for more.
  --timecode <HH:MM:SS:FF>              QuickTime (.mov) only: write a timecode track starting at this SMPTE timecode, such as 01:00:00:00, or 01:00:00;00 (';' before the frames) for drop-frame timecode at 29.97 or 59.94 frames a second. It counts at the first video track's frame rate and replaces the input's timecode; without it, a .mov input's timecode is kept.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## subs

```text
Description:
  Convert SRT, WebVTT and ASS files, shift and sync their timing, copy subtitle tracks out of and into media files, and burn them into the picture.

Usage:
  egami-video subs [command] [options]

Options:
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.

Commands:
  convert <inputs>  Write subtitle files in another format (SRT, WebVTT, ASS), optionally cut to a time range, sorted or with overlaps fixed. What the target cannot hold is reported once per kind.
  shift <inputs>    Move subtitle times by an offset, and scale them for a speed or frame rate change.
  sync <inputs>     Retime subtitles by sync points: one moves every cue by the same amount, two also fix a speed difference.
  extract <inputs>  Write a media file's subtitle tracks as files: text ones as SRT, WebVTT or ASS; Blu-ray, DVD and DVB picture ones as PNG pictures with a JSON list of their times and places, or Blu-ray ones as .sup.
  embed <inputs>    Add subtitle files to a media file as tracks, copying its other tracks without decoding. SRT, WebVTT and ASS stay as they are in Matroska; WebM takes WebVTT and MP4 mov_text or WebVTT, converted as needed.
  burn <files>      Draw subtitles into a video's picture and encode it again, as ffmpeg's subtitles and ass filters do; audio and subtitle tracks are copied.
```

### subs convert

```text
Description:
  Write subtitle files in another format (SRT, WebVTT, ASS), optionally cut to a time range, sorted or with overlaps fixed. What the target cannot hold is reported once per kind.

Usage:
  egami-video subs convert <inputs>... [options]

Arguments:
  <inputs>  SRT, WebVTT, ASS or SSA files, globs (*, ?, **) expanded the same way in every shell, media files with a subtitle track, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <srt|vtt|ass>            The subtitle format to write: srt, vtt or ass, when -o's extension does not say.
  --encoding <name>                     Read files without a byte order mark that are not UTF-8 in this code page, such as windows-1250, instead of Windows-1252.
  --strict                              Fail on a malformed file instead of repairing it with a warning.
  --bom                                 Start the written files with a UTF-8 byte order mark.
  --crlf                                End lines with CR LF, as Windows tools write them, instead of LF.
  -t, --track <track>                   The subtitle track of a media file input: s:1, s:eng or a track number as info shows it; the first one by default.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Replace each input with its changed file when there is no -o, or allow -o to name an input.
  --fail-fast                           Stop at the first file that fails.
  --from <time>                         Keep only what shows from this time on; cues across it are cut there.
  --to <time>                           Keep only what shows before this time; cues across it are cut there.
  --rebase                              Move the cues so --from becomes 0, as trim does to a video.
  --sort                                Put the cues in time order.
  --fix-overlaps                        Sort, and end each cue when the next one on its layer starts, so lines never show at once by accident.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

### subs shift

```text
Description:
  Move subtitle times by an offset, and scale them for a speed or frame rate change.

Usage:
  egami-video subs shift <inputs>... [options]

Arguments:
  <inputs>  SRT, WebVTT, ASS or SSA files, globs (*, ?, **) expanded the same way in every shell, media files with a subtitle track, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <srt|vtt|ass>            The subtitle format to write: srt, vtt or ass, when -o's extension does not say.
  --encoding <name>                     Read files without a byte order mark that are not UTF-8 in this code page, such as windows-1250, instead of Windows-1252.
  --strict                              Fail on a malformed file instead of repairing it with a warning.
  --bom                                 Start the written files with a UTF-8 byte order mark.
  --crlf                                End lines with CR LF, as Windows tools write them, instead of LF.
  -t, --track <track>                   The subtitle track of a media file input: s:1, s:eng or a track number as info shows it; the first one by default.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Replace each input with its changed file when there is no -o, or allow -o to name an input.
  --fail-fast                           Stop at the first file that fails.
  --by <time>                           Move every cue: positive to show later, negative to show sooner, such as 2.5, -1:30 or -500ms.
  --scale <factor>                      Multiply every time first, such as 1001/1000 or 0.96.
  --fps <from:to>                       Retime for a frame rate change first, such as 23.976:25 for a film sped up to 25 fps.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

### subs sync

```text
Description:
  Retime subtitles by sync points: one moves every cue by the same amount, two also fix a speed difference.

Usage:
  egami-video subs sync <inputs>... [options]

Arguments:
  <inputs>  SRT, WebVTT, ASS or SSA files, globs (*, ?, **) expanded the same way in every shell, media files with a subtitle track, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <srt|vtt|ass>            The subtitle format to write: srt, vtt or ass, when -o's extension does not say.
  --encoding <name>                     Read files without a byte order mark that are not UTF-8 in this code page, such as windows-1250, instead of Windows-1252.
  --strict                              Fail on a malformed file instead of repairing it with a warning.
  --bom                                 Start the written files with a UTF-8 byte order mark.
  --crlf                                End lines with CR LF, as Windows tools write them, instead of LF.
  -t, --track <track>                   The subtitle track of a media file input: s:1, s:eng or a track number as info shows it; the first one by default.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Replace each input with its changed file when there is no -o, or allow -o to name an input.
  --fail-fast                           Stop at the first file that fails.
  --map <subtitle=video> (REQUIRED)     A time in the subtitles and where it should be in the video, such as 1:02.5=1:04; give two, far apart, to fix a speed difference too.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

### subs extract

```text
Description:
  Write a media file's subtitle tracks as files: text ones as SRT, WebVTT or ASS; Blu-ray, DVD and DVB picture ones as PNG pictures with a JSON list of their times and places, or Blu-ray ones as .sup.

Usage:
  egami-video subs extract <inputs>... [options]

Arguments:
  <inputs>  Media files with subtitle tracks, Blu-ray .sup files, DVD .idx and .sub pairs, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {track} (the track number) and {format}, or - for standard output.
  -t, --track <track>                   Which subtitle tracks: s:1, s:eng or track numbers as info shows them; repeat it or separate with commas. Every subtitle track by default.
  -f, --format <srt|vtt|ass|png|sup>    What to write: srt, vtt or ass for text subtitles, each track's own by default; png (the default) or sup (Blu-ray only) for picture subtitles.
  --encoding <name>                     Read files without a byte order mark that are not UTF-8 in this code page, such as windows-1250, instead of Windows-1252.
  --strict                              Fail on a malformed file instead of repairing it with a warning.
  --bom                                 Start the written files with a UTF-8 byte order mark.
  --crlf                                End lines with CR LF, as Windows tools write them, instead of LF.
  --in-place                            Allow outputs to replace their inputs.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

### subs embed

```text
Description:
  Add subtitle files to a media file as tracks, copying its other tracks without decoding. SRT, WebVTT and ASS stay as they are in Matroska; WebM takes WebVTT and MP4 mov_text or WebVTT, converted as needed.

Usage:
  egami-video subs embed <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --add <file[=language]> (REQUIRED)    A subtitle file to add as a track, with an optional language after '=' (movie.nor.srt=nor); repeat it for more.
  --name <index=name>                   Name an added track, in --add's order from 1: 1=Commentary.
  --default <index>                     Make an added track the default subtitles, in --add's order from 1.
  --replace                             Leave out the input's own subtitle tracks.
  --encoding <name>                     Read files without a byte order mark that are not UTF-8 in this code page, such as windows-1250, instead of Windows-1252.
  --strict                              Fail on a malformed file instead of repairing it with a warning.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

### subs burn

```text
Description:
  Draw subtitles into a video's picture and encode it again, as ffmpeg's subtitles and ass filters do; audio and subtitle tracks are copied.

Usage:
  egami-video subs burn <files>... [options]

Arguments:
  <files>  The video; then the subtitles: an SRT, WebVTT, ASS or SSA file, a Blu-ray .sup file, a DVD .idx and .sub pair, or a media file with a text, Blu-ray, DVD or DVB subtitle track (the video's own when left out); then the output, if -o does not name it.

Options:
  -o, --output <path>                   The video to write, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, mov, avi, y4m), when the output's extension does not say.
  --subtitle-track <index>              Which subtitle track of a media file (or language of an .idx file) to draw, from 0 in file order, as ffmpeg's si counts them; 0 by default.
  --fonts-dir <folder>                  A folder of font files to find the subtitles' fonts in by family name, before the system's fonts, as ffmpeg's fontsdir; repeat it for more.
  --force-style <field=value,...>       Change every style as ffmpeg's force_style does: ASS style fields such as FontName=Arial,FontSize=24,PrimaryColour=&H0000FFFF,Outline=1; Style.Field changes one style.
  --original-size <WxH>                 The frame size the subtitles were written for, when the file does not say, as ffmpeg's original_size; letters keep their proportions on frames of another shape.
  --no-system-fonts                     Draw only with the fonts of --fonts-dir and those attached to the file, not the system's.
  --no-substitutes                      Leave out Egami.Fonts.Substitutes, which draws files written for Arial, Times New Roman and other common fonts at the same widths where those are not installed.
  --forced-only                         Of Blu-ray and DVD subtitles, draw only those the disc shows even when subtitles are off; DVB subtitles have no such mark.
  --picture-fit <inside|keep|squeeze>   Where picture subtitles go when the video was cropped or resized: inside (the default) moves those falling outside back in, keep leaves them where the disc put them, squeeze also scales to the video's height.
  -c, --codec <codec>                   The video codec to encode with: mjpeg, vp8, vp9, av1, ffv1, qtrle, png or raw. The input's codec when Egami.Video can encode it, else mjpeg.
  --quality <1-100>                     The encoder's quality from 1 to 100.
  --keyframe-interval <frames>          The most frames from one keyframe to the next; FFV1 makes every frame a keyframe unless this is given.
  --slices <count>                      FFV1: slices a frame is cut into, coded in parallel, 1 to 1024; picked from the frame size by default.
  --no-slice-crc                        FFV1: leave out the slice CRCs that let verify check the file.
  --coder <range|range-default|golomb>  FFV1: range (the default, smallest), range-default (the default state table) or golomb (faster, 8 bits at most).
  --context <small|large>               FFV1: the context model, small or large; picked from --effort by default.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --encoding <name>                     Read a subtitle file without a byte order mark that is not UTF-8 in this code page, such as windows-1250, as ffmpeg's charenc.
  --strict                              Fail on a malformed subtitle file instead of repairing it with a warning.
  -an, --no-audio                       Leave out the audio tracks.
  -sn, --no-subtitles                   Leave out the subtitle tracks, which are copied as they are by default.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## frames

```text
Description:
  Write video frames as images: every frame, one every few seconds, at given times, keyframes or a few evenly spaced.

Usage:
  egami-video frames <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  -o, --output <template>               Where to write: a template with {frame} (the frame number from 0, padded as in {frame:0000}), {name}, {dir}, {index} and {format}, a folder, or - for standard output (one frame, with --format).
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, ...), when -o's extension does not say; always for -o -.
  --quality <0-100>                     Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL).
  --set <fmt.key=value>                 Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  --every <time|#n>                     One frame per length of time (10s, 1:00), or every nth frame with #n (#25).
  --at <t1,t2,...>                      Only the frames shown at these times, separated by commas (5, 1:30, #100).
  --keyframes                           Only the keyframes.
  --count <n>                           This many frames, evenly spaced from the first frame to the last.
  --from <time>                         Start at this time, or at a frame number with #n.
  --to <time>                           Stop before this time, or before a frame number with #n.
  --auto-orient                         Turn the frames upright by the track's rotation, as players show them.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## encode

```text
Description:
  Make a clip from images, an image sequence or a Y4M stream, with Motion JPEG, VP8 or uncompressed video, and audio from another file.

Usage:
  egami-video encode <inputs>... [options]

Arguments:
  <inputs>  Images in order (files, or globs sorted by name), an image sequence such as shots/{frame:0000}.png or shots/%04d.png, an animated SVG, a video such as a Y4M file, or - for Y4M or Matroska on standard input.

Options:
  -o, --output <path>                   The clip to write, or - for standard output (with --format).
  -f, --format <container>              The container by name or extension (mkv, avi, mp4, mov, y4m), when -o's extension does not say; always for -o -.
  --rate <fps>                          Frames per second, such as 25, 29.97 or 30000/1001; 25 for images, and a video's own rate for a video.
  -c, --codec <codec>                   The video codec: mjpeg (the default), vp8 or vp9 (for webm, mkv and ivf), av1 (also for mp4 and obu), ffv1 (lossless, for mkv and avi), qtrle or png (lossless QuickTime Animation and PNG, for mov and mkv), or raw (uncompressed, the default for y4m).
  --quality <0-100>                     Quality from 0 to 100: 75 by default for Motion JPEG, 60 for VP8, VP9 and AV1.
  --effort <0-10>                       VP8, VP9 and AV1: how hard to work, 0 (fastest) to 10 (smallest); 4 by default.
  -b, --bitrate <bits/s>                VP8, VP9 and AV1: aim at this average bitrate instead of a quality, such as 2000k or 1.5M.
  --size <WxH>                          Fit every frame into this size, keeping its shape, with black around it; images take the first image's size by default.
  --chroma <420|422|444>                Chroma subsampling for frames made from images: 420 (the default), 422 or 444.
  -t, --duration <time>                 For an SVG input: how long to draw its animation, in seconds or [HH:]MM:SS[.mmm]; by default one loop, or up to the end of its last animation, at most 10 seconds.
  --audio <file>                        Add the first audio track of this file, copied without decoding (or filtered and encoded again with the audio filter options), up to the end of the video.
  --fragment <length>                   Write fragmented MP4, for streaming and browsers' Media Source Extensions: fragments start at the first video keyframe after this long (2s without a value), or at every one with --fragment=keyframe. Give a length as --fragment=4s.
  --timecode <HH:MM:SS:FF>              QuickTime (.mov) only: write a timecode track starting at this SMPTE timecode, such as 01:00:00:00, or 01:00:00;00 (';' before the frames) for drop-frame timecode at 29.97 or 59.94 frames a second. It counts at the first video track's frame rate and replaces the input's timecode; without it, a .mov input's timecode is kept.
  --gain <dB>                           Change the level by this many decibels, such as -3 or 6.
  --fade-in <time>                      Fade the sound in over this long from its start, such as 2 or 500ms.
  --fade-out <time>                     Fade the sound out over this long to its end.
  --tempo <factor>                      Play the sound faster or slower, from 0.25 to 4, keeping the pitch.
  --normalize <target>                  Bring the loudness to a target in two passes: ebu (-23 LUFS), atsc (-24), streaming (-14), podcast (-16) or a number of LUFS.
  --trim-silence                        Cut the silence at the start and the end (audio files only: it would put the sound out of step with video).
  --af <filters>                        Audio filters in ffmpeg's -af syntax: volume, afade, atempo, adelay, apad, atrim, asetpts, highpass, lowpass, bandpass, bandreject, allpass, equalizer, bass, lowshelf, treble, highshelf, acompressor, agate, alimiter, loudnorm, silenceremove.
  --keyframe-interval <frames>          The most frames from one keyframe to the next; FFV1 makes every frame a keyframe unless this is given.
  --slices <count>                      FFV1: slices a frame is cut into, coded in parallel, 1 to 1024; picked from the frame size by default.
  --no-slice-crc                        FFV1: leave out the slice CRCs that let verify check the file.
  --coder <range|range-default|golomb>  FFV1: range (the default, smallest), range-default (the default state table) or golomb (faster, 8 bits at most).
  --context <small|large>               FFV1: the context model, small or large; picked from --effort by default.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## run

```text
Description:
  Run egami's steps over every frame of a video, separated by +, and encode it again: 'egami-video run in.mkv crop 0 60 1920 960 + resize 1280x + save out.mkv'. 'egami-video run --list' lists the steps; audio and subtitles are copied, and frames keep their times.

Usage:
  egami-video run [<inputs-and-steps>...] [options] [[--] <additional arguments>...]]

Arguments:
  <inputs-and-steps>  Videos (files, globs, -), then steps separated by +, ending in save out.mkv if -o is not given.

Options:
  -o, --output <path>                   Where the video goes when save has no path: a file, a folder, a template with {name}, or - with --format.
  -f, --format <container>              The output container (mkv, avi …), when the output's extension does not say.
  --codec <codec>                       The video codec to encode with: mjpeg, vp8, vp9, av1, ffv1, qtrle, png or raw. The input's codec when Egami.Video can encode it, else mjpeg.
  --keyframe-interval <frames>          The most frames from one keyframe to the next; FFV1 makes every frame a keyframe unless this is given.
  --slices <count>                      FFV1: slices a frame is cut into, coded in parallel, 1 to 1024; picked from the frame size by default.
  --no-slice-crc                        FFV1: leave out the slice CRCs that let verify check the file.
  --coder <range|range-default|golomb>  FFV1: range (the default, smallest), range-default (the default state table) or golomb (faster, 8 bits at most).
  --context <small|large>               FFV1: the context model, small or large; picked from --effort by default.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --quality <1-100>                     The encoder's quality from 1 to 100.
  --crop <auto>                         auto finds the black bars of letterbox, pillarbox and windowbox video, as the analyze command's crop detector does, and crops them off before the other steps.
  --rate <fps>                          Frames per second of the output, dropping or repeating frames to match; frames keep their own times by default.
  -t, --track <track>                   Which video track to run the steps over: v:1 for the second, or a track number; audio and subtitle tracks are copied.
  -an, --no-audio                       Leave out the audio tracks.
  -sn, --no-subtitles                   Leave out the subtitle tracks.
  --af <filters>                        Filter the audio tracks, in ffmpeg's -af syntax (volume, afade, atempo, adelay, apad, atrim, asetpts, highpass, lowpass, bandpass, bandreject, allpass, equalizer, bass, lowshelf, treble, highshelf, acompressor, agate, alimiter, loudnorm, silenceremove), and encode them again; by default they are copied.
  --gain <dB>                           Change the audio's level by this many decibels.
  --fade-in <time>                      Fade the audio in over this long from its start.
  --fade-out <time>                     Fade the audio out over this long to its end.
  --tempo <factor>                      Change the audio's tempo, 0.25 to 4 (it no longer lines up with the picture).
  --normalize <target>                  Bring the audio's loudness to ebu, atsc, streaming, podcast or a number of LUFS, in two passes.
  -w, --workflow <file>                 Take the steps from an egami JSON workflow file.
  --save-workflow <file>                Write the steps to a JSON workflow file (then run them, unless --dry-run).
  --dry-run                             Print the steps and the file each input would write, and stop.
  --list                                List every step with its arguments; --list <step> shows one.
  -r, --recursive                       Take every media file in folders given as inputs.
  -j, --jobs <count>                    How many files to work on at once; 0 for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.

Additional Arguments:
  Arguments passed to the application that is being run.
```

## thumbnail

```text
Description:
  Write a representative frame of each video as an image: a typical frame of its opening, not a black or empty one, or the frame at --at.

Usage:
  egami-video thumbnail <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - for standard output.
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                   Which video track: v:1 for the second, or a track number as info shows it; the first video track by default.
  --quality <0-100>                     Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                 Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  -s, --size <size>                     The thumbnail's size in egami's size syntax: 320x, x180, 320x180 (fits inside), 50%.
  --at <time>                           Take the frame shown at this time (seconds, [HH:]MM:SS[.mmm] or #frame) instead of choosing one.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## scenes

```text
Description:
  Find the cuts between shots: list where each scene starts (frame, time and how sharp the cut is), and optionally write a frame of each.

Usage:
  egami-video scenes <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                    Also write a frame of each scene (the first, or as --frame says): a folder, or a template with {scene} (from 1, padded as {scene:000}), {name}, {dir} and {index}.
  -f, --format <format>                  The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                    Which video track: v:1 for the second, or a track number as info shows it; the first video track by default.
  --quality <0-100>                      Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                  Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                        Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                     How many files to work on at once; 0 (the default) for one per processor.
  --in-place                             Allow outputs to replace their inputs.
  --fail-fast                            Stop at the first file that fails.
  --method <adaptive|content|histogram>  How changes are scored: adaptive (the default; ignores fast motion), content (a fixed threshold, as ffmpeg's scene value) or histogram. [default: adaptive]
  --threshold <0-1>                      How sharp a change starts a scene, from 0 to 1; lower finds more cuts. Default 0.15 for adaptive, 0.4 for content and histogram.
  --min-gap, --min-length <time>         The shortest scene: a cut closer than this to the last one is not taken. [default: 0.6s]
  --fades                                Also find fades to and from black: a scene then starts in the middle of a fade, and the fades are listed.
  --flash <merge|suppress>               What a flash (a frame or two of a different picture, as a camera flash) does: merge (the default) keeps it in its scene; suppress also ignores the change it ends with. [default: merge]
  --frame <first|middle|last>            Which frame of each scene -o writes: first (the default), middle or last. Middle and last need a file, not standard input. [default: first]
  --series <file.csv>                    Also write every frame's change score to this CSV file.
  --json                                 Write the scenes as JSON.
  --csv                                  Write the scenes as CSV, one row per scene.
  --variant <index|720p|max-bandwidth>   Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                    Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## analyze

```text
Description:
  Look for black, frozen, silent, cropped, interlaced and duplicate stretches, scene cuts, signal levels and loudness in one pass, as ffmpeg's detection filters do.

Usage:
  egami-video analyze <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  -d, --detect <detectors>              What to look for, separated by commas or repeated: scenes, black, freeze, crop, interlace, duplicates, signal, blur, blockiness, silence, levels, loudness.
  --all                                 Run every detector the file has a track for; blur and blockiness come with signal.
  -ss, --start <time>                   Start here instead of at the beginning.
  --duration <time>                     Look at this much and stop.
  --series <file.csv>                   Also write per-frame and per-100 ms values (scene scores, black share, signal levels, loudness) to this CSV file.
  --json                                Write the findings as JSON.
  --csv                                 Write the findings as CSV, one row per range or value.
  --ffmpeg-log <filters>                Instead of the report, print the findings on standard error in the shape these ffmpeg filters log them, for scripts that read ffmpeg's output: blackdetect, freezedetect, cropdetect, idet, signalstats, blurdetect, blockdetect, silencedetect, volumedetect, astats, ebur128.
  --scene-method <method>               How scene changes are scored: adaptive (the default), content or histogram.
  --scene-threshold <0-1>               How sharp a change starts a scene, from 0 to 1. Default 0.15 for adaptive, 0.4 otherwise.
  --scene-min <time>                    The shortest scene. Default 0.6s.
  --black-min <time>                    The shortest black stretch reported, as blackdetect's d. Default 2s.
  --black-ratio <0-1>                   The share of black pixels that makes a frame black, as blackdetect's pic_th. Default 0.98.
  --black-pixel <0-1>                   How dark a pixel must be to count as black, as a share of the luma range, as blackdetect's pix_th. Default 0.10.
  --freeze-min <time>                   The shortest frozen stretch reported, as freezedetect's d. Default 2s.
  --freeze-noise <level>                How much change still counts as frozen, as a ratio (0.001) or in dB (-60dB), as freezedetect's n. Default 0.001.
  --silence-min <time>                  The shortest silence reported, as silencedetect's d. Default 2s.
  --silence-noise <level>               The level under which audio is silent, in dB (-50dB) or as a ratio (0.003), as silencedetect's n. Default -60dB.
  --silence-per-channel                 Also report each channel's silences, as silencedetect's mono.
  --crop-limit <level>                  The brightest a border may be, as a share of the range (0.094) or an 8-bit value (24), as cropdetect's limit. Default 24.
  --crop-round <n>                      Round the width and height down to a multiple of this, as cropdetect's round. Default 2.
  --crop-skip <n>                       Frames at the start not measured, as cropdetect's skip. Default 2.
  --dup-hi <n>                          The block difference no 8x8 block may pass, as mpdecimate's hi. Default 768.
  --dup-lo <n>                          The block difference only --dup-frac of blocks may pass, as mpdecimate's lo. Default 320.
  --dup-frac <0-1>                      The share of blocks that may pass --dup-lo, as mpdecimate's frac. Default 0.33.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## waveform

```text
Description:
  Draw the waveform of each file's audio as an image: the min to max outline of each column with the RMS level inside, as editors and podcast players show it.

Usage:
  egami-video waveform <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - for standard output.
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                   Which audio track: a:1 for the second, or a track number as info shows it; the first audio track by default.
  --quality <0-100>                     Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                 Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  -s, --size <WxH>                      The picture's size, width x height. Default 1800x280. [default: 1800x280]
  --channels <mixed|stacked>            mixed (the default) draws every channel in one strip; stacked gives each its own. [default: mixed]
  --scale <linear|db>                   linear (the default) or db, which shows quiet passages; --floor sets the lowest level. [default: linear]
  --floor <dB>                          The lowest level --scale db shows, in dBFS. Default -60. [default: -60]
  --color <color>                       The outline color as #rrggbb or #rrggbbaa. Default a mid blue.
  --rms-color <color|none>              The color of the RMS band inside the outline, or none. Default a light blue.
  --background <color>                  The background color. Default transparent, or dark gray with --legend.
  --legend                              Add a time axis and level labels around the picture.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## spectrum

```text
Description:
  Draw the spectrogram of each file's audio as an image: frequency up, time across, level as color.

Usage:
  egami-video spectrum <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - for standard output.
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                   Which audio track: a:1 for the second, or a track number as info shows it; the first audio track by default.
  --quality <0-100>                     Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                 Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  -s, --size <WxH>                      The picture's size, width x height. Default 1800x512. [default: 1800x512]
  --window <samples>                    The FFT window in samples, a power of two from 256 to 32768; longer resolves frequency finer and time coarser. Default 2048. [default: 2048]
  --scale <linear|log>                  The frequency axis: linear (the default) or log, which gives each octave the same height. [default: linear]
  --min-frequency <Hz>                  The lowest frequency on the log axis, in hertz. Default 20. [default: 20]
  --floor <dB>                          The level drawn darkest, in dBFS. Default -120. [default: -120]
  --ceiling <dB>                        The level drawn brightest, in dBFS, where a full-scale sine reads 0. Default 0. [default: 0]
  --channels <mixed|stacked>            mixed (the default) shows the mix of every channel; stacked gives each its own strip. [default: mixed]
  --colors <magma|gray>                 The color map: magma (the default) or gray. [default: magma]
  --legend                              Add a time axis and frequency labels around the picture.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## generate

```text
Description:
  Write a test clip or sound: moving pattern with frame number and timecode, color bars, a solid color or a gradient, with or without a tone; or a sine, silence, noise or sweep on its own.

Usage:
  egami-video generate <source> [<file>] [options]

Arguments:
  <source>  What to make: pattern, bars, solid, gradient (pictures) or sine, silence, noise, sweep (sound).
  <file>    The file to write; or give -o.

Options:
  -o, --output <path>                   The file to write: the container comes from its extension or --format.
  -f, --format <container>              The container by name or extension, when the file's extension does not say.
  -t, --duration <time>                 How long, in seconds or [HH:]MM:SS[.mmm]. Default 10. [default: 10]
  -s, --size <WxH>                      The picture size. Default 1280x720. [default: 1280x720]
  -r, --rate <fps>                      Frames per second, such as 25, 29.97 or 30000/1001. Default 30. [default: 30]
  --color <color>                       solid's color, and gradient's first, as #rrggbb. Default black for solid, black to white for gradient.
  --to-color <color>                    gradient's last color as #rrggbb.
  --vertical                            Run gradient from top to bottom instead of left to right.
  --bars <auto|hd|sd>                   Which bars: auto (the default; SMPTE RP 219 for HD sizes, EG 1 for SD), hd or sd. [default: auto]
  --tone                                Add a 1 kHz tone at -18 dBFS to a picture source: the same as --audio sine.
  --audio <source>                      Add a sound to a picture source: sine, silence, noise or sweep.
  --frequency <Hz>                      sine's frequency in hertz. Default 1000. [default: 1000]
  --level <dB>                          The level of sine (its peak), noise (its RMS) and sweep in dBFS. Default -18. [default: -18]
  --noise <white|pink>                  noise's color: white (the default) or pink. [default: white]
  --from <Hz>                           sweep's start frequency in hertz. Default 20. [default: 20]
  --to <Hz>                             sweep's end frequency in hertz. Default just below half the sample rate.
  -ar, --sample-rate <Hz>               The sample rate in hertz. Default 48000. [default: 48000]
  -ac, --channels <layout>              A channel count or a layout (mono, stereo, 5.1 …). Default stereo. [default: stereo]
  -c, --codec <codec>                   The video codec: mjpeg (the default), vp8, vp9 or raw (the default for y4m).
  --audio-codec <codec>                 The audio codec: flac, pcm or opus; by default Opus in WebM and .opus, PCM in WAV and AVI, and FLAC otherwise.
  --quality <0-100>                     The video quality from 0 to 100.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## sheet

```text
Description:
  Make a contact sheet: a grid of evenly spaced frames, with their times and a title if asked.

Usage:
  egami-video sheet <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - for standard output.
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                   Which video track: v:1 for the second, or a track number as info shows it; the first video track by default.
  --quality <0-100>                     Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                 Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --grid <CxR>                          Columns and rows of frames, such as 4x4 or 5x3. [default: 4x4]
  --width <pixels>                      The sheet's width in pixels; the tiles share it and keep the video's shape. [default: 1280]
  --timestamps                          Write each frame's time under it.
  --title                               Write the file's name, length, size and codec above the frames.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## animate

```text
Description:
  Make an animated GIF, WebP or PNG (APNG) from a stretch of video, at a frame rate and size of your choice.

Usage:
  egami-video animate <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   The animation to write: .gif, .webp or .png (APNG); a folder, or a template with {name}, {dir} and {index}.
  -f, --format <format>                 The image format by name or extension (png, jpg, webp, gif …), when -o's extension does not say.
  -t, --track <track>                   Which video track: v:1 for the second, or a track number as info shows it; the first video track by default.
  --quality <0-100>                     Lossy quality from 0 to 100 for formats that have one.
  --set <fmt.key=value>                 Writer settings as fmt.key=value, as egami takes them.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  --rate <fps>                          Frames per second of the animation; frames of the video are dropped or held to match. [default: 10]
  -s, --size <size>                     The animation's size in egami's size syntax: 320x, x180, 320x180 (fits inside), 50%.
  --from <time>                         Start at this time (seconds, [HH:]MM:SS[.mmm] or #frame); the start of the video by default.
  --to <time>                           End at this time; the end of the video by default.
  --loop <count>                        How many times the animation plays; 0 (the default) loops forever.
  --lossless                            Write lossless WebP.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## hash

```text
Description:
  Hash every decoded frame or packet of each track, in the layout of ffmpeg -f framemd5, to check that decoding matches.

Usage:
  egami-video hash <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  --packets                             Hash every packet as stored instead of every decoded frame, as ffmpeg -c copy -f framemd5 does.
  --algorithm <md5|sha256>              The hash: md5 (the default, as framemd5) or sha256. [default: md5]
  --total                               End with a line per track that hashes all its frames or packets together.
  --sample-format <format>              Convert decoded audio to u8, s16, s32, f32 or f64 before hashing; s16 matches ffmpeg's framemd5 default.
  -f, --format <text|json|csv>          How to write: text (the default, framemd5's lines), json or csv.
  --json                                Write JSON; the same as --format json.
  --csv                                 Write CSV; the same as --format csv.
  -o, --output <file>                   Write the hashes to this file instead of standard output.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## compare

```text
Description:
  Measure PSNR and SSIM per plane between a reference clip and others, frame by frame in presentation order, as ffmpeg's psnr and ssim filters do.

Usage:
  egami-video compare <reference> <inputs>... [options]

Arguments:
  <reference>  The original clip, or - for standard input.
  <inputs>     The clips to measure against the reference: files, globs (*, ?, **), folders with --recursive, or - for standard input.

Options:
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  -m, --metric <psnr,ssim>              What to measure: psnr, ssim, or both separated by a comma (the default). [default: psnr,ssim]
  --per-frame                           Also list the scores of every frame.
  --scale                               Resize frames to the reference's size (bicubic) when the sizes differ.
  --min-psnr <dB>                       Exit with 1 when a clip's average PSNR is below this many decibels.
  --min-ssim <value>                    Exit with 1 when a clip's average SSIM is below this, from 0 to 1.
  -f, --format <text|json|csv>          How to write: text (the default), json or csv.
  --json                                Write JSON; the same as --format json.
  --csv                                 Write CSV; the same as --format csv.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## verify

```text
Description:
  Check FFV1 files for damage without decoding: every slice's CRC and footer and the configuration CRC. Exit code 1 when a file is damaged.

Usage:
  egami-video verify <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                           Stop at the first file that fails.
  --json                                Write the results as JSON.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## audio

```text
Description:
  Decode audio to WAV, FLAC, Ogg FLAC, Opus, AIFF, CAF, AAC or ALAC, or encode a video file's audio again while copying its video unchanged: resample, remix and change the sample format.

Usage:
  egami-video audio <inputs>... [options]

Arguments:
  <inputs>  Media files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                   Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output (with --format).
  -f, --format <container>              The output container by name or extension (mkv, webm, mp4, m4a, avi, ivf, y4m, wav, flac, ogg, aiff, caf, ac3), when -o's extension does not say; always for -o -.
  -t, --track <track>                   Which tracks: v, a, s or d with an optional :index or :language (a:1, s:eng), or a track number as info shows it. Repeat it or separate with commas; all tracks by default.
  -an, --no-audio                       Leave out audio tracks.
  -sn, --no-subtitles                   Leave out subtitle tracks.
  -r, --recursive                       Take every media file in folders given as inputs, at any depth.
  -j, --jobs <count>                    How many files to work on at once; 0 (the default) for one per processor.
  --in-place                            Allow outputs to replace their inputs.
  --fail-fast                           Stop at the first file that fails.
  -c, --codec <flac|pcm|opus|aac|alac>  The audio codec to write: flac, pcm, opus, aac (AAC LC) or alac (Apple Lossless); by default Opus in .opus and WebM, AAC in .aac, .m4a, .mp4 and .mov, PCM in WAV, Wave64, AVI, AIFF and CAF, and FLAC otherwise.
  -ar, --rate <Hz>                      Resample to this many samples per second.
  -ac, --channels <count|layout>        Mix to this many channels or this layout: mono, stereo, 2.1, 3.0, quad, 5.0, 5.1, 5.1(side), 6.1, 7.1 or 7.1.4.
  --sample-format <format>              The samples to store: u8, s16, s24, s32, f32 or f64 (float only with pcm); by default the source's depth.
  --level <0-8>                         FLAC's compression level, from 0 (fastest) to 8 (smallest), 5 by default; ALAC's, 0 (fast) or 1 (the default).
  -b, --bitrate <bits/s>                Opus's or AAC's bitrate for all channels together, such as 96k; 64k a channel by default.
  -q, --quality <1-5>                   AAC's variable-bit-rate quality, 1 (smallest) to 5 (best), instead of a --bitrate: about 50, 80, 112, 170 and 235 kbit/s for stereo music.
  -vn, --no-video                       Leave out video tracks, keeping only audio (and subtitles) in a Matroska or MP4 output.
  --gain <dB>                           Change the level by this many decibels, such as -3 or 6.
  --fade-in <time>                      Fade the sound in over this long from its start, such as 2 or 500ms.
  --fade-out <time>                     Fade the sound out over this long to its end.
  --tempo <factor>                      Play the sound faster or slower, from 0.25 to 4, keeping the pitch.
  --normalize <target>                  Bring the loudness to a target in two passes: ebu (-23 LUFS), atsc (-24), streaming (-14), podcast (-16) or a number of LUFS.
  --trim-silence                        Cut the silence at the start and the end (audio files only: it would put the sound out of step with video).
  --af <filters>                        Audio filters in ffmpeg's -af syntax: volume, afade, atempo, adelay, apad, atrim, asetpts, highpass, lowpass, bandpass, bandreject, allpass, equalizer, bass, lowshelf, treble, highshelf, acompressor, agate, alimiter, loudnorm, silenceremove.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## join

```text
Description:
  Join clips of any size, frame rate and audio into one, fitted to one canvas, with an optional transition between them; everything is encoded again. For clips that already match, concat copies without decoding.

Usage:
  egami-video join <inputs>... [options]

Arguments:
  <inputs>  The clips, in order.

Options:
  --transition <kind:time>              The transition between clips, as kind:duration, such as dissolve:1s or wipeleft:0.5; kinds: fade, fadeblack, fadewhite, dissolve, wipeleft, wiperight, wipeup, wipedown, slideleft, slideright, slideup, slidedown, circleopen, circleclose, clock, zoom, pixelize, blur. A cut by default.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## fade

```text
Description:
  Fade a clip in from a colour and out to it, picture and sound together; like ffmpeg's fade and afade.

Usage:
  egami-video fade <input> [options]

Arguments:
  <input>  The clip.

Options:
  --in <time>                           Fade in from the colour over this long at the start, such as 1s.
  --out <time>                          Fade out to the colour over this long at the end.
  --color <color>                       The colour, as a name or hex such as #000000. Default black.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## overlay

```text
Description:
  Draw one clip over another, such as a logo or a keyed presenter, with an opacity and a time window; like ffmpeg's overlay (with chromakey and despill for --key).

Usage:
  egami-video overlay <main> <over> [options]

Arguments:
  <main>  The clip underneath, or a still image's video.
  <over>  The clip drawn over it.

Options:
  --at <x,y>                            Where the top-left corner goes, as x,y in pixels, or right-N,top-N and the like from the edges (left, right, top, bottom, center). Centred by default.
  --scale <factor>                      The overlay's size as a factor of its own. Default 1.
  --key <color>                         Chroma key the overlay: auto (the screen colour read from its first frame), green, blue or a hex colour such as #00b140.
  --similarity <0-1>                    With --key: how close to the colour is keyed out, from 0 to 1. Default 0.05.
  --blend <0-1>                         With --key: the soft edge beyond --similarity, from 0 to 1. Default 0.35.
  --despill <0-1>                       With --key: how much of the screen's colour to take out of the edges, from 0 to 1. Default 0.5.
  --from <time>                         When the layer appears, in the main clip's time: seconds or [HH:]MM:SS[.mmm]. Default the start.
  --to <time>                           When it disappears. Default when its clip ends.
  --opacity <0-1>                       Its opacity, from 0 to 1. Default 1.
  --fade-in <time>                      Fade it in over this long.
  --fade-out <time>                     Fade it out over this long.
  --hold                                Keep showing its last frame until --to or the end, when its clip is shorter.
  --mute                                Leave out its audio.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## pip

```text
Description:
  Show a second clip small in a corner of the first (picture-in-picture), with a time window and fades.

Usage:
  egami-video pip <main> <inset> [options]

Arguments:
  <main>   The main clip.
  <inset>  The clip shown small in a corner.

Options:
  --corner <corner>                     The corner: top-left, top-right, bottom-left or bottom-right (the default).
  --scale <fraction>                    The inset's width as a fraction of the canvas. Default 0.3.
  --margin <pixels>                     The space to the canvas edges in pixels. Default 16.
  --from <time>                         When the layer appears, in the main clip's time: seconds or [HH:]MM:SS[.mmm]. Default the start.
  --to <time>                           When it disappears. Default when its clip ends.
  --opacity <0-1>                       Its opacity, from 0 to 1. Default 1.
  --fade-in <time>                      Fade it in over this long.
  --fade-out <time>                     Fade it out over this long.
  --hold                                Keep showing its last frame until --to or the end, when its clip is shorter.
  --mute                                Leave out its audio.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## stack

```text
Description:
  Show clips side by side, one above the other, or in a grid; like ffmpeg's hstack, vstack and xstack.

Usage:
  egami-video stack <inputs>... [options]

Arguments:
  <inputs>  The clips, in order.

Options:
  --vertical                            One above the other, like vstack, instead of side by side.
  --grid <CxR>                          A grid of columns by rows, such as 2x2, filled row by row.
  --gap <pixels>                        The gap between clips in pixels. Default 0.
  --shortest                            End with the shortest clip instead of the longest.
  --mix-audio                           Mix every clip's audio instead of keeping the first clip's.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## speed

```text
Description:
  Play a clip faster or slower: the picture takes the nearest frames, and the sound keeps its pitch; like ffmpeg's setpts with atempo.

Usage:
  egami-video speed <input> <factor> [options]

Arguments:
  <input>   The clip.
  <factor>  How much faster, from 0.1 to 10: 2 is twice as fast, 0.5 half as fast.

Options:
  --pitch                               Let the sound's pitch follow the speed, like a tape, instead of keeping it.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## reverse

```text
Description:
  Play a clip backwards, picture and sound, holding only one keyframe interval at a time; like ffmpeg's reverse and areverse, which hold the whole clip.

Usage:
  egami-video reverse <input> [options]

Arguments:
  <input>  The clip.

Options:
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## loop

```text
Description:
  Play a clip several times in a row; like ffmpeg's loop and aloop.

Usage:
  egami-video loop <input> [options]

Arguments:
  <input>  The clip.

Options:
  --count <times>                       How many times it plays in all. Default 2. [default: 2]
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## freeze

```text
Description:
  Hold one frame of a clip still for a while, with silence, then go on; --at end holds the last frame, like ffmpeg's tpad.

Usage:
  egami-video freeze <input> [options]

Arguments:
  <input>  The clip.

Options:
  --at <time>                           The time of the frame to freeze, or end for the last one.
  --for <time>                          How long it stays, such as 2s. Default 1s.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## slideshow

```text
Description:
  Make a video of images shown one after another, with transitions and an optional pan and zoom; like ffmpeg's loop=1, zoompan and xfade, but with sub-pixel motion.

Usage:
  egami-video slideshow <images>... [options]

Arguments:
  <images>  The images, in order (files or globs, sorted by name).

Options:
  --each <time>                         How long each image shows, its transitions included. Default 4s.
  --transition <kind:time>              The transition between images, as kind:duration; fade:0.5 by default, cut for none.
  --pan-zoom                            Slowly pan and zoom each image (Ken Burns).
  --seed <number>                       The seed the pan and zoom directions come from. Default 1. [default: 1]
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## stabilize

```text
Description:
  Take the shake out of a clip in two passes: measure the camera's motion (corners tracked with Lucas-Kanade, a RANSAC fit), smooth its path with a Gaussian, and warp each frame onto it; like ffmpeg's vidstabdetect and vidstabtransform.

Usage:
  egami-video stabilize <input> [options]

Arguments:
  <input>  The shaky clip.

Options:
  --smoothing <frames>                  How many frames either way the camera path is smoothed over: more keeps only slow intended motion. Default 15.
  --edges <mode>                        What fills the edges a correction uncovers: zoom (the default, the least zoom that hides them), black or blur.
  --zoom <auto|none>                    auto (the default) zooms to hide the edges, the same as --edges zoom; none keeps the size and fills them with black.
  --motion <file.json>                  Use a camera motion saved by --save-motion instead of measuring it again.
  --save-motion <file.json>             Write the measured camera motion (pass 1) to a JSON file; with no -o, only that.
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## edit

```text
Description:
  Render an edit file: clips on a track with transitions, layers over it and effects with time windows. Every other editing command writes one with --save-edit.

Usage:
  egami-video edit <file> [options]

Arguments:
  <file>  The edit file: JSON as --save-edit writes it, with effects as egami run steps such as "blur 8".

Options:
  -o, --output <path>                   The file to write; its extension names the container (webm, mkv, mp4, avi).
  --size <WxH>                          The canvas size, such as 1920x1080. Default the first clip's.
  --rate <fps>                          The frame rate, such as 30 or 30000/1001. Default the first clip's.
  --fit <mode>                          How clips of another size fit the canvas: contain (the default, with bars), cover (cropped), stretch or none.
  --background <color>                  The colour behind clips that do not cover the canvas. Default black.
  -c, --codec <codec>                   The video codec: vp9 (the default for webm), vp8, av1, ffv1, qtrle, png, mjpeg (the default otherwise) or raw.
  --quality <0-100>                     Quality from 0 to 100.
  -an, --no-audio                       Write no audio track.
  --smart                               Copy the untouched parts of clips instead of encoding them again (smart render), where the source matches the canvas and the encoder's stream.
  --save-edit <file.json>               Also write the edit as a JSON file that 'egami-video edit' renders; with no -o, write only the file.
  --deinterlace <adaptive|bob>          Deinterlace the frames the decoder or container flags as interlaced: adaptive (the default) keeps the still parts sharp and guesses the moving ones, bob makes each frame from one field alone.
  --deinterlace-rate <frame|field>      With --deinterlace: frame (the default) gives one frame per frame, field one per field, doubling the frame rate (50i becomes 50p).
  --deinterlace-frames <flagged|all>    With --deinterlace: flagged (the default) deinterlaces the frames flagged as interlaced, all every frame, for sources that flag none.
  --field-order <tff|bff>               With --deinterlace: the field order to use, tff (top field first) or bff, instead of what the frames and the track say.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## formats

```text
Description:
  List the containers and codecs egami-video reads and writes, like ffmpeg -formats and -codecs.

Usage:
  egami-video formats [options]

Options:
  --json                                Write JSON instead of text.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## hwprobe

```text
Description:
  List the GPUs whose video engines Egami.Video.Hardware can use, with the codecs, profiles and limits of each.

Usage:
  egami-video hwprobe [options]

Options:
  --json                                Write JSON instead of text.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```

## ffmpeg

```text
Description:
  Run an ffmpeg command line with egami-video: 'egami-video ffmpeg -i in.avi -c copy out.mkv'. --explain prints the native command instead. Takes -i, -f, -y, -n, -ss, -to, -t, -itsoffset, -framerate, -map, -c, -codec, -c:v, -c:a, -c:s, -vcodec, -acodec, -scodec, -an, -vn, -sn, -dn, -r, -s, -frames:v, -vframes, -q:v, -qscale:v, -ar, -ac, -sample_fmt, -metadata, -map_metadata, -map_chapters, -vf, -filter:v, -af, -filter:a, -lavfi, -filter_complex (psnr, ssim, showwavespic, showspectrumpic, and the editing filters), -loop 1 on an image, -segment_time, -segment_times, -f hls with -hls_time, -hls_list_size, -hls_playlist_type, -hls_flags (delete_segments, single_file, iframes_only, program_date_time, independent_segments), -hls_key_info_file, -hls_enc, -hls_segment_type fmp4 and -master_pl_name, and a ladder with -var_stream_map, -s:v:N and -b:v:N (VP9 or AV1), -update, -progress, -stats, -nostats, -stats_period, -hide_banner, -loglevel, -v, -nostdin, %d patterns and pipe:; filters scale, crop, pad, transpose, hflip, vflip, fps, thumbnail, select (scene), tile; subtitles and ass (burn-in, with filename, original_size, fontsdir, charenc, stream_index and force_style); -filter_complex "[0:v][0:s]overlay" (or [1:s] for a second input) to burn a subtitle stream in; to -f null the detection filters blackdetect, freezedetect, cropdetect, idet, signalstats, blurdetect, blockdetect, silencedetect, volumedetect, astats and ebur128; the audio filters volume, afade, atempo, adelay, apad, atrim, asetpts, highpass, lowpass, bandpass, bandreject, allpass, equalizer, bass, lowshelf, treble, highshelf, acompressor, agate, alimiter, loudnorm, silenceremove in -af; the editing filters fade, setpts (a constant factor), reverse, loop, tpad (clone), fps, scale, xfade, concat, overlay, hstack, vstack, xstack (grid), zoompan, chromakey, colorkey, despill, hflip and vflip (with enable), subtitles and ass, deshake, vidstabdetect and vidstabtransform; audio afade, acrossfade, amix, atempo, volume, areverse and aloop, with enable='between(t,a,b)', rendered as one edit; -f lavfi sources testsrc, testsrc2, smptebars, smptehdbars, color, sine, anullsrc and anoisesrc; anything else stops with exit code 2.

Usage:
  egami-video ffmpeg [<arguments>...] [options] [[--] <additional arguments>...]]

Arguments:
  <arguments>  ffmpeg's arguments, as ffmpeg takes them.

Options:
  --explain                             Print the egami-video command the line stands for, and stop.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.

Additional Arguments:
  Arguments passed to the application that is being run.
```

## ffprobe

```text
Description:
  Run an ffprobe command line with egami-video: 'egami-video ffprobe -of json -show_streams in.mkv'. --explain prints the native command instead. Takes -i, -show_streams, -show_format, -show_packets, -show_frames, -show_chapters, -select_streams, -show_entries, -of, -print_format, -output_format (json, csv, compact, default, flat, xml), -v, -loglevel, -hide_banner, -pretty; anything else stops with exit code 2.

Usage:
  egami-video ffprobe [<arguments>...] [options] [[--] <additional arguments>...]]

Arguments:
  <arguments>  ffprobe's arguments, as ffprobe takes them.

Options:
  --explain                             Print the egami-video command the line stands for, and stop.
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.

Additional Arguments:
  Arguments passed to the application that is being run.
```

## mcp

```text
Description:
  Serve egami-video's commands as tools to an AI assistant over the Model Context Protocol, on standard input and output. Tools read and write only inside the folders the assistant opened and those given with --allow, and never replace an input unless asked.

Usage:
  egami-video mcp [options]

Options:
  --allow <folder>                      A folder the tools may read and write, besides the folders the assistant opened; give it once per folder. With neither, the working folder.
  --max-inputs <count>                  The most files one tool call may take; 1000 by default. [default: 1000]
  --variant <index|720p|max-bandwidth>  Which variant of an HLS multivariant playlist to read: its index as info lists it (0, 1, ...), a height such as 720p (the best variant no taller), or max-bandwidth (the default).
  --trace <file.json>                   Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
```
