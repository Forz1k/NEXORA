namespace Nexora.Core;

public enum QaExecutionScope { HostedIsolated, LocalSecondary }
public sealed record ShellRoute(string Id, string Module, bool Visible);
public sealed record ShellQaCommand(string Flag, string Module, QaExecutionScope Scope);

/// <summary>Separate module contributions from the shared shell; no modules are loaded here.</summary>
public sealed class ShellComposition
{
    private readonly Dictionary<string, ShellRoute> routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ShellQaCommand> commands = new(StringComparer.OrdinalIgnoreCase);

    public ShellComposition(IEnumerable<ShellRoute> routeDeclarations, IEnumerable<ShellQaCommand> qaDeclarations)
    {
        foreach (var route in routeDeclarations)
        {
            if (!Slug(route.Id) || !Slug(route.Module) || !routes.TryAdd(route.Id, route))
                throw new InvalidOperationException("Invalid or duplicate route registration.");
        }
        foreach (var command in qaDeclarations)
        {
            if (command.Flag is null || !command.Flag.StartsWith("--qa-", StringComparison.Ordinal) || !Slug(command.Flag[5..]) ||
                !Slug(command.Module) || !Enum.IsDefined(command.Scope) || !commands.TryAdd(command.Flag, command))
                throw new InvalidOperationException("Invalid or duplicate QA registration.");
        }
    }

    public ShellRoute? FindVisible(string id) =>
        routes.TryGetValue(id, out var route) && route.Visible ? route : null;

    // A caller must still check its actual OS, desktop, focus, isolation, and app arguments.
    public ShellQaCommand? MatchQa(string flag, QaExecutionScope requested) =>
        commands.TryGetValue(flag, out var command) && command.Scope == requested &&
        command.Flag.Equals(flag, StringComparison.Ordinal) ? command : null;

    private static bool Slug(string? value) =>
        value is { Length: > 0 and <= 48 } && value[0] is >= 'a' and <= 'z' &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
