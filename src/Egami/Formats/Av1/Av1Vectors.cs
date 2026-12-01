using System.Runtime.Intrinsics.X86;

namespace Egami.Formats.Av1;

/// <summary>
/// Which vector width the AV1 decoder's kernels take: AVX2 where the machine has it, else 128-bit vectors. Tests turn AVX2 off
/// to check the 128-bit forms, which Arm64 and x86 without AVX2 take, on a machine that has it.
/// </summary>
internal static class Av1Vectors
{
    /// <summary>Whether AVX2 is used where the machine has it.</summary>
    internal static bool UseAvx2 { get; set; } = true;

    /// <summary>Whether the AVX2 forms run.</summary>
    internal static bool Wide => Avx2.IsSupported && UseAvx2;
}
