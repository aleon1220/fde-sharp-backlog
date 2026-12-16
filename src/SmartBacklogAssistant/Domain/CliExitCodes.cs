using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Domain;

/// <summary>
/// Semantic process exit codes emitted by headless CLI commands for deterministic CI/CD automation.
/// </summary>
public static class CliExitCodes
{
    public const int Success = 0;
    public const int RuntimeFailure = 1;
    public const int ValidationFailure = 2;
    public const int MissingCredentials = 3;
    public const int Interrupted = 130;

    public static int ResolveExitCode(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        return ex switch
        {
            OperationCanceledException oce when oce.InnerException is not TimeoutException => Interrupted,
            MissingCredentialsException => MissingCredentials,
            ApiKeyValidationException keyEx => keyEx.ExitCode,
            ArgumentException => ValidationFailure,
            _ => RuntimeFailure
        };
    }
}

/// <summary>
/// Thrown when required AI provider credentials are absent in non-interactive execution mode (exit code 3).
/// </summary>
public sealed class MissingCredentialsException : InvalidOperationException
{
    public string? ProviderCode { get; }

    public string? ActionableHint { get; }

    public MissingCredentialsException(
        string message,
        string? providerCode = null,
        string? actionableHint = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ProviderCode = providerCode;
        ActionableHint = actionableHint;
    }
}
