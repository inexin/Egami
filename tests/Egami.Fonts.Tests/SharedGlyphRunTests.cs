namespace Egami.Fonts.Tests;

/// <summary>A run shared between threads.</summary>
public class SharedGlyphRunTests
{
    [Fact]
    public void ThreadsThatFirstAskForBoundsTogetherAllGetTheBox()
    {
        var font = new Font(TestFonts.Load("NotoSans-Regular.ttf"), 40);
        ushort g = font.Typeface.GetGlyph('H');
        TextBounds expected = GlyphRun.Create(font, [g], [default]).Bounds;
        int wrong = 0;
        for (int round = 0; round < 10; round++)
        {
            GlyphRun[] runs = [.. Enumerable.Range(0, 50_000).Select(_ => GlyphRun.Create(font, [g], [default]))];
            void Read()
            {
                foreach (GlyphRun run in runs)
                {
                    if (run.Bounds != expected)
                    {
                        Interlocked.Increment(ref wrong);
                    }
                }
            }

            Thread[] threads = [.. Enumerable.Range(0, 4).Select(_ => new Thread(Read))];
            foreach (Thread thread in threads)
            {
                thread.Start();
            }

            foreach (Thread thread in threads)
            {
                thread.Join();
            }
        }

        Assert.Equal(0, wrong);
    }
}
