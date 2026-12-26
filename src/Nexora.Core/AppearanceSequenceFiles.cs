namespace Nexora.Core;

// Explicit single-file selection only, not a discovery/autoload service.
internal static class AppearanceSequenceFiles
{
    internal const string Extension = ".nexora-sequence.json";
    internal static AppearanceSequence? Import(string selectedPath) =>
        selectedPath.EndsWith(Extension,StringComparison.OrdinalIgnoreCase) &&
        ModeProfileFiles.ReadLocalJson(selectedPath,AppearanceSequence.MaximumBytes) is { } data
            ? AppearanceSequence.Import(data) : null;

    internal static bool ExportNew(string selectedPath, AppearanceSequence sequence) =>
        selectedPath.EndsWith(Extension,StringComparison.OrdinalIgnoreCase) &&
        ModeProfileFiles.ExportNewJson(selectedPath,sequence.Export(),AppearanceSequence.MaximumBytes);
}
