// Prints the structured append fields zxing-cpp reads from a binary PGM on stdin: the 0-based index, the count and the ID, one
// per line, tab-separated; nothing when the symbol is not a part. The Python binding does not expose them. Our own program on
// zxing-cpp's public API, built in egami-barcoderef.
#include <ZXing/ReadBarcode.h>

#include <iostream>
#include <iterator>
#include <string>
#include <vector>

int main()
{
    std::string magic;
    int width = 0, height = 0, max = 0;
    std::cin >> magic >> width >> height >> max;
    std::cin.get();
    std::vector<uint8_t> pixels(static_cast<size_t>(width) * height);
    std::cin.read(reinterpret_cast<char*>(pixels.data()), static_cast<std::streamsize>(pixels.size()));
    if (magic != "P5" || !std::cin) {
        return 1;
    }

    ZXing::ReaderOptions options;
    options.setTryRotate(false);
    for (const auto& barcode : ZXing::ReadBarcodes(ZXing::ImageView(pixels.data(), width, height, ZXing::ImageFormat::Lum), options)) {
        if (barcode.sequenceIndex() >= 0) {
            std::cout << barcode.sequenceIndex() << '\t' << barcode.sequenceSize() << '\t' << barcode.sequenceId() << '\n';
        }
        break;
    }

    return 0;
}
