// Standard encodation tables for the linear pass barcodes: Code 128 symbol widths (values 0..106), Code 39's
// nine bar/space elements (N narrow, W wide), Codabar's seven wide/narrow bits, EAN-13's L/G/R digit patterns and
// parity table, and Interleaved 2 of 5's two-wide bits. These are the published tables of the symbologies.

namespace Filee.Engines.PkPass;

/// <summary>Encodation tables for linear barcodes.</summary>
internal static class PkPassLinearTables
{
    /// <summary>Code 128 bar/space widths for symbol values 0..106; 106 is the stop pattern.</summary>
    public static readonly string[] Code128 =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312",
        "132212", "221213", "221312", "231212", "112232", "122132", "122231", "113222",
        "123122", "123221", "223211", "221132", "221231", "213212", "223112", "312131",
        "311222", "321122", "321221", "312212", "322112", "322211", "212123", "212321",
        "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121",
        "313121", "211331", "231131", "213113", "213311", "213131", "311123", "311321",
        "331121", "312113", "312311", "332111", "314111", "221411", "431111", "111224",
        "111422", "121124", "121421", "141122", "141221", "112214", "112412", "122114",
        "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112",
        "421211", "212141", "214121", "412121", "111143", "111341", "131141", "114113",
        "114311", "411113", "411311", "113141", "114131", "311141", "411131", "211412",
        "211214", "211232", "2331112",
    ];

    /// <summary>Code 39 characters as nine elements, N narrow and W wide.</summary>
    public static readonly IReadOnlyDictionary<char, string> Code39 = new Dictionary<char, string>
    {
        ['0'] = "NNNWWNWNN",
        ['1'] = "WNNWNNNNW",
        ['2'] = "NNWWNNNNW",
        ['3'] = "WNWWNNNNN",
        ['4'] = "NNNWWNNNW",
        ['5'] = "WNNWWNNNN",
        ['6'] = "NNWWWNNNN",
        ['7'] = "NNNWNNWNW",
        ['8'] = "WNNWNNWNN",
        ['9'] = "NNWWNNWNN",
        ['A'] = "WNNNNWNNW",
        ['B'] = "NNWNNWNNW",
        ['C'] = "WNWNNWNNN",
        ['D'] = "NNNNWWNNW",
        ['E'] = "WNNNWWNNN",
        ['F'] = "NNWNWWNNN",
        ['G'] = "NNNNNWWNW",
        ['H'] = "WNNNNWWNN",
        ['I'] = "NNWNNWWNN",
        ['J'] = "NNNNWWWNN",
        ['K'] = "WNNNNNNWW",
        ['L'] = "NNWNNNNWW",
        ['M'] = "WNWNNNNWN",
        ['N'] = "NNNNWNNWW",
        ['O'] = "WNNNWNNWN",
        ['P'] = "NNWNWNNWN",
        ['Q'] = "NNNNNNWWW",
        ['R'] = "WNNNNNWWN",
        ['S'] = "NNWNNNWWN",
        ['T'] = "NNNNWNWWN",
        ['U'] = "WWNNNNNNW",
        ['V'] = "NWWNNNNNW",
        ['W'] = "WWWNNNNNN",
        ['X'] = "NWNNWNNNW",
        ['Y'] = "WWNNWNNNN",
        ['Z'] = "NWWNWNNNN",
        ['-'] = "NWNNNNWNW",
        ['.'] = "WWNNNNWNN",
        [' '] = "NWWNNNWNN",
        ['$'] = "NWNWNWNNN",
        ['/'] = "NWNWNNNWN",
        ['+'] = "NWNNNWNWN",
        ['%'] = "NNNWNWNWN",
        ['*'] = "NWNNWNWNN",
    };

    /// <summary>Codabar characters as seven wide/narrow bits, one per bar and space starting with a bar.</summary>
    public static readonly IReadOnlyDictionary<char, string> Codabar = new Dictionary<char, string>
    {
        ['0'] = "0000011",
        ['1'] = "0000110",
        ['2'] = "0001001",
        ['3'] = "1100000",
        ['4'] = "0010010",
        ['5'] = "1000010",
        ['6'] = "0100001",
        ['7'] = "0100100",
        ['8'] = "0110000",
        ['9'] = "1001000",
        ['-'] = "0001100",
        ['$'] = "0011000",
        [':'] = "1000101",
        ['/'] = "1010001",
        ['.'] = "1010100",
        ['+'] = "0010101",
        ['A'] = "0011010",
        ['B'] = "0101001",
        ['C'] = "0001011",
        ['D'] = "0001110",
    };

    public static readonly string[] EanL =
    [
        "0001101", "0011001", "0010011", "0111101", "0100011",
        "0110001", "0101111", "0111011", "0110111", "0001011",
    ];

    public static readonly string[] EanG =
    [
        "0100111", "0110011", "0011011", "0100001", "0011101",
        "0111001", "0000101", "0010001", "0001001", "0010111",
    ];

    public static readonly string[] EanR =
    [
        "1110010", "1100110", "1101100", "1000010", "1011100",
        "1001110", "1010000", "1000100", "1001000", "1110100",
    ];

    /// <summary>Which of the L or G patterns the six left digits use, by the first digit.</summary>
    public static readonly string[] EanParity =
    [
        "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG",
        "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL",
    ];

    /// <summary>Interleaved 2 of 5 digit patterns as five wide/narrow bits.</summary>
    public static readonly string[] I2of5 =
    [
        "00110", "10001", "01001", "11000", "00101",
        "10100", "01100", "00011", "10010", "01010",
    ];
}
