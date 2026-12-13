using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>VF files: what VFtoVP reads, checks and repairs.</summary>
public class VirtualFontTests
{
    private const string Changed = "(COMMENT THE TFM AND/OR VF FILE WAS BAD, SO THE DATA HAS BEEN CHANGED!)\n";

    private static TexFontMetrics Metrics(string characters = "a") => TexFontMetrics.Load(new TfmBuilder().Characters(characters).Build());

    private static TexFontMetrics Local() => TexFontMetrics.Load(new TfmBuilder { Checksum = 7 }.Characters("x").Build());

    private static byte[] Packet(Action<DviBuilder> write)
    {
        var packet = new DviBuilder();
        write(packet);
        return packet.ToArray();
    }

    private static int Width => 1 << 19;

    // Loads leniently, expecting a warning that holds the text, and checks that Strict throws.
    private static VirtualFont Reported(byte[] file, string problem, TexFontMetrics? metrics = null, TexFontMetrics? local = null)
    {
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        VirtualFont Load(FontLoadOptions how) => local is not null ? VirtualFont.Load(file, metrics!, _ => local, how)
            : metrics is not null ? VirtualFont.Load(file, metrics, how) : VirtualFont.Load(file, how);
        VirtualFont font = Load(options);
        Assert.All(seen, d => Assert.Equal("Font.BadVf", d.Id));
        Assert.Contains(seen, d => d.Message.Contains(problem, StringComparison.Ordinal));
        Assert.Throws<CorruptDataException>(() => Load(new FontLoadOptions { Strict = true }));
        return font;
    }

    private static List<int> Opcodes(ReadOnlyMemory<byte> packet)
    {
        var opcodes = new List<int>();
        var reader = new DviCommandReader(packet.Span);
        while (reader.TryRead(out DviCommand command))
        {
            opcodes.Add(command.Opcode);
        }

        return opcodes;
    }

    private static VfBuilder OneFont() => new VfBuilder().Font(checksum: 7);

    // vftovp.web: 6, 7, 8, 9, 31, 33, 35
    [Fact]
    public void AFileIsItsPreambleFontsAndPackets()
    {
        byte[] packet = Packet(p => p.Op('x'));
        byte[] file = new VfBuilder().Font(checksum: 7).Font(1000, "cmsy10", "fonts/", scale: 1 << 19).Character('a', Width, packet).Build();
        VirtualFont font = VirtualFont.Load(file, new FontLoadOptions { Strict = true });

        Assert.Equal("made here", font.Comment);
        Assert.Equal(0x1234ABCDu, font.Checksum);
        Assert.Equal(10.0, font.DesignSize.Value);
        Assert.Equal([0, 1000], font.Fonts.Select(f => f.Number));
        Assert.Equal(("fonts/", "cmsy10"), (font.Fonts[1].Area, font.Fonts[1].Name));
        Assert.Equal((7u, 1 << 19), (font.Fonts[0].Checksum, font.Fonts[1].Scale.Raw));
        Assert.Equal([(int)'a'], font.CharacterCodes);
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal(Width, a.Width.Raw);
        Assert.Equal(packet, a.Packet.ToArray());
        Assert.False(font.TryGetCharacter('b', out _));
    }

    // vftovp.web: 45, 46
    [Fact]
    public void TheLongFormTakesAnyCode()
    {
        byte[] file = OneFont().Character(70000, -5, Packet(p => p.Op('x'))).Character('a', Width, new byte[300]).Build();
        VirtualFont font = VirtualFont.Load(file);
        Assert.Equal([(int)'a', 70000], font.CharacterCodes);
        Assert.True(font.TryGetCharacter(70000, out VirtualCharacter wide));
        Assert.Equal(-5, wide.Width.Raw);
    }

    // vftovp.web: 46
    [Fact]
    public void ALaterPacketReplacesAnEarlierOne()
    {
        byte[] file = OneFont().Character('a', Width, [1]).Character('a', Width, [2]).Build();
        VirtualFont font = Reported(file, "two packets");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([2], a.Packet.ToArray());
    }

    // vftovp.web: 31
    [Theory]
    [InlineData(new byte[] { }, "preamble")]
    [InlineData(new byte[] { 247, 201, 0 }, "202")]
    [InlineData(new byte[] { 247, 202, 9, 1 }, "inside its preamble")]
    public void WhatIsNotAVfFileIsRefused(byte[] file, string problem)
    {
        var error = Assert.Throws<CorruptDataException>(() => VirtualFont.Load(file));
        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    // vftovp.web: 33, 35
    [Fact]
    public void AFontAfterAPacketIsRefused()
    {
        byte[] file = OneFont().Character('a', Width, [1]).Build();
        byte[] late = [.. file.TakeWhile(b => b != 248), 243, 1, 248, 248];
        Assert.Throws<CorruptDataException>(() => VirtualFont.Load(late));
    }

    // vftovp.web: 35
    [Fact]
    public void AFontSixteenTimesTheDesignSizeIsRefused()
    {
        byte[] file = new VfBuilder().Font(scale: 1 << 24).Build();
        Assert.Throws<CorruptDataException>(() => VirtualFont.Load(file));
    }

    // vftovp.web: 34
    [Fact]
    public void ADamagedEndIsReported()
    {
        byte[] file = OneFont().Character('a', Width, [1]).Build();
        Reported([.. file, 1, 2, 3, 4], "after its postamble");
        Reported([.. file, 248], "multiple of four");
        Reported([.. file.TakeWhile(b => b != 248)], "without a postamble");
    }

    // vftovp.web: 32
    [Fact]
    public void TheCheckSumAndDesignSizeAreComparedWithTheTfmFile()
    {
        byte[] file = new VfBuilder { Checksum = 1 }.Font().Character('a', Width, [1]).Build();
        Reported(file, "check sum or the design size", Metrics());
    }

    // vftovp.web: 46, 47
    [Fact]
    public void PacketsAreComparedWithTheTfmFile()
    {
        Reported(OneFont().Character('a', Width + 1, [1]).Build(), "width differs", Metrics());
        Assert.Throws<CorruptDataException>(() => VirtualFont.Load(OneFont().Character('b', Width, [1]).Build(), Metrics()));
    }

    // vftovp.web: 124
    [Fact]
    public void ACharacterOfTheTfmFileWithoutAPacketIsReported()
    {
        VirtualFont font = Reported(OneFont().Character('a', Width, [1]).Build(), "no packet", Metrics("ab"));
        Assert.EndsWith(Changed, font.ToPropertyList(Metrics("ab")), StringComparison.Ordinal);
    }

    // vftovp.web: 118, 119, 122
    [Fact]
    public void UnprintableNamesAreLeftOutOfTheList()
    {
        byte[] file = new VfBuilder { Comment = "a)(" }.Font(name: "b\u0001", area: " x").Character('a', Width, [1]).Build();
        VirtualFont font = Reported(file, "title", Metrics());
        Reported(file, "area", Metrics());
        Reported(file, "name", Metrics());
        string list = font.ToPropertyList(Metrics());
        Assert.DoesNotContain("VTITLE", list, StringComparison.Ordinal);
        Assert.DoesNotContain("FONTNAME", list, StringComparison.Ordinal);
        Assert.DoesNotContain("FONTAREA", list, StringComparison.Ordinal);
    }

    // vftovp.web: 37, 39, 40, 41
    [Fact]
    public void TheLocalFontsTfmFileCorrectsItsDeclaration()
    {
        byte[] file = new VfBuilder().Font(checksum: 1, designSize: 1 << 20)
            .Character('a', Width, Packet(p => p.Op('x').Op('y'))).Build();
        VirtualFont font = Reported(file, "check sum of local font", Metrics(), Local());
        Reported(file, "design size of local font", Metrics(), Local());
        Reported(file, "does not have", Metrics(), Local());
        Assert.Equal((7u, 10.0), (font.Fonts[0].Checksum, font.Fonts[0].DesignSize.Value));
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([(int)'x'], Opcodes(a.Packet));
    }

    // vftovp.web: 126
    [Fact]
    public void PushesAndPopsAreBalanced()
    {
        byte[] file = OneFont().Character('a', Width, [142, 141, 141, (byte)'x']).Build();
        VirtualFont font = Reported(file, "more pops");
        Reported(file, "more pushes");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([141, 141, (byte)'x', 142, 142], Opcodes(a.Packet));
        Assert.Contains("(POP)(POP))", font.ToPropertyList(Metrics()), StringComparison.Ordinal);
    }

    // vftovp.web: 126, 127
    [Fact]
    public void RulesAndMovesAreListedAsVfToVpDoes()
    {
        byte[] packet = Packet(p => p.Op(141).Op(132).Number(1 << 20).Number(1 << 19).Op(137).Number(1 << 20).Number(1 << 20)
            .Op(143).Number(1, 1).Op(148).Number(2, 1).Op(147).Op(152).Op(157).Number(-1, 1).Op(162).Number(3, 1).Op(161)
            .Op(167).Number(4, 1).Op(166).Op(142).Op(161).Op(138));
        byte[] file = OneFont().Character('a', Width, packet).Build();
        string list = VirtualFont.Load(file, Metrics(), new FontLoadOptions { Strict = true }).ToPropertyList(Metrics());
        const string Map = """
               (MAP
                  (PUSH)
                  (SETRULE R 1.0 R 0.5)
                  (PUSH)(SETRULE R 1.0 R 1.0)(POP)
                  (MOVERIGHT R 0.000001)
                  (MOVERIGHT R 0.000002)
                  (MOVERIGHT R 0.000002)
                  (MOVERIGHT R 0.0)
                  (MOVEDOWN R -0.000001)
                  (MOVEDOWN R 0.000003)
                  (MOVEDOWN R 0.000003)
                  (MOVEDOWN R 0.000004)
                  (MOVEDOWN R 0.000004)
                  (POP)
                  (MOVEDOWN R 0.0)
                  )
            """;
        Assert.Contains(Map.ReplaceLineEndings("\n"), list, StringComparison.Ordinal);
    }

    // vftovp.web: 120, 127
    [Fact]
    public void OversizeDimensionsBecomeZero()
    {
        byte[] packet = Packet(p => p.Op(146).Number(1 << 24).Op(151).Number(-(1 << 24)).Op(132).Number(1 << 24).Number(5));
        VirtualFont font = Reported(OneFont().Character('a', Width, packet).Build(), "oversize");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal(
            Packet(p => p.Op(146).Number(0).Op(151).Number(0).Op(132).Number(0).Number(5)), a.Packet.ToArray());
    }

    // vftovp.web: 128
    [Fact]
    public void CharactersOfAnUndeclaredFontAreDropped()
    {
        byte[] packet = Packet(p => p.Op(172).Op('x').Op(171).Op('y').Op(235).Number(0, 1).Op('z'));
        VirtualFont font = Reported(OneFont().Character('a', Width, packet).Build(), "not declared");
        Reported(OneFont().Character('a', Width, packet).Build(), "undeclared font");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([171, 'y', 235, 'z'], Opcodes(a.Packet));
    }

    // vftovp.web: 129
    [Fact]
    public void SetAndPutTakeCodesUpTo255()
    {
        byte[] packet = Packet(p => p.Op(128).Number(200, 1).Op(133).Number((byte)'x', 1).Op(129).Number(300, 2));
        VirtualFont font = Reported(OneFont().Character('a', Width, packet).Build(), "out of range", Metrics());
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([128, 133], Opcodes(a.Packet));
        Assert.Contains("(PUSH)(SETCHAR C x)(POP)", font.ToPropertyList(Metrics()), StringComparison.Ordinal);
    }

    // vftovp.web: 125
    [Fact]
    public void ACutOffCommandTakesTheBytesThereAre()
    {
        byte[] file = OneFont().Character('a', Width, [145, 0, 5]).Build();
        VirtualFont font = Reported(file, "ends inside a command");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([146, 0, 0, 0, 5], a.Packet.ToArray());
    }

    // vftovp.web: 130
    [Fact]
    public void SpecialsAreTextOrHexadecimal()
    {
        byte[] packet = Packet(p => p.Op(239).Number(2, 1).Text("hi").Op(239).Number(5, 1).Text(" (( )"));
        string list = VirtualFont.Load(OneFont().Character('a', Width, packet).Build()).ToPropertyList(Metrics());
        Assert.Contains("(SPECIAL hi)", list, StringComparison.Ordinal);
        Assert.Contains("(SPECIALHEX 20 28282029)", list, StringComparison.Ordinal);
    }

    // vftovp.web: 130
    [Fact]
    public void ASpecialIsCutToItsPacket()
    {
        byte[] file = OneFont().Character('a', Width, [239, 9, (byte)'h']).Build();
        VirtualFont font = Reported(file, "truncated");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([242, 0, 0, 0, 1, (byte)'h'], a.Packet.ToArray());
        Reported(OneFont().Character('a', Width, [242, 255, 255, 255, 255]).Build(), "negative length");
    }

    // vftovp.web: 124
    [Theory]
    [InlineData(139)]
    [InlineData(140)]
    [InlineData(243)]
    [InlineData(255)]
    public void CommandsOfAPageMayNotBeInAPacket(int opcode)
    {
        byte[] file = OneFont().Character('a', Width, [(byte)opcode, (byte)'x']).Build();
        VirtualFont font = Reported(file, "may not be in a packet");
        Assert.True(font.TryGetCharacter('a', out VirtualCharacter a));
        Assert.Equal([(int)'x'], Opcodes(a.Packet));
    }

    // vftovp.web: 119, 121, 122, 132, 134
    [Fact]
    public void TheListBeginsWithTheTitleAndTheLocalFonts()
    {
        byte[] file = new VfBuilder().Font(checksum: 8, area: "a/").Character('a', Width, [(byte)'x']).Build();
        string list = VirtualFont.Load(file, Metrics(), new FontLoadOptions { Strict = false }).ToPropertyList(Metrics());
        Assert.StartsWith("(VTITLE made here)\n(FAMILY TEST)\n", list, StringComparison.Ordinal);
        const string Font = """
            (MAPFONT D 0
               (FONTAREA a/)
               (FONTNAME cmr10)
               (FONTCHECKSUM O 10)
               (FONTAT R 1.0)
               (FONTDSIZE R 10.0)
               )

            """;
        Assert.Contains(Font.ReplaceLineEndings("\n"), list, StringComparison.Ordinal);
        Assert.DoesNotContain(Changed, list, StringComparison.Ordinal);
    }

    [Fact]
    public void AStreamLoadsAsTheBytesDoAndTheSizeLimitHolds()
    {
        byte[] file = OneFont().Character('a', Width, [1]).Build();
        using var stream = new MemoryStream(file);
        Assert.Equal([(int)'a'], VirtualFont.Load(stream).CharacterCodes);
        var small = new FontLoadOptions { Context = EgamiContext.Default with { Limits = new SafetyLimits { MaxTotalBytes = 8 } } };
        Assert.Throws<LimitExceededException>(() => VirtualFont.Load(file, small));
    }

    [Fact]
    public void RandomDamageIsRefusedOrRepaired()
    {
        byte[] file = OneFont().Font(1, "cmsy10")
            .Character('a', Width, Packet(p => p.Op(141).Op('x').Op(148).Number(3, 1).Op(137).Number(5).Number(5).Op(239).Number(2, 1).Text("ab").Op(142)))
            .Build();
        var random = new Random(1);
        for (int i = 0; i < 20000; i++)
        {
            byte[] damaged = [.. file];
            for (int k = random.Next(1, 4); k > 0; k--)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                VirtualFont font = VirtualFont.Load(damaged.AsSpan(0, random.Next(damaged.Length + 1)));
                foreach (int code in font.CharacterCodes)
                {
                    font.TryGetCharacter(code, out VirtualCharacter character);
                    Opcodes(character.Packet);
                }

                font.ToPropertyList(Metrics());
            }
            catch (CorruptDataException)
            {
            }
        }
    }
}
