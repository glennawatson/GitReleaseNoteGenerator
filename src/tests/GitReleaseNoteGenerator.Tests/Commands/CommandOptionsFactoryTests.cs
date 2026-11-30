// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using GitReleaseNoteGenerator.Commands;

namespace GitReleaseNoteGenerator.Tests.Commands;

/// <summary>Tests for <see cref="CommandOptionsFactory"/>.</summary>
public class CommandOptionsFactoryTests
{
    /// <summary>Tests that the output-name option defaults to the changelog name.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task CreateRootCommandAppliesOutputNameDefault()
    {
        var options = CommandOptionsFactory.CreateOptions();
        var root = CommandOptionsFactory.CreateRootCommand(options);

        var parseResult = root.Parse([]);

        await Assert.That(parseResult.GetValue(options.OutputNameOption)).IsEqualTo(CommandOptionsFactory.DefaultOutputName);
    }

    /// <summary>Tests that the root command parses the known options into their values.</summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    [Test]
    public async Task CreateRootCommandParsesProvidedOptions()
    {
        var options = CommandOptionsFactory.CreateOptions();
        var root = CommandOptionsFactory.CreateRootCommand(options);

        var parseResult = root.Parse(["--token", "tok", "--owner", "own", "--repo", "rep", "--github-output"]);

        await Assert.That(parseResult.GetValue(options.TokenOption)).IsEqualTo("tok");
        await Assert.That(parseResult.GetValue(options.OwnerOption)).IsEqualTo("own");
        await Assert.That(parseResult.GetValue(options.RepoOption)).IsEqualTo("rep");
        await Assert.That(parseResult.GetValue(options.GitHubOutputOption)).IsTrue();
    }
}
