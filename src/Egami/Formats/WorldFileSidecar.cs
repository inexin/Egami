using Egami.Metadata;

namespace Egami.Formats;

/// <summary>Applies <see cref="ReaderOptions.ReadWorldFile"/> and <see cref="WriterOptions.WriteWorldFile"/> around loads and saves by path.</summary>
internal static class WorldFileSidecar
{
    /// <summary>Gives <paramref name="raster"/> the reference of the world file beside <paramref name="path"/>, when asked and it has none; disposes it on error.</summary>
    public static T Attach<T>(string path, T raster, EgamiContext? context, ReaderOptions? options)
        where T : Raster
    {
        try
        {
            Attach(path, raster.Metadata, context, options);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    /// <summary>Gives each page without a reference the world file's.</summary>
    public static RasterList AttachAll(string path, RasterList rasters, EgamiContext? context, ReaderOptions? options)
    {
        try
        {
            foreach (Raster raster in rasters)
            {
                Attach(path, raster.Metadata, context, options);
            }

            return rasters;
        }
        catch
        {
            rasters.Dispose();
            throw;
        }
    }

    /// <summary>Returns <paramref name="info"/> with the world file's reference when asked and it has none.</summary>
    public static RasterInfo Attach(string path, RasterInfo info, EgamiContext? context, ReaderOptions? options)
    {
        if (options?.ReadWorldFile != true || info.GeoReference is not null)
        {
            return info;
        }

        RasterMetadata scratch = new();
        Attach(path, scratch, context, options);
        return scratch.GeoReference is null ? info : info with { GeoReference = scratch.GeoReference };
    }

    /// <summary>Writes the world file beside <paramref name="path"/> when asked and the metadata has a transform to write.</summary>
    public static void Write(string path, RasterMetadata metadata, WriterOptions? options)
    {
        if (options is not { WriteWorldFile: true, StripMetadata: false } || metadata.GeoReference is not GeoReference geo
            || WorldFile.FromGeoReference(geo) is not WorldFile world)
        {
            return;
        }

        world.Write(WorldFile.SidecarPath(path));
    }

    internal static void Attach(string path, RasterMetadata metadata, EgamiContext? context, ReaderOptions? options)
    {
        if (options?.ReadWorldFile != true || metadata.GeoReference is not null || WorldFile.FindSidecar(path) is not string sidecar)
        {
            return;
        }

        context ??= EgamiContext.Default;
        try
        {
            metadata.GeoReference = GeoReference.FromWorldFile(WorldFile.Read(sidecar, context.Limits));
            if (metadata.LoadedFrom is var (map, stored))
            {
                Operations.Geometry.GeoUpkeep.Apply(metadata, map, stored);
            }
        }
        catch (CorruptDataException e) when (options.Recovery != RecoveryMode.Strict)
        {
            string message = $"The world file {Path.GetFileName(sidecar)} was skipped: {e.Message}";
            metadata.WarningList.Add("WorldFile.Damaged", message);
            DiagnosticReporter? diagnostics = null;
            context.Emit(ref diagnostics, DiagnosticLevel.Warning, "WorldFile.Damaged", $"{message}");
            diagnostics?.Complete();
        }
    }
}
