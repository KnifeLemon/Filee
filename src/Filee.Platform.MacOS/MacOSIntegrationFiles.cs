using System.Xml.Linq;

namespace Filee.Platform.MacOS;

internal static class MacOSIntegrationFiles
{
    internal const string AgentLabel = "com.filee.app";

    internal static string LaunchAgent(string executablePath) => Plist(Dict(
        ("Label", AgentLabel),
        ("AssociatedBundleIdentifiers", Array(AgentLabel)),
        ("ProgramArguments", Array(executablePath, "--background")),
        ("LimitLoadToSessionType", "Aqua"),
        ("RunAtLoad", true),
        ("KeepAlive", false)));

    /// <summary><c>SMAppServiceStatusEnabled</c>: the agent runs at sign-in.</summary>
    internal const long StatusEnabled = 1;

    /// <summary><c>SMAppServiceStatusRequiresApproval</c>: Allow in the Background is off for the agent.</summary>
    internal const long StatusRequiresApproval = 2;

    /// <summary>
    /// What an <c>SMAppServiceStatus</c> for the LaunchAgent says about starting at sign-in: on for enabled, off for
    /// requires approval, and null (the setting stands) for not registered, not found or anything newer.
    /// </summary>
    internal static bool? StartsAtSignIn(long status) => status switch
    {
        StatusEnabled => true,
        StatusRequiresApproval => false,
        _ => null,
    };

    /// <summary>
    /// The service's entry in the pbs NSServicesStatus preferences: "bundle id - menu title - message", quoted for
    /// defaults, which reads the key as a property list string.
    /// </summary>
    internal static string ServiceStatusKey =>
        $"\"com.filee.app - {MacOSServicesProvider.MenuItem} - {MacOSServicesProvider.Message}\"";

    /// <summary>On or off in the right-click menu and the Services menu, as System Settings writes it.</summary>
    internal static string ServiceStatus(bool enabled)
    {
        var on = enabled ? 1 : 0;
        return $"{{ \"enabled_context_menu\" = {on}; \"enabled_services_menu\" = {on}; " +
               $"\"presentation_modes\" = {{ \"ContextMenu\" = {on}; \"ServicesMenu\" = {on}; }}; }}";
    }

    private static string Plist(XElement dictionary) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), dictionary));

    private static XElement Dict(params (string Key, object Value)[] entries) => new("dict",
        entries.SelectMany(entry => new[] { new XElement("key", entry.Key), Value(entry.Value) }));

    private static XElement Array(params object[] values) => new("array", values.Select(Value));

    private static XElement Value(object value) => value switch
    {
        XElement element => element,
        bool flag => new XElement(flag ? "true" : "false"),
        int number => new XElement("integer", number),
        string text => new XElement("string", text),
        _ => throw new ArgumentException("Unsupported property-list value.", nameof(value)),
    };
}
