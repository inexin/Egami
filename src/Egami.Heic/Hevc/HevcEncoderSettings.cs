namespace Egami.Heic.Hevc;

/// <summary>
/// What <see cref="HevcEncoder"/> codes one picture with: the size, chroma format and bit depth of its planes, the base QP and
/// effort, the colour description for the VUI, and the coding tools the parameter sets switch on.
/// </summary>
internal sealed record HevcEncoderSettings
{
    /// <summary>Gets the picture's width in luma samples (before padding to whole coding blocks).</summary>
    internal required int Width { get; init; }

    /// <summary>Gets the picture's height in luma samples.</summary>
    internal required int Height { get; init; }

    /// <summary>Gets chroma_format_idc: 0 monochrome, 1 4:2:0, 2 4:2:2, 3 4:4:4.</summary>
    internal int ChromaFormat { get; init; } = 1;

    /// <summary>Gets the bit depth of every component: 8, 10 or 12.</summary>
    internal int BitDepth { get; init; } = 8;

    /// <summary>Gets the QP of the slice (0 to 51, more at 10 and 12 bits counted from -QpBdOffset).</summary>
    internal int Qp { get; init; } = 30;

    /// <summary>Gets the effort, 0 (fastest) to 10 (smallest files).</summary>
    internal int Effort { get; init; } = 4;

    /// <summary>Gets whether every coding unit is coded without transform or quantization (cu_transquant_bypass_flag).</summary>
    internal bool Lossless { get; init; }

    /// <summary>Gets colour_primaries for the VUI.</summary>
    internal int ColourPrimaries { get; init; } = 1;

    /// <summary>Gets transfer_characteristics for the VUI.</summary>
    internal int TransferCharacteristics { get; init; } = 13;

    /// <summary>Gets matrix_coeffs for the VUI.</summary>
    internal int MatrixCoefficients { get; init; } = 6;

    /// <summary>Gets video_full_range_flag for the VUI.</summary>
    internal bool FullRange { get; init; } = true;

    /// <summary>Gets pps_cb_qp_offset and pps_cr_qp_offset.</summary>
    internal int ChromaQpOffset { get; init; }

    /// <summary>Gets whether coding units may change the QP (cu_qp_delta_enabled_flag), for the adaptive quantizer.</summary>
    internal bool AdaptiveQp { get; init; }

    /// <summary>Gets the size of a quantization group, log2 (4 to 6), when <see cref="AdaptiveQp"/> is on.</summary>
    internal int QpGroupLog2 { get; init; } = 5;

    /// <summary>
    /// Gets the video encoder's quantizer offsets, or null for the HEIC encoder's adaptive quantizer (the mean over every group).
    /// Applies when <see cref="AdaptiveQp"/> is on.
    /// </summary>
    internal HevcVideoQuantizer? VideoQuantizer { get; init; }

    /// <summary>Gets whether SAO is on (sample_adaptive_offset_enabled_flag and the slice's flags).</summary>
    internal bool Sao { get; init; } = true;

    /// <summary>Gets whether the deblocking filter runs.</summary>
    internal bool Deblocking { get; init; } = true;

    /// <summary>Gets whether sign data hiding is on.</summary>
    internal bool SignHiding { get; init; } = true;

    /// <summary>Gets whether 4x4 blocks may skip the transform (transform_skip_enabled_flag).</summary>
    internal bool TransformSkip { get; init; } = true;

    /// <summary>Gets max_transform_hierarchy_depth_intra.</summary>
    internal int MaxTransformDepth { get; init; } = 2;

    /// <summary>Gets max_transform_hierarchy_depth_inter, or null for <see cref="MaxTransformDepth"/> (a still picture has no inter units).</summary>
    internal int? MaxTransformDepthInter { get; init; }

    /// <summary>Gets amp_enabled_flag: whether inter coding units may have asymmetric prediction units (off for still pictures).</summary>
    internal bool Amp { get; init; }

    /// <summary>Gets sps_temporal_mvp_enabled_flag: whether P and B slices may predict motion vectors from a collocated picture.</summary>
    internal bool TemporalMvp { get; init; }

    /// <summary>Gets whether CTB rows are wavefront substreams (entropy_coding_sync_enabled_flag).</summary>
    internal bool Wavefronts { get; init; } = true;

    /// <summary>Gets how many threads may code CTB rows at once (the output does not depend on it).</summary>
    internal int Parallelism { get; init; } = 1;

    /// <summary>Gets the log2 of the CTB size (6, 64x64, unless a test asks for less).</summary>
    internal int CtbLog2Size { get; init; } = 6;

    /// <summary>
    /// Gets the QP the PPS starts slices at (init_qp_minus26 + 26), for a video stream whose pictures share one PPS and set their
    /// own QP with slice_qp_delta; null (a still picture) for <see cref="Qp"/>, so slice_qp_delta is 0.
    /// </summary>
    internal int? PpsQp { get; init; }

    /// <summary>Gets log2_max_pic_order_cnt_lsb (4 to 16).</summary>
    internal int Log2MaxPocLsb { get; init; } = 4;

    /// <summary>Gets sps_max_dec_pic_buffering_minus1 (and the VPS's): the pictures a decoder holds, less one.</summary>
    internal int MaxDecPicBufferingMinus1 { get; init; }

    /// <summary>Gets sps_max_num_reorder_pics (and the VPS's): how many pictures may precede one in decoding order and follow it in output order.</summary>
    internal int MaxNumReorderPics { get; init; }

    /// <summary>Gets general_level_idc, or null for the lowest level the picture size fits.</summary>
    internal int? LevelIdc { get; init; }

    /// <summary>
    /// Gets the share of λ that weighs bits against error in the RD codings (1, the HEIC encoder's); the searches' √λ stays
    /// unscaled. Video pictures others predict from use less (HEVC encoder Build Plan, task 9).
    /// </summary>
    internal double RdLambdaScale { get; init; } = 1;

    /// <summary>Gets vui_num_units_in_tick and vui_time_scale, the VUI's timing, or null for none (a still picture).</summary>
    internal (uint NumUnitsInTick, uint TimeScale)? Timing { get; init; }

    /// <summary>Gets SubWidthC.</summary>
    internal int SubWidthC => ChromaFormat is 1 or 2 ? 2 : 1;

    /// <summary>Gets SubHeightC.</summary>
    internal int SubHeightC => ChromaFormat == 1 ? 2 : 1;

    /// <summary>Gets the coded width: the width rounded up to the smallest coding block, 8.</summary>
    internal int CodedWidth => (Width + 7) & ~7;

    /// <summary>Gets the coded height.</summary>
    internal int CodedHeight => (Height + 7) & ~7;
}

/// <summary>
/// How the video encoder sets each quantization group's QP (HEVC encoder Build Plan, task 9, as the H.264 encoder does): the
/// adaptive quantizer's offset, with flat groups (letterbox and pillarbox bars, blank areas) left out of the picture's mean so
/// they do not make the content coarser, plus the block tree's offsets.
/// </summary>
/// <param name="Strength">The adaptive quantizer's QP change per doubling of a group's variance against the mean; 0 for none.</param>
/// <param name="FlatVariance">The mean 8x8 luma variance (8-bit units) below which a group is flat and left out of the mean.</param>
/// <param name="TreeOffsets">The block tree's offsets in base-2 logarithms of the step (six QPs each), one per 16x16 block in raster order, or null.</param>
internal sealed record HevcVideoQuantizer(double Strength, double FlatVariance, double[]? TreeOffsets);
