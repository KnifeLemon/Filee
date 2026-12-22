// The one rule for what names a place in a file's metadata, by the field's name: what Remove location takes, whether
// ExifTool writes the copy or Filee's own code does, and what the Metadata window strikes through for it.

namespace Filee.Engines.Metadata;

internal static class PlaceNames
{
    /// <summary>
    /// Any spelling of GPS (a drone's "GpsLatitude"), any name with Location or Altitude in it (a video's
    /// "LocationInformation", XMP's "LocationCreatedCity"), and the address fields.
    /// </summary>
    public static bool IsPlace(string field) => IsPlaceAnywhere(field) || IsAddress(field);

    /// <summary>A name that says a place wherever it is, inside a structure too.</summary>
    public static bool IsPlaceAnywhere(string field) =>
        field.StartsWith("GPS", StringComparison.OrdinalIgnoreCase)
        || field.Contains("Location", StringComparison.Ordinal) || field.Contains("Altitude", StringComparison.Ordinal);

    /// <summary>A part of an address, as a field of its own: inside a structure it can be the photographer's.</summary>
    public static bool IsAddress(string field) => field is "City" or "State" or "Country" or "CountryCode" or "Sub-location" or "Province-State";
}
