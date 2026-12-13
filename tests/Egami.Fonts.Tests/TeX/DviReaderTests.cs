using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary><see cref="DviCommandReader"/> against the description of DVI files in <c>tex.web</c>.</summary>
public class DviReaderTests
{
    // tex.web: 585, 586
    [Fact]
    public void EveryOpcodeHasItsKindAndLength()
    {
        // The operands are zero, so strings are empty and counts are zero.
        Span<byte> data = stackalloc byte[64];
        for (int opcode = 0; opcode < 256; opcode++)
        {
            data.Clear();
            data[0] = (byte)opcode;
            (DviCommandKind kind, int operands) = opcode switch
            {
                < 128 => (DviCommandKind.SetCharacter, 0),
                <= 131 => (DviCommandKind.SetCharacter, opcode - 127),
                132 => (DviCommandKind.SetRule, 8),
                <= 136 => (DviCommandKind.PutCharacter, opcode - 132),
                137 => (DviCommandKind.PutRule, 8),
                138 => (DviCommandKind.Nop, 0),
                139 => (DviCommandKind.BeginPage, 44),
                140 => (DviCommandKind.EndPage, 0),
                141 => (DviCommandKind.Push, 0),
                142 => (DviCommandKind.Pop, 0),
                <= 146 => (DviCommandKind.Right, opcode - 142),
                <= 151 => (DviCommandKind.MoveW, opcode - 147),
                <= 156 => (DviCommandKind.MoveX, opcode - 152),
                <= 160 => (DviCommandKind.Down, opcode - 156),
                <= 165 => (DviCommandKind.MoveY, opcode - 161),
                <= 170 => (DviCommandKind.MoveZ, opcode - 166),
                <= 234 => (DviCommandKind.SelectFont, 0),
                <= 238 => (DviCommandKind.SelectFont, opcode - 234),
                <= 242 => (DviCommandKind.Special, opcode - 238),
                <= 246 => (DviCommandKind.FontDefinition, opcode - 242 + 14),
                247 => (DviCommandKind.Preamble, 14),
                248 => (DviCommandKind.Postamble, 28),
                249 => (DviCommandKind.PostPostamble, 5),
                _ => (DviCommandKind.Undefined, 0),
            };

            var reader = new DviCommandReader(data[..(1 + operands)]);
            Assert.True(reader.TryRead(out DviCommand command));
            Assert.Equal((kind, opcode, 0, 1 + operands), (command.Kind, (int)command.Opcode, command.Offset, command.Length));
            Assert.Equal(1 + operands, reader.Position);
            Assert.False(reader.TryRead(out _));
        }
    }

    // tex.web: 585
    [Theory]
    [InlineData(128, 1, 200)] // set1 to set3 are unsigned
    [InlineData(129, 2, 0xFEDC)]
    [InlineData(130, 3, 0xFEDCBA)]
    [InlineData(131, 4, -2)] // four bytes are signed
    [InlineData(135, 3, 0x800000)]
    [InlineData(237, 3, 0x800000)]
    [InlineData(238, 4, -7)]
    [InlineData(143, 1, -128)] // distances are signed
    [InlineData(144, 2, -2)]
    [InlineData(145, 3, -0x800000)]
    [InlineData(146, 4, int.MinValue)]
    [InlineData(150, 3, -1)]
    [InlineData(160, 4, -65536)]
    [InlineData(167, 1, 127)]
    public void NumbersKeepTheirSign(int opcode, int length, int value)
    {
        var reader = new DviCommandReader(new DviBuilder().Op(opcode).Number(value, length).ToArray());
        Assert.True(reader.TryRead(out DviCommand command));
        Assert.Equal(value, command.Value);
    }

    // tex.web: 584, 585
    [Fact]
    public void CommandsWithoutOperandsStillNameTheirValue()
    {
        var reader = new DviCommandReader(new DviBuilder().Op('A').Op(171).Op(234).Op(147).Op(148).Number(5, 1).ToArray());
        Assert.True(reader.TryRead(out DviCommand command));
        Assert.Equal('A', command.Value);
        Assert.True(reader.TryRead(out command));
        Assert.Equal(0, command.Value);
        Assert.True(reader.TryRead(out command));
        Assert.Equal(63, command.Value);
        Assert.True(reader.TryRead(out command));
        Assert.Equal((DviCommandKind.MoveW, false, 0), (command.Kind, command.HasDistance, command.Value));
        Assert.True(reader.TryRead(out command));
        Assert.Equal((DviCommandKind.MoveW, true, 5), (command.Kind, command.HasDistance, command.Value));
    }

    // tex.web: 587, 588, 589, 590, 591
    [Fact]
    public void AFileIsReadWhole()
    {
        byte[] data = DviBuilder.Sample();
        var reader = new DviCommandReader(data);
        var kinds = new List<DviCommandKind>();
        int page = 0, post = 0;
        while (reader.TryRead(out DviCommand command))
        {
            kinds.Add(command.Kind);
            switch (command.Kind)
            {
                case DviCommandKind.Preamble:
                    Assert.Equal((2, 25400000, 473628672, 1000), (command.Identification, command.Numerator, command.Denominator, command.Magnification));
                    Assert.Equal("test"u8.ToArray(), command.Data.ToArray());
                    break;
                case DviCommandKind.BeginPage:
                    page = command.Offset;
                    Assert.Equal((1, 0, -1), (command.GetCount(0), command.GetCount(9), command.Target));
                    break;
                case DviCommandKind.FontDefinition:
                    Assert.Equal((0, 0x4BF16079u, 655360, 655360, 0), (command.Value, command.Checksum, command.Scale, command.DesignSize, command.AreaLength));
                    Assert.Equal("cmr10"u8.ToArray(), command.Data.ToArray());
                    break;
                case DviCommandKind.PutRule:
                    Assert.Equal((26214, 65536), (command.Height, command.Width));
                    break;
                case DviCommandKind.Special:
                    Assert.Equal("hello"u8.ToArray(), command.Data.ToArray());
                    break;
                case DviCommandKind.Postamble:
                    post = command.Offset;
                    Assert.Equal((page, 25400000, 473628672, 1000), (command.Target, command.Numerator, command.Denominator, command.Magnification));
                    Assert.Equal((655360, 655360, 1, 1), (command.MaxPageHeight, command.MaxPageWidth, command.MaxStackDepth, command.PageCount));
                    break;
                case DviCommandKind.PostPostamble:
                    Assert.Equal((post, 2), (command.Target, command.Identification));
                    Assert.True(command.Data.Length >= 4);
                    Assert.Equal(-1, command.Data.IndexOfAnyExcept((byte)223));
                    break;
            }
        }

        Assert.Equal(data.Length, reader.Position);
        Assert.Equal(DviCommandKind.PostPostamble, kinds[^1]);
        Assert.Equal(2, kinds.Count(k => k == DviCommandKind.FontDefinition));
    }

    // tex.web: 588
    [Fact]
    public void AFontDefinitionWithADirectoryKeepsBothParts()
    {
        var reader = new DviCommandReader(new DviBuilder().Op(244).Number(300, 2).Number(1).Number(2).Number(3).Number(2, 1).Number(1, 1).Text("d/f").ToArray());
        Assert.True(reader.TryRead(out DviCommand command));
        Assert.Equal((300, 2, 3, 2), (command.Value, command.Scale, command.DesignSize, command.AreaLength));
        Assert.Equal("d/f"u8.ToArray(), command.Data.ToArray());
    }

    // tex.web: 585
    [Fact]
    public void ACommandCutShortIsRefused()
    {
        byte[] data = DviBuilder.Sample();
        for (int length = 1; length < data.Length - 8; length++)
        {
            var reader = new DviCommandReader(data.AsSpan(0, length));
            try
            {
                while (reader.TryRead(out _))
                {
                }

                // A cut between two commands reads to the end.
                Assert.Equal(length, reader.Position);
            }
            catch (CorruptDataException)
            {
            }
        }
    }

    // tex.web: 585
    [Theory]
    [InlineData(new byte[] { 239, 5, 1, 2 })]
    [InlineData(new byte[] { 242, 0xFF, 0xFF, 0xFF, 0xFF, 1 })]
    [InlineData(new byte[] { 242, 0x7F, 0xFF, 0xFF, 0xFF })]
    [InlineData(new byte[] { 146, 0, 0, 0 })]
    public void AnImpossibleLengthIsRefused(byte[] data) => Assert.Throws<CorruptDataException>(() =>
    {
        var reader = new DviCommandReader(data);
        reader.TryRead(out _);
    });

    // tex.web: 585
    [Fact]
    public void ACallerCanSkipTheOperandsOfAnUndefinedOpcode()
    {
        var reader = new DviCommandReader([253, 9, 9, 138]);
        Assert.True(reader.TryRead(out DviCommand command));
        Assert.Equal((DviCommandKind.Undefined, 1), (command.Kind, command.Length));
        reader.Position += 2;
        Assert.True(reader.TryRead(out command));
        Assert.Equal(DviCommandKind.Nop, command.Kind);
    }

    // tex.web: 584
    [Fact]
    [Trait("Category", "Allocation")]
    public void ReadingAllocatesNothing()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        byte[] data = DviBuilder.Sample();
        long fewest = long.MaxValue;
        long sum = 0;
        for (int i = 0; i < 20; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var reader = new DviCommandReader(data);
            while (reader.TryRead(out DviCommand command))
            {
                sum += command.Value + command.Data.Length;
            }

            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.NotEqual(0, sum);
        Assert.Equal(0, fewest);
    }
}
