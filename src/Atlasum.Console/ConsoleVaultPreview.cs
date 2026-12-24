using Atlasum.Application.Vault;
using Atlasum.Infrastructure.Vault;

namespace Atlasum.ConsoleApp;

/// <summary>
/// Runs an explicit, short-lived Vault preview command without exposing secrets in arguments or logs.
/// </summary>
public static class ConsoleVaultPreview
{
    /// <summary>
    /// Gets whether the command is owned by the Vault preview boundary.
    /// </summary>
    public static bool IsVaultCommand(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], "vault", StringComparison.Ordinal);

    /// <summary>
    /// Runs an explicitly unlocked preview and always locks before returning.
    /// </summary>
    public static int Run(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        Func<char[]> passwordReader)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(passwordReader);

        if (args.Count != 3 || !string.Equals(args[1], "preview", StringComparison.Ordinal))
        {
            error.WriteLine("Usage: atlasum vault preview <vault-path>");
            return 2;
        }

        char[]? password = null;
        try
        {
            password = passwordReader();
            using var provider = LocalVaultPreviewProvider.Open(args[2], password);
            var service = new VaultPreviewService(provider);
            output.WriteLine("Unlocked Vault preview. Vault will be locked before command exit.");
            foreach (var item in service.List())
            {
                output.WriteLine($"{item.Name}\t{item.Length} bytes");
            }

            return 0;
        }
        catch (Exception exception) when (
            exception is Atlasum.Vault.VaultException
            or ArgumentException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            error.WriteLine($"Vault preview failed: {exception.Message}");
            return 1;
        }
        finally
        {
            if (password is not null)
            {
                Array.Clear(password);
            }
        }
    }

    /// <summary>
    /// Reads a password without echoing terminal characters.
    /// </summary>
    public static char[] ReadPasswordFromConsole()
    {
        System.Console.Error.Write("Vault password: ");
        var buffer = new char[1024];
        var length = 0;
        try
        {
            while (true)
            {
                var key = System.Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                {
                    System.Console.Error.WriteLine();
                    var password = new char[length];
                    Array.Copy(buffer, password, length);
                    return password;
                }

                if (key.Key == ConsoleKey.Backspace && length > 0)
                {
                    buffer[--length] = '\0';
                    continue;
                }

                if (!char.IsControl(key.KeyChar) && length < buffer.Length)
                {
                    buffer[length++] = key.KeyChar;
                }
            }
        }
        finally
        {
            Array.Clear(buffer);
        }
    }

    /// <summary>
    /// Writes Vault command help without mentioning password arguments.
    /// </summary>
    public static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: atlasum vault preview <vault-path>");
    }
}
