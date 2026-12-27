// Translated from HarfBuzz's hb-ot-layout.cc (MIT); see THIRD-PARTY-NOTICES.md.
using Egami.Fonts.Tables;

namespace Egami.Fonts.Shaping;

/// <summary>Fonts whose GDEF table is known to be wrong (a letter or punctuation mark classed as a mark, which would lose its
/// width), told apart by the lengths of their GDEF, GSUB and GPOS tables, as HarfBuzz does (OT::GDEF::is_blocklisted). Their
/// GDEF table is not used.</summary>
internal static class GdefBlocklist
{
    public static bool Holds(Typeface face) => Holds(Length(face, Tags.Gdef), Length(face, Tags.Gsub), Length(face, Tags.Gpos));

    private static int Length(Typeface face, FontTag tag) => face.TryGetTable(tag, out ReadOnlyMemory<byte> data) ? data.Length : 0;

    private static bool Holds(int gdef, int gsub, int gpos) => (gdef, gsub, gpos) is
        (442, 2874, 42038) // Windows 7 timesi.ttf
        or (430, 2874, 40662) // Windows 7 timesbi.ttf
        or (442, 2874, 39116) // Windows 7 timesi.ttf
        or (430, 2874, 39374) // Windows 7 timesbi.ttf
        or (490, 3046, 41638) // OS X 10.11.3 Times New Roman Italic.ttf
        or (478, 3046, 41902) // OS X 10.11.3 Times New Roman Bold Italic.ttf
        or (898, 12554, 46470) // tahoma.ttf from Windows 8
        or (910, 12566, 47732) // tahomabd.ttf from Windows 8
        or (928, 23298, 59332) // tahoma.ttf from Windows 8.1
        or (940, 23310, 60732) // tahomabd.ttf from Windows 8.1
        or (964, 23836, 60072) // tahoma.ttf v6.04 from Windows 8.1 x64
        or (976, 23832, 61456) // tahomabd.ttf v6.04 from Windows 8.1 x64
        or (994, 24474, 60336) // tahoma.ttf from Windows 10
        or (1006, 24470, 61740) // tahomabd.ttf from Windows 10
        or (1006, 24576, 61346) // tahoma.ttf v6.91 from Windows 10 x64
        or (1018, 24572, 62828) // tahomabd.ttf v6.91 from Windows 10 x64
        or (1006, 24576, 61352) // tahoma.ttf from Windows 10 AU
        or (1018, 24572, 62834) // tahomabd.ttf from Windows 10 AU
        or (832, 7324, 47162) // Tahoma.ttf from Mac OS X 10.9
        or (844, 7302, 45474) // Tahoma Bold.ttf from Mac OS X 10.9
        or (180, 13054, 7254) // himalaya.ttf from Windows 7
        or (192, 12638, 7254) // himalaya.ttf from Windows 8
        or (192, 12690, 7254) // himalaya.ttf from Windows 8.1
        or (188, 248, 3852) // cantarell-fonts-0.0.21/otf/Cantarell-Regular.otf; cantarell-fonts-0.0.21/otf/Cantarell-Oblique.otf
        or (188, 264, 3426) // cantarell-fonts-0.0.21/otf/Cantarell-Bold.otf; cantarell-fonts-0.0.21/otf/Cantarell-Bold-Oblique.otf
        or (1058, 47032, 11818) // padauk-2.80/Padauk.ttf RHEL 7.2
        or (1046, 47030, 12600) // padauk-2.80/Padauk-Bold.ttf RHEL 7.2
        or (1058, 71796, 16770) // padauk-2.80/Padauk.ttf Ubuntu 16.04
        or (1046, 71790, 17862) // padauk-2.80/Padauk-Bold.ttf Ubuntu 16.04
        or (1046, 71788, 17112) // padauk-2.80/Padauk-book.ttf
        or (1058, 71794, 17514) // padauk-2.80/Padauk-bookbold.ttf
        or (1330, 109904, 57938) // padauk-3.0/Padauk-book.ttf
        or (1330, 109904, 58972) // padauk-3.0/Padauk-bookbold.ttf
        or (1004, 59092, 14836) // Padauk.ttf
        or (588, 5078, 14418) // Courier New.ttf from macOS 15
        or (588, 5078, 14238) // Courier New Bold.ttf from macOS 15
        or (894, 17162, 33960) // cour.ttf from Windows 10
        or (894, 17154, 34472) // courbd.ttf from Windows 10
        or (816, 7868, 17052) // cour.ttf from Windows 8.1
        or (816, 7868, 17138); // courbd.ttf from Windows 8.1
}
