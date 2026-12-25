// The tessellation choice for STEP imports.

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

/// <summary>Options for turning a solid STEP model into a mesh.</summary>
public sealed class ModelOptions
{
    /// <summary>Unknown choices from a newer Filee use <see cref="Presets.MeshQuality.Normal"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<MeshQuality>))]
    public MeshQuality MeshQuality { get; set; }

    /// <summary>Copies the options for editing independently.</summary>
    public ModelOptions Clone() => (ModelOptions)MemberwiseClone();
}
