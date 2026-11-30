// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using GitReleaseNoteGenerator.Infrastructure;

using Microsoft.Extensions.Logging.Abstractions;

namespace GitReleaseNoteGenerator.Tests.Services;

/// <summary>Tests for <see cref="OutputWriter"/>. These tests mutate the GITHUB_OUTPUT environment variable and must not run in parallel.</summary>
[NotInParallel]
public class OutputWriterTests
{
    /// <summary>The GITHUB_OUTPUT environment variable name.</summary>
    private const string OutputEnv = "GITHUB_OUTPUT";

    /// <summary>Tests that WriteToFileAsync creates a file with the expected content.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task WriteToFileAsyncCreatesFileWithContent()
    {
        var tempFile = CreateTempFilePath();
        try
        {
            var fileInfo = new FileInfo(tempFile);
            const string Content = "## Release Notes\n\nSome content here.";

            await OutputWriter.WriteToFileAsync(Content, fileInfo, NullLogger.Instance);

            var result = await File.ReadAllTextAsync(tempFile);
            await Assert.That(result).IsEqualTo(Content);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    /// <summary>Tests that WriteToGitHubOutputAsync writes heredoc format to the output file.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task WriteToGitHubOutputAsyncWritesHeredocFormat()
    {
        var tempFile = CreateTempFilePath();
        try
        {
            await File.WriteAllTextAsync(tempFile, string.Empty);
            Environment.SetEnvironmentVariable(OutputEnv, tempFile);

            const string Content = "## What's Changed\n\nSome changes.";
            await OutputWriter.WriteToGitHubOutputAsync(Content, "changelog", NullLogger.Instance);

            var result = await File.ReadAllTextAsync(tempFile);

            await Assert.That(result).Contains("changelog<<ghadelimiter_");
            await Assert.That(result).Contains("## What's Changed");
            await Assert.That(result).Contains("Some changes.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(OutputEnv, null);
            File.Delete(tempFile);
        }
    }

    /// <summary>Tests that WriteToGitHubOutputAsync does nothing when GITHUB_OUTPUT is not set.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task WriteToGitHubOutputAsyncWithNoEnvVarDoesNothing()
    {
        Environment.SetEnvironmentVariable(OutputEnv, null);

        // Should not throw
        await OutputWriter.WriteToGitHubOutputAsync("content", "changelog", NullLogger.Instance);
    }

    /// <summary>Creates a unique temporary file path without using the insecure <c>Path.GetTempFileName()</c>.</summary>
    /// <returns>A path to a not-yet-existing file in the temporary directory.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string CreateTempFilePath() => Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
}
