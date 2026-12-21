namespace Egami.ContentCredentials;

/// <summary>The action names the C2PA specification defines (16.4.1.1, table 4), for <see cref="C2paActionEntry"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
/// </example>
public static class C2paActionName
{
    /// <summary>Visible text was inserted into the asset.</summary>
    public const string AddedText = "c2pa.addedText";

    /// <summary>Tone, saturation and the like changed.</summary>
    public const string AdjustedColor = "c2pa.adjustedColor";

    /// <summary>Playback speed of a video or audio track changed.</summary>
    public const string ChangedSpeed = "c2pa.changedSpeed";

    /// <summary>The file format of the asset changed.</summary>
    public const string Converted = "c2pa.converted";

    /// <summary>The asset was first created or generated. Egami writes it itself when you set <see cref="C2paManifestBuilder.DigitalSourceType"/>.</summary>
    public const string Created = "c2pa.created";

    /// <summary>Areas of the content were cropped out.</summary>
    public const string Cropped = "c2pa.cropped";

    /// <summary>Areas of the content were deleted.</summary>
    public const string Deleted = "c2pa.deleted";

    /// <summary>Brushes or an eraser changed the content.</summary>
    public const string Drawing = "c2pa.drawing";

    /// <summary>Audio changed.</summary>
    public const string Dubbed = "c2pa.dubbed";

    /// <summary>A general editorial change to the content.</summary>
    public const string Edited = "c2pa.edited";

    /// <summary>The asset's metadata changed, not its content.</summary>
    public const string EditedMetadata = "c2pa.edited.metadata";

    /// <summary>Noise reduction, sharpening or another non-editorial enhancement.</summary>
    public const string Enhanced = "c2pa.enhanced";

    /// <summary>Filters or styles changed the appearance.</summary>
    public const string Filtered = "c2pa.filtered";

    /// <summary>An audio asset was mastered.</summary>
    public const string Mastered = "c2pa.mastered";

    /// <summary>Audio ingredients were mixed.</summary>
    public const string Mixed = "c2pa.mixed";

    /// <summary>The content was modified in a way that may be editorial or not.</summary>
    public const string Modified = "c2pa.modified";

    /// <summary>An existing asset was opened and became the parent. Egami writes it itself.</summary>
    public const string Opened = "c2pa.opened";

    /// <summary>Direction and position of content changed.</summary>
    public const string Orientation = "c2pa.orientation";

    /// <summary>Components were placed into the asset. Egami writes it for each component ingredient.</summary>
    public const string Placed = "c2pa.placed";

    /// <summary>The asset was released to a wider audience.</summary>
    public const string Published = "c2pa.published";

    /// <summary>An assertion of another manifest was redacted.</summary>
    public const string Redacted = "c2pa.redacted";

    /// <summary>A conversion of packaging without transcoding.</summary>
    public const string Repackaged = "c2pa.repackaged";

    /// <summary>Dimensions, file size or both changed.</summary>
    public const string Resized = "c2pa.resized";

    /// <summary>Dimensions changed and the aspect ratio did not.</summary>
    public const string ResizedProportional = "c2pa.resized.proportional";

    /// <summary>The content was read and assessed, not changed.</summary>
    public const string Reviewed = "c2pa.reviewed";

    /// <summary>One encoding was converted to another.</summary>
    public const string Transcoded = "c2pa.transcoded";

    /// <summary>The language of the content changed.</summary>
    public const string Translated = "c2pa.translated";

    /// <summary>Something happened that the claim generator cannot specify.</summary>
    public const string Unknown = "c2pa.unknown";

    /// <summary>An invisible watermark was inserted and a soft binding describes it.</summary>
    public const string WatermarkedBound = "c2pa.watermarked.bound";

    /// <summary>An invisible watermark was inserted without a soft binding.</summary>
    public const string WatermarkedUnbound = "c2pa.watermarked.unbound";
}

/// <summary>
/// The digital source types of the IPTC vocabulary the C2PA specification names and the two it adds (16.4.1.4.5), for
/// <see cref="C2paManifestBuilder.DigitalSourceType"/> and <see cref="C2paActionEntry.DigitalSourceType"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-created"/>
/// </example>
public static class C2paDigitalSourceType
{
    private const string Iptc = "http://cv.iptc.org/newscodes/digitalsourcetype/";

    /// <summary>Media whose digital content is effectively empty, such as a blank canvas.</summary>
    public const string Empty = "http://c2pa.org/digitalsourcetype/empty";

    /// <summary>Data made by a model trained on sampled content, in a format that is not media (such as CSV).</summary>
    public const string TrainedAlgorithmicData = "http://c2pa.org/digitalsourcetype/trainedAlgorithmicData";

    /// <summary>Captured by a digital camera or other sensor.</summary>
    public const string DigitalCapture = Iptc + "digitalCapture";

    /// <summary>Captured by a camera that computes the image from several exposures or sensors.</summary>
    public const string ComputationalCapture = Iptc + "computationalCapture";

    /// <summary>Digitised from a negative film.</summary>
    public const string NegativeFilm = Iptc + "negativeFilm";

    /// <summary>Digitised from a positive film.</summary>
    public const string PositiveFilm = Iptc + "positiveFilm";

    /// <summary>Digitised from a print.</summary>
    public const string Print = Iptc + "print";

    /// <summary>Edited by a human.</summary>
    public const string HumanEdits = Iptc + "humanEdits";

    /// <summary>Several captures were combined.</summary>
    public const string CompositeCapture = Iptc + "compositeCapture";

    /// <summary>Enhanced by an algorithm that adds no content.</summary>
    public const string AlgorithmicallyEnhanced = Iptc + "algorithmicallyEnhanced";

    /// <summary>Made from data, such as a chart.</summary>
    public const string DataDrivenMedia = Iptc + "dataDrivenMedia";

    /// <summary>Created digitally by a person.</summary>
    public const string DigitalCreation = Iptc + "digitalCreation";

    /// <summary>A recording of a virtual event.</summary>
    public const string VirtualRecording = Iptc + "virtualRecording";

    /// <summary>Several elements were combined.</summary>
    public const string Composite = Iptc + "composite";

    /// <summary>Elements, some of them synthetic, were combined.</summary>
    public const string CompositeSynthetic = Iptc + "compositeSynthetic";

    /// <summary>Elements were combined with media made by a trained model.</summary>
    public const string CompositeWithTrainedAlgorithmicMedia = Iptc + "compositeWithTrainedAlgorithmicMedia";

    /// <summary>Made by a model trained on sampled content, such as a generative AI model.</summary>
    public const string TrainedAlgorithmicMedia = Iptc + "trainedAlgorithmicMedia";

    /// <summary>Made by an algorithm that is not a trained model.</summary>
    public const string AlgorithmicMedia = Iptc + "algorithmicMedia";

    /// <summary>A capture of what a screen shows.</summary>
    public const string ScreenCapture = Iptc + "screenCapture";
}

/// <summary>The human oversight levels of an AI disclosure assertion (C2PA 16.8.2.4), for <see cref="C2paManifestBuilder.AddAiDisclosure"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="assertion-builders"/>
/// </example>
public static class C2paOversightLevel
{
    /// <summary>No person reviewed the model's output.</summary>
    public const string FullyAutonomous = "fully_autonomous";

    /// <summary>A person gave the model prompts or settings but did not approve the output.</summary>
    public const string PromptGuided = "prompt_guided";

    /// <summary>A person reviewed and approved the output before its release.</summary>
    public const string HumanValidated = "human_validated";
}

/// <summary>The uses of an asset a training and data mining assertion talks about, and what it says of them, for <see cref="C2paManifestBuilder.AddTrainingMining"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="assertion-builders"/>
/// </example>
public static class C2paTrainingUse
{
    /// <summary>The use is allowed.</summary>
    public const string Allowed = "allowed";

    /// <summary>The use is not allowed.</summary>
    public const string NotAllowed = "notAllowed";

    /// <summary>The use is allowed under the conditions in the entry's constraint.</summary>
    public const string Constrained = "constrained";

    /// <summary>Training a generative AI model on the asset.</summary>
    public const string AiGenerativeTraining = "cawg.ai_generative_training";

    /// <summary>Using the asset as input to an AI model that infers from it.</summary>
    public const string AiInference = "cawg.ai_inference";

    /// <summary>Training an AI model that is not generative.</summary>
    public const string AiTraining = "cawg.ai_training";

    /// <summary>Mining the asset for data.</summary>
    public const string DataMining = "cawg.data_mining";
}
