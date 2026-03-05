namespace NuvaFile.Infrastructure.Extraction;

public sealed record CommandResult(bool Success, bool TimedOut, int ExitCode, string StandardOutput, string StandardError)
{
    public static CommandResult Timeout() => new(false, true, -1, string.Empty, string.Empty);
}
