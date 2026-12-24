// Ready-made presets for the ported machine embroidery formats.

namespace Filee.Core.Presets;

/// <summary>One Settings → Presets → Add entry per additional embroidery format.</summary>
public static class EmbroideryFormatPresets
{
    public static List<Preset> All() =>
    [
        new() { Id = "to-10o", Name = "Toyota 10o", TargetFormat = "10o" },
        new() { Id = "to-101", Name = "Mitsubishi HD", TargetFormat = "101" },
        new() { Id = "to-a100", Name = "Toyota A100", TargetFormat = "a100" },
        new() { Id = "to-bro", Name = "Brother BRO", TargetFormat = "bro" },
        new() { Id = "to-csd", Name = "Singer CSD", TargetFormat = "csd" },
        new() { Id = "to-emb-dat", Name = "Barudan DAT (Embroidery)", TargetFormat = "emb-dat" },
        new() { Id = "to-dsb", Name = "Barudan DSB", TargetFormat = "dsb" },
        new() { Id = "to-dsz", Name = "ZSK DSZ", TargetFormat = "dsz" },
        new() { Id = "to-emd", Name = "Elna EMD", TargetFormat = "emd" },
        new() { Id = "to-exp", Name = "Melco EXP", TargetFormat = "exp" },
        new() { Id = "to-exy", Name = "EXY", TargetFormat = "exy" },
        new() { Id = "to-fxy", Name = "Fortron FXY", TargetFormat = "fxy" },
        new() { Id = "to-gt", Name = "Gold Thread GT", TargetFormat = "gt" },
        new() { Id = "to-hus", Name = "Husqvarna Viking HUS", TargetFormat = "hus" },
        new() { Id = "to-inb", Name = "INB", TargetFormat = "inb" },
        new() { Id = "to-iqp", Name = "Intelliquilter IQP", TargetFormat = "iqp" },
        new() { Id = "to-emb-jefplus", Name = "Janome JEF+", TargetFormat = "emb-jefplus" },
        new() { Id = "to-emb-jpx", Name = "Janome JPX (Embroidery)", TargetFormat = "emb-jpx" },
        new() { Id = "to-ksm", Name = "Pfaff KSM", TargetFormat = "ksm" },
        new() { Id = "to-m3", Name = "Juki AMS M3", TargetFormat = "m3" },
        new() { Id = "to-max", Name = "Pfaff MAX", TargetFormat = "max" },
        new() { Id = "to-mit", Name = "Mitsubishi MIT", TargetFormat = "mit" },
        new() { Id = "to-new", Name = "NEW", TargetFormat = "new" },
        new() { Id = "to-pcq", Name = "Pfaff PCQ", TargetFormat = "pcq" },
        new() { Id = "to-pcm", Name = "Pfaff PCM", TargetFormat = "pcm" },
        new() { Id = "to-pcs", Name = "Pfaff PCS", TargetFormat = "pcs" },
        new() { Id = "to-emb-pcd", Name = "Pfaff PCD (Embroidery)", TargetFormat = "emb-pcd" },
        new() { Id = "to-pec", Name = "Brother PEC", TargetFormat = "pec" },
        new() { Id = "to-phb", Name = "Brother PHB", TargetFormat = "phb" },
        new() { Id = "to-phc", Name = "Brother PHC", TargetFormat = "phc" },
        new() { Id = "to-pmu", Name = "Proel ProWin PMU", TargetFormat = "pmu" },
        new() { Id = "to-pum", Name = "Proel ProFlex PUM", TargetFormat = "pum" },
        new() { Id = "to-sew", Name = "Janome SEW", TargetFormat = "sew" },
        new() { Id = "to-sef", Name = "Wings SEF", TargetFormat = "sef" },
        new() { Id = "to-shv", Name = "Husqvarna Viking SHV", TargetFormat = "shv" },
        new() { Id = "to-emb-spx", Name = "Singer SPX (Embroidery)", TargetFormat = "emb-spx" },
        new() { Id = "to-sst", Name = "Sunstar SST", TargetFormat = "sst" },
        new() { Id = "to-stc", Name = "Sunstar STC", TargetFormat = "stc" },
        new() { Id = "to-stx", Name = "Sunstar STX", TargetFormat = "stx" },
        new() { Id = "to-emb-tap", Name = "Happy TAP", TargetFormat = "emb-tap" },
        new() { Id = "to-tbf", Name = "Tajima TBF", TargetFormat = "tbf" },
        new() { Id = "to-u01", Name = "Barudan U01", TargetFormat = "u01" },
        new() { Id = "to-vip", Name = "Pfaff VIP", TargetFormat = "vip" },
        new() { Id = "to-vp3", Name = "Pfaff VP3", TargetFormat = "vp3" },
        new() { Id = "to-vp4", Name = "Pfaff VP4", TargetFormat = "vp4" },
        new() { Id = "to-xxx", Name = "Singer XXX", TargetFormat = "xxx" },
        new() { Id = "to-z01", Name = "ZSK TC Z01", TargetFormat = "z01" },
        new() { Id = "to-zhs", Name = "Zangs ZHS", TargetFormat = "zhs" },
        new() { Id = "to-zxy", Name = "Zangs ZXY", TargetFormat = "zxy" },

        // Output-only embroidery ids avoid colliding with existing image, video and audio extensions.
    ];
}
