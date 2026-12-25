// How 3D models are read: the tessellation of STEP imports and the unit of files that don't say theirs.

using System.Text.Json.Serialization;
using Filee.Core.Settings;

namespace Filee.Core.Presets;

/// <summary>How closely the generated mesh follows the STEP surfaces.</summary>
public enum MeshQuality
{
    /// <summary>Default balance of detail and file size.</summary>
    Normal = 0,
    /// <summary>Fewer triangles for a smaller mesh.</summary>
    Coarse,
    /// <summary>More triangles for smoother curved surfaces.</summary>
    Fine,
}

/// <summary>The length the numbers of a 3D file without a unit are in.</summary>
public enum ModelUnit
{
    Millimetre,
    Centimetre,
    Metre,
    Inch,
}

/// <summary>Options for reading 3D models.</summary>
public sealed class ModelOptions
{
    /// <summary>Unknown choices from a newer Filee use <see cref="Presets.MeshQuality.Normal"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<MeshQuality>))]
    public MeshQuality MeshQuality { get; set; }

    /// <summary>
    /// The unit of files that don't say theirs (STL, OBJ, PLY, 3DS; #2303). Unknown choices from a newer Filee use
    /// <see cref="ModelUnit.Millimetre"/>.
    /// </summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<ModelUnit>))]
    public ModelUnit FileUnit { get; set; }

    /// <summary>Copies the options for editing independently.</summary>
    public ModelOptions Clone() => (ModelOptions)MemberwiseClone();
}
