using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Mimi.Core.Tests;

/// <summary>
/// The app's font is one collection holding every weight (scripts/font-collection.mjs). With one file per weight
/// WinUI would use only the file App.xaml names and fake the bold, so this keeps the collection whole.
/// </summary>
public class FontCollectionTests
{
    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static string App(params string[] parts) => Path.GetFullPath(Path.Combine([Here(), "..", "..", "src", "Mimi.App", .. parts]));

    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at, 4));

    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at, 2));

    [Fact]
    public void The_collection_has_the_four_weights_and_every_table_lies_inside_the_file()
    {
        var data = File.ReadAllBytes(App("Assets", "Fonts", "Kanit.ttc"));
        Assert.Equal("ttcf"u8.ToArray(), data[..4]);
        var weights = new List<int>();
        for (var font = 0; font < (int)U32(data, 8); font++)
        {
            var directory = (int)U32(data, 12 + (font * 4));
            for (var table = 0; table < U16(data, directory + 4); table++)
            {
                var entry = directory + 12 + (table * 16);
                var (offset, length) = (U32(data, entry + 8), U32(data, entry + 12));
                Assert.True(offset + (long)length <= data.Length);
                // usWeightClass of the OS/2 table.
                if (data.AsSpan(entry, 4).SequenceEqual("OS/2"u8)) weights.Add(U16(data, (int)offset + 4));
            }
        }
        Assert.Equal([400, 500, 600, 700], weights);
    }

    [Fact]
    public void The_app_names_the_collection_and_ships_the_font_license()
    {
        var xaml = File.ReadAllText(App("App.xaml"));
        Assert.Equal(2, xaml.Split("ms-appx:///Assets/Fonts/Kanit.ttc#Kanit").Length - 1);
        Assert.Contains("SIL OPEN FONT LICENSE", File.ReadAllText(App("Assets", "Fonts", "OFL.txt")));
    }
}
