using System.Text.Json;

namespace Egami.VectorFormats.Lottie;

internal sealed partial class Reader
{
    /// <summary>A layer with more effects than this keeps the first.</summary>
    private const int MaxEffects = 32;

    // After Effects numbers the settings of its levels effect up to 39.
    private const int MaxSettings = 48;

    private Effect[] ReadEffects(JsonElement layer)
    {
        List<Effect> effects = [];
        foreach (JsonElement item in Items(layer, "ef"))
        {
            if (Number(item, "en", 1) == 0)
            {
                continue;
            }

            string name = Text(item, "mn") ?? "";
            int type = (int)Number(item, "ty", -1);
            EffectKind? kind = name switch
            {
                "ADBE Fill" => EffectKind.Fill,
                "ADBE Tint" => EffectKind.Tint,
                "ADBE Tritone" => EffectKind.Tritone,
                "ADBE Stroke" => EffectKind.Stroke,
                "ADBE Drop Shadow" => EffectKind.DropShadow,
                "ADBE Gaussian Blur 2" => EffectKind.Blur,
                "ADBE Easy Levels2" => EffectKind.Levels,
                "ADBE Pro Levels2" => EffectKind.ProLevels,
                "ADBE Radial Wipe" => EffectKind.RadialWipe,
                "ADBE Geometry2" => EffectKind.Transform,

                // Older exporters give the kind's number only.
                "" => type switch
                {
                    20 => EffectKind.Tint,
                    21 => EffectKind.Fill,
                    22 => EffectKind.Stroke,
                    23 => EffectKind.Tritone,
                    24 => EffectKind.ProLevels,
                    25 => EffectKind.DropShadow,
                    26 => EffectKind.RadialWipe,
                    29 => EffectKind.Blur,
                    35 => EffectKind.Transform,
                    _ => null,
                },
                _ => null,
            };

            if (kind is not EffectKind known)
            {
                // Sliders and the like only hold values for expressions, and draw nothing.
                if (!(type == 5 && (name.EndsWith(" Control", StringComparison.Ordinal) || name.StartsWith("Pseudo/", StringComparison.OrdinalIgnoreCase))))
                {
                    _report.Warn("Lottie.Unsupported", "An effect of a kind that is not drawn was left out.");
                }

                continue;
            }

            if (effects.Count == MaxEffects)
            {
                _report.Warn("Lottie.Unsupported", "A layer has more than 32 effects; the rest were left out.");
                break;
            }

            List<Animatable?> values = [];
            if (item.TryGetProperty("ef", out JsonElement settings) && settings.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement setting in settings.EnumerateArray().Take(MaxSettings))
                {
                    values.Add(setting.ValueKind == JsonValueKind.Object && setting.TryGetProperty("v", out JsonElement value)
                        && value.ValueKind == JsonValueKind.Object ? ReadProperty(value) : null);
                }
            }

            Effect effect = new(known, [.. values]);
            if (known == EffectKind.Blur && effect.Number(2, 0) != 0)
            {
                _report.Warn("Lottie.Unsupported", "A blur's repeat edge pixels setting is not applied.");
            }

            effects.Add(effect);
        }

        return [.. effects];
    }

    private AnimatablePath[] ReadMaskShapes(JsonElement layer)
        => [.. Items(layer, "masksProperties").Take(1000).Select(mask => mask.TryGetProperty("pt", out JsonElement shape) ? ReadPath(shape, null) : new AnimatablePath(BezierShape.Empty))];
}
