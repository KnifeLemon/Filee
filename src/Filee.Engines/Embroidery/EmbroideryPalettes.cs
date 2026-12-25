// Vendor thread palettes used by embroidery readers and nearest-colour writers.

namespace Filee.Engines.Embroidery;

/// <summary>Standard colour tables indexed by format colour numbers.</summary>
internal static class EmbroideryPalettes
{
    private static EmbroideryThread T(string color, string name, string? catalog = null, string? brand = null) =>
        new(color.ToUpperInvariant(), name, catalog, brand);

    private static EmbroideryThread? J(int rgb, string name, string catalog) =>
        T(EmbroideryHelpers.RgbToHex((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff), name, catalog, "Janome");

    public static readonly EmbroideryThread[] Hus =
    [
        T("#000000", "Black"), T("#0000e7", "Blue"), T("#00c600", "Green"), T("#ff0000", "Red"),
        T("#840084", "Purple"), T("#ffff00", "Yellow"), T("#848484", "Grey"), T("#8484e7", "Light Blue"),
        T("#00ff84", "Light Green"), T("#ff7b31", "Orange"), T("#ff8ca5", "Pink"), T("#845200", "Brown"),
        T("#ffffff", "White"), T("#000084", "Dark Blue"), T("#008400", "Dark Green"), T("#7b0000", "Dark Red"),
        T("#ff6384", "Light Red"), T("#522952", "Dark Purple"), T("#ff00ff", "Light Purple"), T("#ffde00", "Dark Yellow"),
        T("#ffff9c", "Light Yellow"), T("#525252", "Dark Grey"), T("#d6d6d6", "Light Grey"), T("#ff5208", "Dark Orange"),
        T("#ff9c5a", "Light Orange"), T("#ff52b5", "Dark Pink"), T("#ffc6de", "Light Pink"), T("#523100", "Dark Brown"),
        T("#b5a584", "Light Brown"),
    ];

    // Janome JEF palette uses 1-based indices, so slot zero stays empty.
    public static readonly EmbroideryThread?[] Jef =
    [
        null,
        J(0x000000, "Black", "002"), J(0xffffff, "White", "001"), J(0xffff17, "Yellow", "204"),
        J(0xff6600, "Orange", "203"), J(0x2f5933, "Olive Green", "219"), J(0x237336, "Green", "226"), J(0x65c2c8, "Sky", "217"),
        J(0xab5a96, "Purple", "208"), J(0xf669a0, "Pink", "201"), J(0xff0000, "Red", "225"), J(0xb1704e, "Brown", "214"),
        J(0x0b2f84, "Blue", "207"), J(0xe4c35d, "Gold", "003"), J(0x481a05, "Dark Brown", "205"), J(0xac9cc7, "Pale Violet", "209"),
        J(0xfcf294, "Pale Yellow", "210"), J(0xf999b7, "Pale Pink", "211"), J(0xfab381, "Peach", "212"), J(0xc9a480, "Beige", "213"),
        J(0x970533, "Wine Red", "215"), J(0xa0b8cc, "Pale Sky", "216"), J(0x7fc21c, "Yellow Green", "218"), J(0xe5e5e5, "Silver Gray", "220"),
        J(0x889b9b, "Gray", "221"), J(0x98d6bd, "Pale Aqua", "227"), J(0xb2e1e3, "Baby Blue", "228"), J(0x368ba0, "Powder Blue", "229"),
        J(0x4f83ab, "Bright Blue", "230"), J(0x386a91, "Slate Blue", "231"), J(0x071650, "Navy Blue", "232"), J(0xf999a2, "Salmon Pink", "233"),
        J(0xf9676b, "Coral", "234"), J(0xe3311f, "Burnt Orange", "235"), J(0xe2a188, "Cinnamon", "236"), J(0xb59474, "Umber", "237"),
        J(0xe4cf99, "Blond", "238"), J(0xffcb00, "Sunflower", "239"), J(0xe1add4, "Orchid Pink", "240"), J(0xc3007e, "Peony Purple", "241"),
        J(0x80004b, "Burgundy", "242"), J(0x540571, "Royal Purple", "243"), J(0xb10525, "Cardinal Red", "244"), J(0xcae0c0, "Opal Green", "245"),
        J(0x899856, "Moss Green", "246"), J(0x5c941a, "Meadow Green", "247"), J(0x003114, "Dark Green", "248"), J(0x5dae94, "Aquamarine", "249"),
        J(0x4cbf8f, "Emerald Green", "250"), J(0x007772, "Peacock Green", "251"), J(0x595b61, "Dark Gray", "252"), J(0xfffff2, "Ivory White", "253"),
        J(0xb15818, "Hazel", "254"), J(0xcb8a07, "Toast", "255"), J(0x986c80, "Salmon", "256"), J(0x98692d, "Cocoa Brown", "257"),
        J(0x4d3419, "Sienna", "258"), J(0x4c330b, "Sepia", "259"), J(0x33200a, "Dark Sepia", "260"), J(0x523a97, "Violet Blue", "261"),
        J(0x0d217e, "Blue Ink", "262"), J(0x1e77ac, "Sola Blue", "263"), J(0xb2dd53, "Green Dust", "264"), J(0xf33689, "Crimson", "265"),
        J(0xde649e, "Floral Pink", "266"), J(0x984161, "Wine", "267"), J(0x4c5612, "Olive Drab", "268"), J(0x4c881f, "Meadow", "269"),
        J(0xe4de79, "Mustard", "270"), J(0xcb8a1a, "Yellow Ocher", "271"), J(0xcba21c, "Old Gold", "272"), J(0xff9805, "Honey Dew", "273"),
        J(0xfcb257, "Tangerine", "274"), J(0xffe505, "Canary Yellow", "275"), J(0xf0331f, "Vermilion", "202"), J(0x1a842d, "Bright Green", "206"),
        J(0x386cae, "Ocean Blue", "222"), J(0xe3c4b4, "Beige Gray", "223"), J(0xe3ac81, "Bamboo", "224"),
    ];

    // Brother PEC palette is 1-based with 64 shades.
    public static readonly EmbroideryThread?[] Pec =
    [
        null,
        B("#0e1f7c", "Prussian Blue", 1), B("#0a55a3", "Blue", 2), B("#008777", "Teal Green", 3), B("#4b6baf", "Cornflower Blue", 4),
        B("#ed171f", "Red", 5), B("#d15c00", "Reddish Brown", 6), B("#913697", "Magenta", 7), B("#e49acb", "Light Lilac", 8),
        B("#915fac", "Lilac", 9), B("#9ed67d", "Mint Green", 10), B("#e8a900", "Deep Gold", 11), B("#feba35", "Orange", 12),
        B("#ffff00", "Yellow", 13), B("#70bc1f", "Lime Green", 14), B("#ba9800", "Brass", 15), B("#a8a8a8", "Silver", 16),
        B("#7d6f00", "Russet Brown", 17), B("#ffffb3", "Cream Brown", 18), B("#4f5556", "Pewter", 19), B("#000000", "Black", 20),
        B("#0b3d91", "Ultramarine", 21), B("#770176", "Royal Purple", 22), B("#293133", "Dark Gray", 23), B("#2a1301", "Dark Brown", 24),
        B("#f64a8a", "Deep Rose", 25), B("#b27624", "Light Brown", 26), B("#fcbbc5", "Salmon Pink", 27), B("#fe370f", "Vermilion", 28),
        B("#f0f0f0", "White", 29), B("#6a1c8a", "Violet", 30), B("#a8ddc4", "Seacrest", 31), B("#2584bb", "Sky Blue", 32),
        B("#feb343", "Pumpkin", 33), B("#fff36b", "Cream Yellow", 34), B("#d0a660", "Khaki", 35), B("#d15400", "Clay Brown", 36),
        B("#66ba49", "Leaf Green", 37), B("#134a46", "Peacock Blue", 38), B("#878787", "Gray", 39), B("#d8ccc6", "Warm Gray", 40),
        B("#435607", "Dark Olive", 41), B("#fdd9de", "Flesh Pink", 42), B("#f993bc", "Pink", 43), B("#003822", "Deep Green", 44),
        B("#b2afd4", "Lavender", 45), B("#686ab0", "Wisteria Violet", 46), B("#efe3b9", "Beige", 47), B("#f73866", "Carmine", 48),
        B("#b54b64", "Amber Red", 49), B("#132b1a", "Olive Green", 50), B("#c70156", "Dark Fuchsia", 51), B("#fe9e32", "Tangerine", 52),
        B("#a8deeb", "Light Blue", 53), B("#00673e", "Emerald Green", 54), B("#4e2990", "Purple", 55), B("#2f7e20", "Moss Green", 56),
        B("#ffcccc", "Flesh Pink", 57), B("#ffd911", "Harvest Gold", 58), B("#095ba6", "Electric Blue", 59), B("#f0f970", "Lemon Yellow", 60),
        B("#e3f35b", "Fresh Green", 61), B("#ff9900", "Orange", 62), B("#fff08d", "Cream Yellow", 63), B("#ffc8c8", "Applique", 64),
    ];

    // Janome SEW palette uses 0-based indices with 79 shades.
    public static readonly EmbroideryThread[] Sew =
    [
        S("#000000", "Unknown", 0), S("#000000", "Black", 1), S("#ffffff", "White", 2), S("#ffff17", "Sunflower", 3),
        S("#faa060", "Hazel", 4), S("#5c7649", "Green Dust", 5), S("#40c030", "Green", 6), S("#65c2c8", "Sky", 7),
        S("#ac80be", "Purple", 8), S("#f5bccb", "Pink", 9), S("#ff0000", "Red", 10), S("#c08000", "Brown", 11),
        S("#0000f0", "Blue", 12), S("#e4c35d", "Gold", 13), S("#a52a2a", "Dark Brown", 14), S("#d5b0d4", "Pale Violet", 15),
        S("#fcf294", "Pale Yellow", 16), S("#f0d0c0", "Pale Pink", 17), S("#ffc000", "Peach", 18), S("#c9a480", "Beige", 19),
        S("#9b3d4b", "Wine Red", 20), S("#a0b8cc", "Pale Sky", 21), S("#7fc21c", "Yellow Green", 22), S("#b9b9b9", "Silver Grey", 23),
        S("#a0a0a0", "Grey", 24), S("#98d6bd", "Pale Aqua", 25), S("#b8f0f0", "Baby Blue", 26), S("#368ba0", "Powder Blue", 27),
        S("#4f83ab", "Bright Blue", 28), S("#386a91", "Slate Blue", 29), S("#00206b", "Navy Blue", 30), S("#e5c5ca", "Salmon Pink", 31),
        S("#f9676b", "Coral", 32), S("#e3311f", "Burnt Orange", 33), S("#e2a188", "Cinnamon", 34), S("#b59474", "Umber", 35),
        S("#e4cf99", "Blonde", 36), S("#e1cb00", "Sunflower", 37), S("#e1add4", "Orchid Pink", 38), S("#c3007e", "Peony Purple", 39),
        S("#80004b", "Burgundy", 40), S("#a060b0", "Royal Purple", 41), S("#c04020", "Cardinal Red", 42), S("#cae0c0", "Opal Green", 43),
        S("#899856", "Moss Green", 44), S("#00aa00", "Meadow Green", 45), S("#218a21", "Dark Green", 46), S("#5dae94", "Aquamarine", 47),
        S("#4cbf8f", "Emerald Green", 48), S("#007772", "Peacock Green", 49), S("#707070", "Dark Grey", 50), S("#f2ffff", "Ivory White", 51),
        S("#b15818", "Hazel", 52), S("#cb8a07", "Toast", 53), S("#f7927b", "Salmon", 54), S("#98692d", "Cocoa Brown", 55),
        S("#a27148", "Sienna", 56), S("#7b554a", "Sepia", 57), S("#4f3946", "Dark Sepia", 58), S("#523a97", "Violet Blue", 59),
        S("#0000a0", "Blue Ink", 60), S("#0096de", "Solar Blue", 61), S("#b2dd53", "Green Dust", 62), S("#fa8fbb", "Crimson", 63),
        S("#de649e", "Floral Pink", 64), S("#b55066", "Wine", 65), S("#5e5747", "Olive Drab", 66), S("#4c881f", "Meadow", 67),
        S("#e4dc79", "Canary Yellow", 68), S("#cb8a1a", "Toast", 69), S("#c6aa42", "Beige", 70), S("#ecb02c", "Honey Dew", 71),
        S("#f88040", "Tangerine", 72), S("#ffe505", "Ocean Blue", 73), S("#fa7a7a", "Sepia", 74), S("#6be000", "Royal Purple", 75),
        S("#386cae", "Yellow Ocher", 76), S("#d0bab0", "Beige Grey", 77), S("#e3be81", "Bamboo", 78),
    ];

    // Husqvarna Viking SHV colour table.
    public static readonly EmbroideryThread[] Shv =
    [
        T("#000000", "Black"), T("#0000ff", "Blue"), T("#33cc66", "Green"), T("#ff0000", "Red"),
        T("#ff00ff", "Purple"), T("#ffff00", "Yellow"), T("#7f7f7f", "Gray"), T("#339aff", "Light Blue"),
        T("#00ff00", "Light Green"), T("#ff7f00", "Orange"), T("#ffa0b4", "Pink"), T("#994b00", "Brown"),
        T("#ffffff", "White"), T("#000000", "Black"), T("#000000", "Black"), T("#000000", "Black"),

        // Unused SHV colour slots resolve to black.
        T("#000000", "Black"), T("#000000", "Black"), T("#000000", "Black"), T("#ff7f7f", "Light Red"),
        T("#ff7fff", "Light Purple"), T("#ffff99", "Light Yellow"), T("#c0c0c0", "Light Gray"), T("#000000", "Black"),
        T("#000000", "Black"), T("#ffa541", "Light Orange"), T("#ffcccc", "Light Pink"), T("#af5a0a", "Light Brown"),
        T("#000000", "Black"), T("#000000", "Black"), T("#000000", "Black"), T("#000000", "Black"),
        T("#000000", "Black"), T("#00007f", "Dark Blue"), T("#007f00", "Dark Green"), T("#7f0000", "Dark Red"),
        T("#7f007f", "Dark Purple"), T("#c8c800", "Dark Yellow"), T("#3c3c3c", "Dark Gray"), T("#000000", "Black"),
        T("#000000", "Black"), T("#e83f00", "Dark Orange"), T("#ff667a", "Dark Pink"),
    ];

    private static EmbroideryThread B(string color, string name, int catalog) => T(color, name, catalog.ToString(), "Brother");

    private static EmbroideryThread S(string color, string name, int catalog) => T(color, name, catalog.ToString(), "Sew");
}
