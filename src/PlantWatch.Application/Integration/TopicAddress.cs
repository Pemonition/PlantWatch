namespace PlantWatch.Application.Integration;

/// <summary>
/// Parses the <c>plantwatch/{machineCode}/{channel}</c> topic structure from ADR 0004.
/// </summary>
public static class TopicAddress
{
    /// <summary>Topic prefix shared by every PlantWatch topic.</summary>
    public const string Root = "plantwatch";

    /// <summary>
    /// Splits <paramref name="address"/> into machine code and channel suffix, or returns false
    /// when it is not a three-segment PlantWatch topic.
    /// </summary>
    public static bool TryParse(string address, out string machineCode, out string channel)
    {
        machineCode = string.Empty;
        channel = string.Empty;

        string[] segments = address.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length != 3 || !string.Equals(segments[0], Root, StringComparison.Ordinal))
        {
            return false;
        }

        machineCode = segments[1];
        channel = segments[2];
        return true;
    }

    /// <summary>Whether <paramref name="address"/> is a PlantWatch topic on <paramref name="expectedChannel"/>.</summary>
    public static bool IsChannel(string address, string expectedChannel) =>
        TryParse(address, out _, out string channel)
        && string.Equals(channel, expectedChannel, StringComparison.Ordinal);
}
