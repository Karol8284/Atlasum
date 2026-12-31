namespace Atlasum.Restic.Tests;

[AttributeUsage(AttributeTargets.Method)]
public class ResticFactAttribute : FactAttribute
{
    public ResticFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ATLASUM_RESTIC_PATH")))
        {
            Skip = "Set ATLASUM_RESTIC_PATH to run integration tests against the real restic executable.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "This test requires the Windows Credential Manager.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsResticFactAttribute : ResticFactAttribute
{
    public WindowsResticFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The locked-file scenario is Windows-specific.";
        }
    }
}
