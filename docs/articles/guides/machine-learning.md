# Pixels for machine learning

A model takes a flat array of floats and a shape; a raster holds pixels. `CopyToTensor` turns one into the other, and
`FromTensor` and `FromClassScores` turn a model's output back into a picture. They are part of core Egami and work with any
runtime: you hand the array to ONNX Runtime, ML.NET or anything else.

## A classifier

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#classify)]

`input` is a 1 × 3 × 224 × 224 tensor. Give it to ONNX Runtime with
[`OrtValue.CreateTensorValueFromMemory`](https://onnxruntime.ai/docs/tutorials/csharp/basic_csharp.html), which wraps the
array without a copy, or to ML.NET as a `float[]` column of its
[ONNX transform](https://learn.microsoft.com/en-us/dotnet/api/microsoft.ml.onnxcatalog.applyonnxmodel).

Sizing is an ordinary chain in front of the call: `Cover` is the center crop shown here, `Fit` with `Pad` is the letterbox
below, `Resize` stretches.

## Options

Each value written is `(v × Scale − Mean[c]) / Std[c]`, where `v` is the stored value on the pixel type's own 0 to 1 scale:
an 8-bit value / 255, a 16-bit one / 65535, a float as it is, not clamped. `Mean` and `Std` are in the order of the channels.

| Preset | Channels | Values | Models |
| --- | --- | --- | --- |
| `Default` | RGB | 0 to 1 | YOLO, many upscalers |
| `ImageNet` | RGB | mean 0.485, 0.456, 0.406, std 0.229, 0.224, 0.225 | most ImageNet-trained PyTorch exports |
| `Clip` | RGB | CLIP's mean and std | CLIP image encoders |
| `MinusOneToOne` | RGB | -1 to 1 | Inception, MobileNet, many TensorFlow exports |
| `Caffe` | BGR | 0 to 255 minus 103.94, 116.78, 123.68 | Caffe and older OpenCV DNN models |

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#options)]

The layout is `Chw`, a plane per channel, as PyTorch and most ONNX models take it, or `Hwc`, interleaved, as TensorFlow
does:

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#layouts)]

- `Rgb`, `Bgr` and `Gray` drop alpha; `Rgba` and `Bgra` keep it, and premultiplied pixels are unpremultiplied first.
- A gray picture asked for color repeats its gray value. Gray from color is 0.299 R + 0.587 G + 0.114 B (BT.601), as Pillow,
  torchvision and OpenCV compute it.
- The destination must be exactly `LengthFor(width, height)` long; a wrong size throws with the expected shape, before
  inference. With a bigger buffer, pass a slice of it.
- `CopyToTensor(Span<Half>, …)` writes 16-bit floats for half-precision models:

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#half)]

## A detector with a letterbox

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#letterbox)]

## A batch

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#batch)]

One picture can also go into a slice of a batch buffer, so a batch can fill as frames arrive, for example from Egami.Video.

## Back to pictures

`FromTensor` runs the formula backwards, `v = (x × Std + Mean) / Scale`, and then converts as the pixel type converts:
integer types clamp and round, float types keep the value. The options that made a model's input give back the same 8-bit
pixels. One channel makes a gray picture, three an opaque one.

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#upscale)]

`FromClassScores` takes the best class of each pixel, the lowest class winning a tie, as NumPy's argmax does:

[!code-csharp[](../../../tests/Egami.DocSamples/Tensors.cs#segment)]

## Color

The stored values go out as they are, as Pillow, torchvision and OpenCV pass them, with no color conversion. Models are
trained on sRGB pictures, so convert a Display P3 or Adobe RGB photo first, with `ReaderOptions.ConvertColorTo` while
loading or the `ConvertColor` operation after ([Color management](color-management.md)).
