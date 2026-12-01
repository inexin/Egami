"""Reads every PNG in a folder with zxing-cpp and prints one JSON object per image: name, format and text.

Run by tools/make-barcode-references.py inside egami-barcoderef. Add-ons of EAN and UPC are read too and joined to the main
digits with a space.
"""
import json
import os
import subprocess
import sys

import zxingcpp
from PIL import Image


def main():
    folder = sys.argv[1]
    for file in sorted(os.listdir(folder)):
        if not file.endswith(".png"):
            continue
        image = Image.open(os.path.join(folder, file)).convert("L")
        results = zxingcpp.read_barcodes(image, ean_add_on_symbol=zxingcpp.EanAddOnSymbol.Read, try_rotate=False)
        entry = {"name": file[:-4], "format": None, "text": None, "bytes": None}
        if results:
            result = results[0]
            # GS1 data in its human-readable form with AIs in parentheses; also the bytes it holds as ISO 8859-1, for text that
            # zxing-cpp shows with escapes (control characters).
            raw = bytes(result.bytes).decode("latin-1")
            text = result.text if result.content_type == zxingcpp.ContentType.GS1 or "<" not in result.text else raw
            # zxing-cpp returns UPC-A as a GTIN-13 and UPC-E expanded to one, with any add-on's digits after the main ones.
            main = 8 if result.format == zxingcpp.BarcodeFormat.EAN8 else 13
            if result.format in (zxingcpp.BarcodeFormat.EAN13, zxingcpp.BarcodeFormat.EAN8, zxingcpp.BarcodeFormat.UPCA,
                                 zxingcpp.BarcodeFormat.UPCE) and len(text) > main:
                text = text[:main] + " " + text[main:]
            entry = {"name": file[:-4], "format": result.format.name, "text": text, "bytes": raw}
            # A structured append part: zxing-cpp's sequence index, size and ID, which zxseq reads with the C++ API.
            if result.format in (zxingcpp.BarcodeFormat.QRCode, zxingcpp.BarcodeFormat.PDF417):
                pgm = f"P5 {image.width} {image.height} 255\n".encode("ascii") + image.tobytes()
                fields = subprocess.run(["zxseq"], input=pgm, capture_output=True, check=True).stdout.decode("utf-8").split()
                if fields:
                    entry["sequence"] = [int(fields[0]), int(fields[1]), fields[2]]
        print(json.dumps(entry))


if __name__ == "__main__":
    main()
