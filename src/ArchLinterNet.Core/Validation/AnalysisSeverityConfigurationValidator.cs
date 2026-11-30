namespace ArchLinterNet.Core.Validation;

internal static class AnalysisSeverityConfigurationValidator
{
    internal static void EnsureValid(string value, string settingName)
    {
        if (value is not ("error" or "warn" or "off"))
        {
            throw new InvalidOperationException($"Invalid {settingName}: {value}. Use 'error', 'warn', or 'off'.");
        }
    }
}
