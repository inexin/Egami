# Map images

A map image knows where it lies on the Earth: an elevation model, an aerial photo, a scanned map or a satellite scene. Egami
reads that placement from GeoTIFF tags and from world files, keeps it through the edits that keep the pixels' places, converts
between pixels, map coordinates and latitude and longitude, and writes it back. The [TIFF page](../formats/tiff.md#geotiff) is
the reference for every type and option; this guide is about using them.

## What a map image holds

`RasterMetadata.GeoReference` holds the placement, and `Raster.Probe` gives the same `GeoReference` in `RasterInfo` without
decoding a pixel. It has three parts:

- The coordinate reference system (CRS), `GeoReference.Crs`: whether the map is projected (metres east and north) or geographic
  (longitude and latitude), and the EPSG codes that name it, such as 32633 for WGS 84 / UTM zone 33N. Egami keeps every code and
  GeoKey as the file has it, but has no EPSG database of its own.
- The map from pixels to the CRS's model coordinates: a `GeoTransform` of six numbers, or ground control points
  (`GeoTiePoint`s) that tie a few pixels to places.
- GDAL's extras: the no-data value (`NoData`) and GDAL's metadata items (`GdalMetadata`), such as band statistics, scale,
  offset and unit.

A GeoTIFF holds all three. A world file (scan.tfw, photo.jgw, map.pgw) holds only the six numbers, so whoever reads it must know
the CRS from elsewhere.

## Pixels, map coordinates and latitude and longitude

Pixel coordinates count from the image's top-left corner, as GDAL counts them: pixel (i, j) covers (i, j) to (i + 1, j + 1), so
its centre is (i + 0.5, j + 0.5). `PixelToModel` and `ModelToPixel` convert either way and apply a PixelIsPoint raster's half
pixel for you, and `ModelBounds` gives the extent. Ground control points without a transform are fitted by least squares.

`ToLatLong` and `FromLatLong` convert model coordinates to and from latitude and longitude for WGS 84 (EPSG:4326), Web Mercator
(3857), WGS 84 UTM and ETRS89 UTM, with no datum shift. For any other CRS they return `null`; convert model coordinates with a
projection library of your choice there. `SupportsLatLong` says which case you have.

## Editing map images

Crops, pads, resizes, flips, quarter turns and reduced or region loads keep every pixel where it lies: the transform changes
with the pixels, so a cut-out still lies on the same ground. A free-angle rotation, a skew or a warp cannot be followed, so the
placement is dropped and the chain reports `Operation.GeoReferenceDropped` ([Diagnostics](../diagnostics.md)). Color, tone and
filter operations leave it alone, though they change pixel values: an elevation model is no longer an elevation model after
`AutoLevel`.

## Saving

TIFF is the one format that keeps the placement in the file. Saving to any other format drops it with `Save.MetadataDropped`,
unless `WriterOptions.WriteWorldFile` writes a world file beside the image; saving a north-up raster to TIFF writes a tie point
and pixel scale, and a turned or mirrored one a ModelTransformation. A load and save that changes nothing gives back the same
tags, byte for byte. `TiffWriterOptions.CloudOptimized` writes a Cloud Optimized GeoTIFF, with overviews, for map servers and
web maps that read byte ranges over HTTP.

## From the command line

`egami info` shows where a map image lies, from the header alone: the CRS, raster space, transform or ground control points,
the model bounds, the latitude and longitude of the corners when the CRS is built in, the no-data value and how many GDAL items
there are. `egami metadata show` also lists every GeoKey, ground control point and GDAL item.

```sh
egami info dem.tif
egami info "tiles/*.tif" --json
egami metadata show dem.tif
```

```text
dem.tif: TIFF 256x256, gray 16-bit, metadata
  geo            projected EPSG:32633, pixel is area, GeoTIFF 1.0, 3 keys
  geo transform  origin 500000, 6600000; pixel 30 x -30
  geo bounds     x 500000 to 507680, y 6592320 to 6600000
  lat/long       upper-left (59.538349, 15.000000), lower-right (59.469313, 15.135525)
```

With `--json`, each file has a `geo` object (`null` when there is none): `modelType`, `rasterSpace`, the `crs` codes,
citations and units, the stored `transform`, `geoTransform` (GDAL's six numbers in GDAL's order, counted from the top-left
corner as `gdalinfo -json` gives them), `fitted`, `tiePoints`, `bounds`, `corners` (latitude and longitude of the four corners
and the centre, or `null`), `noData` (a number, or `"nan"`, `"inf"` or `"-inf"`), `keyCount` and `gdalMetadataCount`.
`metadata show --json` adds `keys` and `gdalMetadata`. The MCP server's `info` and `metadata_show` tools give the same JSON.

## Recipes

### Find the value under a GPS position

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-value-at-place)]

### Show where an image's corners lie

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-corners)]

### Cut out an area given in map coordinates

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-cut-area)]

### Make a web preview with a world file

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-web-preview)]

### Turn a scanned map with a world file into a GeoTIFF

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-scan-world-file)]

### Save a Cloud Optimized GeoTIFF

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-cog)]

The file has overviews and GDAL's COG layout, so a map server or a browser library reads any area at any zoom over HTTP; see
[Cloud Optimized GeoTIFF](../formats/tiff.md#cloud-optimized-geotiff). An elevation model's no-data value stays out of its
overviews: the edges of the valid area keep their heights at every zoom, and an area with no data stays no data. A large image's
compressed tiles move to a temporary file past 256 MB, deleted when the save ends; `ParallelCompression` makes the overviews on
several threads too.
