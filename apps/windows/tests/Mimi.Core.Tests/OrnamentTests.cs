using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class OrnamentTests
{
    private static byte[] At(byte[] pixels, int width, int x, int y) => pixels[(((y * width) + x) * 4)..((((y * width) + x) * 4) + 4)];

    [Fact]
    public void The_aurora_pools_its_colours_and_leaves_the_rest_clear()
    {
        var pixels = Ornament.Aurora(100, 150, 0x80FF0000, 0x8000FF00, 0x800000FF);
        Assert.Equal(100 * 150 * 4, pixels.Length);
        var top = At(pixels, 100, 4, 3);
        var right = At(pixels, 100, 99, 45);
        var bottom = At(pixels, 100, 20, 149);
        Assert.True(top[2] > top[1] && top[2] > top[0], "the first colour at the top left");
        Assert.True(right[1] > right[2] && right[1] > right[0], "the second at the right");
        Assert.True(bottom[0] > bottom[1] && bottom[0] > bottom[2], "the third at the bottom");
        Assert.Contains(Enumerable.Range(0, 100 * 150), i => pixels[(i * 4) + 3] == 0);
    }

    [Fact]
    public void Clear_glow_colours_draw_nothing() =>
        Assert.All(Ornament.Aurora(40, 60, 0x00FF0000, 0x0000FF00, 0x000000FF), value => Assert.Equal(0, value));

    [Fact]
    public void The_orb_is_solid_in_the_middle_with_a_faint_halo_and_clear_corners()
    {
        const int Side = 120;
        var pixels = Ornament.Orb(Side);
        Assert.Equal(255, At(pixels, Side, 60, 60)[3]);
        Assert.Equal(0, At(pixels, Side, 0, 0)[3]);
        var halo = At(pixels, Side, 60, 11)[3];
        Assert.InRange(halo, 1, 120);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(96)]
    [InlineData(300)]
    public void Every_pixel_is_premultiplied(int side)
    {
        var pixels = Ornament.Orb(side);
        for (var at = 0; at < pixels.Length; at += 4)
        {
            var alpha = pixels[at + 3];
            Assert.True(pixels[at] <= alpha && pixels[at + 1] <= alpha && pixels[at + 2] <= alpha);
        }
    }

    [Fact]
    public void Nothing_to_draw_gives_nothing()
    {
        Assert.Empty(Ornament.Aurora(0, 10, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF));
        Assert.Empty(Ornament.Orb(0));
    }
}
