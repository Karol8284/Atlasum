namespace Atlasum.ConsoleApp;

internal sealed record StartupArguments(IReadOnlyList<string> CommandArguments, string? DatabasePath)
{
    public static StartupArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var commandArguments = new List<string>();
        string? databasePath = null;

        for (var index = 0; index < args.Count; index++)
        {
            if (!string.Equals(args[index], "--database", StringComparison.OrdinalIgnoreCase))
            {
                commandArguments.Add(args[index]);
                continue;
            }

            if (databasePath is not null || index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                throw new ArgumentException("Usage: atlasum [--database <path>] <command>");
            }

            databasePath = Path.GetFullPath(args[++index]);
        }

        return new StartupArguments(commandArguments, databasePath);
    }
}