# Shared frame threading

Internal C# source for decoding several pictures of a video stream at once, compiled as linked source into each package that
needs it (today Egami.Video.H264; Egami.Heic, Egami and Egami.Video are planned to follow). The idea is the one FFmpeg and
dav1d document for their frame threads: a picture is parsed on the caller's thread, then decoded on a worker while the next
pictures are parsed, and a worker that reads a reference picture first waits until that picture's rows it reads are final.
Only that documented idea is used; no code of either was read.

| File | What it holds |
| --- | --- |
| `FrameProgress.cs` | How many rows of a picture are final, in one lane (a frame) or two (the fields of an interlaced frame); readers wait for rows, and a failed worker releases them all |
| `FrameWorkers.cs` | `FrameWork`, a picture's work, and `FrameWorkers`, the threads that run it in decode order |
| `FrameOutputQueue.cs` | Pictures in output order that leave only once decoded |

Rules for the folder:

- Everything is `internal`, in the namespace `Egami.FrameThreads`. A package compiles the folder with
  `<Compile Include="..\Shared\FrameThreads\*.cs" Link="Shared\FrameThreads\%(Filename)%(Extension)" />`.
- No public type: a codec's frame threads show only through `EgamiContext.MaxParallelism` and `VideoDecoderOptions.LowDelay`.
- The codec decides what a row is, what is final (after deblocking and border filling), how many pictures are in flight, and
  how its errors reach the caller. Work starts in decode order and waits only for older work, so it cannot deadlock.
