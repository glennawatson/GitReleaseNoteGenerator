// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.CommandLine;
using System.Runtime.CompilerServices;

using GitReleaseNoteGenerator.Infrastructure;
using GitReleaseNoteGenerator.Services;

using Microsoft.Extensions.Logging;

namespace GitReleaseNoteGenerator.Commands;

/// <summary>
/// Wires the generate root command to its action. Decision logic lives in
/// <see cref="CommandOptionsFactory"/> and <see cref="CommandArgumentResolver"/>; this type
/// owns only the console/process side effects of execution.
/// </summary>
internal static partial class GenerateCommand
{
    /// <summary>The stderr message shown when no GitHub token was supplied.</summary>
    private const string TokenMissingMessage =
        "Error: GitHub token is required. Use --token or set GITHUB_TOKEN environment variable.";

    /// <summary>The stderr message shown when no release version was supplied.</summary>
    private const string VersionMissingMessage =
        "Error: Release version is required. Pass --release-version "
        + "(for example, compute it with nbgv in your pipeline).";

    /// <summary>The stderr message shown when the repository owner or name could not be determined.</summary>
    private const string RepositoryMissingMessage =
        "Error: Repository owner and name are required. Use --owner/--repo "
        + "or set GITHUB_REPOSITORY environment variable.";

    /// <summary>
    /// Gets or sets the factory used to construct the authenticated GitHub client from a token.
    /// Defaults to the real <see cref="GitHubClientFactory"/>; overridable as a seam so the
    /// end-to-end command flow can be driven against a fake transport in tests.
    /// </summary>
    internal static Func<string, IGitHubApi> ClientFactory { get; set; } = GitHubClientFactory.Create;

    /// <summary>Creates the root command with all options and its execution action.</summary>
    /// <returns>The configured root command.</returns>
    internal static RootCommand Create()
    {
        var options = CommandOptionsFactory.CreateOptions();
        var rootCommand = CommandOptionsFactory.CreateRootCommand(options);

        rootCommand.SetAction(async (parseResult, cancellationToken) => await ExecuteAsync(parseResult, options, cancellationToken).ConfigureAwait(false));

        return rootCommand;
    }

    /// <summary>Executes release note generation for parsed command-line input.</summary>
    /// <param name="parseResult">The parse result from the command-line invocation.</param>
    /// <param name="options">The configured command options.</param>
    /// <param name="cancellationToken">A token that cancels release discovery.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    private static async Task ExecuteAsync(ParseResult parseResult, GenerateCommandOptions options, CancellationToken cancellationToken)
    {
        using var loggerFactory = CreateLoggerFactory();
        var logger = loggerFactory.CreateLogger("GitReleaseNoteGenerator");

        try
        {
            Console.WriteLine("Starting release note generation...");

            var values = CommandArgumentResolver.ReadValues(parseResult, options);
            WriteCommandSummary(values);

            var arguments = await ValidateAndResolveArgumentsAsync(values, logger).ConfigureAwait(false);

            if (arguments is null)
            {
                return;
            }

            var releaseNotes = await GenerateReleaseNotesAsync(arguments, logger, cancellationToken).ConfigureAwait(false);

            await WriteReleaseNotesAsync(releaseNotes, arguments, logger).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogUnhandledError(logger, ex);
            Environment.ExitCode = 1;
            await Console.Error.WriteLineAsync($"Error: {ex.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Creates the logger factory used by command execution.</summary>
    /// <returns>The configured logger factory.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ILoggerFactory CreateLoggerFactory() =>
        LoggerFactory.Create(static builder =>
            builder.AddConsole().SetMinimumLevel(LogLevel.Information));

    /// <summary>Writes a summary of the command values to the console.</summary>
    /// <param name="values">The command values to summarize.</param>
    private static void WriteCommandSummary(GenerateCommandValues values)
    {
        Console.WriteLine($"Token present: {!string.IsNullOrEmpty(values.Token)}");
        Console.WriteLine($"Owner: {values.Owner ?? "(not set)"}");
        Console.WriteLine($"Repo: {values.Repo ?? "(not set)"}");
        Console.WriteLine($"Version: {values.Version ?? "(auto-detect)"}");
        Console.WriteLine($"Output file: {values.OutputFile?.FullName ?? "(none)"}");
    }

    /// <summary>Validates required command values and resolves values that can be inferred.</summary>
    /// <param name="values">The raw command values.</param>
    /// <param name="logger">The logger instance.</param>
    /// <returns>The resolved command arguments, or <see langword="null"/> when validation fails.</returns>
    private static async Task<GenerateCommandArguments?> ValidateAndResolveArgumentsAsync(
        GenerateCommandValues values,
        ILogger logger)
    {
        var status = CommandArgumentResolver.Validate(values);
        if (status != CommandValidationStatus.Valid)
        {
            await ReportValidationFailureAsync(status, logger).ConfigureAwait(false);
            return null;
        }

        return CommandArgumentResolver.CreateArguments(values);
    }

    /// <summary>Reports a validation failure to the log and standard error and sets the process exit code.</summary>
    /// <param name="status">The validation failure status.</param>
    /// <param name="logger">The logger instance.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    private static async Task ReportValidationFailureAsync(CommandValidationStatus status, ILogger logger)
    {
        switch (status)
        {
            case CommandValidationStatus.TokenMissing:
                {
                    LogTokenRequired(logger);
                    await Console.Error.WriteLineAsync(TokenMissingMessage).ConfigureAwait(false);
                    break;
                }

            case CommandValidationStatus.VersionMissing:
                {
                    LogVersionRequired(logger);
                    await Console.Error.WriteLineAsync(VersionMissingMessage).ConfigureAwait(false);
                    break;
                }

            default:
                {
                    LogRepoRequired(logger);
                    await Console.Error.WriteLineAsync(RepositoryMissingMessage).ConfigureAwait(false);
                    break;
                }
        }

        Environment.ExitCode = 1;
    }

    /// <summary>Generates release notes using the resolved command arguments.</summary>
    /// <param name="arguments">The resolved command arguments.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="cancellationToken">A token that cancels release discovery.</param>
    /// <returns>The generated release notes.</returns>
    private static async Task<string> GenerateReleaseNotesAsync(GenerateCommandArguments arguments, ILogger logger, CancellationToken cancellationToken)
    {
        Console.WriteLine(
            $"Generating release notes for {arguments.Owner}/{arguments.Repo} version {arguments.Version}...");

        var client = ClientFactory(arguments.Token);
        var generator = new ReleaseNoteGenerator(client, logger);

        var releaseNotes = await generator.GenerateAsync(
            arguments.Owner,
            arguments.Repo,
            arguments.Version,
            arguments.BaseRef,
            arguments.HeadRef,
            new(arguments.TagPrefix, arguments.ReleaseTag),
            cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"Release notes generated ({releaseNotes.Length} characters)");

        return releaseNotes;
    }

    /// <summary>Writes generated release notes to the configured outputs.</summary>
    /// <param name="releaseNotes">The generated release notes.</param>
    /// <param name="arguments">The resolved command arguments.</param>
    /// <param name="logger">The logger instance.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    private static async Task WriteReleaseNotesAsync(
        string releaseNotes,
        GenerateCommandArguments arguments,
        ILogger logger)
    {
        OutputWriter.WriteToStdout(releaseNotes);

        if (arguments.OutputFile is not null)
        {
            await OutputWriter.WriteToFileAsync(releaseNotes, arguments.OutputFile, logger).ConfigureAwait(false);
            Console.WriteLine($"Written to {arguments.OutputFile.FullName}");
        }

        if (!arguments.GitHubOutput)
        {
            return;
        }

        await OutputWriter.WriteToGitHubOutputAsync(releaseNotes, arguments.OutputName, logger)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Logs that the GitHub token was not provided.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "GitHub token is required. Use --token or set GITHUB_TOKEN environment variable")]
    private static partial void LogTokenRequired(ILogger logger);

    /// <summary>
    /// Logs that the repository owner and name were not provided.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Repository owner and name are required. Use --owner/--repo or set GITHUB_REPOSITORY env var")]
    private static partial void LogRepoRequired(ILogger logger);

    /// <summary>
    /// Logs that the release version was not provided.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Release version is required. Pass --release-version")]
    private static partial void LogVersionRequired(ILogger logger);

    /// <summary>
    /// Logs an unhandled error during release note generation.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    /// <param name="exception">The exception that occurred.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Release note generation failed")]
    private static partial void LogUnhandledError(ILogger logger, Exception exception);
}
