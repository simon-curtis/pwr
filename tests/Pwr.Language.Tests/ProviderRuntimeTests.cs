using Pwr.Language.Runtime;
using Pwr.Language.Runtime.Providers;

namespace Pwr.Language.Tests;

public sealed class ProviderRuntimeTests
{
    [Test]
    public async Task DefaultProvidersAndDrivesAreSessionLocal()
    {
        var first = new EvaluationSession();
        var second = new EvaluationSession();

        await Assert.That(first.Providers.GetLocation().ProviderPath).IsEqualTo(Environment.CurrentDirectory);
        await Assert.That(first.Providers.GetLocation().ProviderName).IsEqualTo("FileSystem");

        await Assert.That(first.Providers.GetProviders().Select(provider => provider.Name))
            .Contains("FileSystem").And.Contains("Environment").And.Contains("Variable")
            .And.Contains("Function").And.Contains("Alias").And.Contains("Registry")
            .And.Contains("Certificate");
        first.Providers.SetLocation("FileSystem::" + Path.GetTempPath(), literal: true);
        await Assert.That(first.Providers.GetLocation().ProviderPath)
            .IsNotEqualTo(second.Providers.GetLocation().ProviderPath);
        await Assert.That(Environment.CurrentDirectory).IsNotEqualTo(Path.GetTempPath());
    }

    [Test]
    public async Task FileSystemDriveConstrainsParentTraversalAndWildcards()
    {
        using var fixture = new TemporaryProviderRoot();
        File.WriteAllText(Path.Combine(fixture.Path, "one.txt"), "one");
        File.WriteAllText(Path.Combine(fixture.Path, "two.txt"), "two");
        File.WriteAllText(Path.Combine(fixture.Path, "literal[1].txt"), "brackets");
        var providers = fixture.CreateSession().Providers;

        await Assert.That(providers.ResolvePaths("T:/*.txt").Count).IsEqualTo(3);
        await Assert.That(providers.ResolvePaths("T:/literal[1].txt", literal: true).Count).IsEqualTo(1);
        var exception = Assert.Throws<ProviderException>(() => providers.ResolvePath("T:/../outside", allowNonexistent: true));
        await Assert.That(exception.Error.Id).IsEqualTo("PathOutsideDriveRoot");
    }

    [Test]
    public async Task FileSystemDriveRejectsSymlinkEscapeWhenSupported()
    {
        using var fixture = new TemporaryProviderRoot();
        var outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "pwr-provider-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            var link = System.IO.Path.Combine(fixture.Path, "escape");
            CreateDirectoryLink(link, outside);
            var providers = fixture.CreateSession().Providers;

            var exception = Assert.Throws<ProviderException>(() => providers.ResolvePath("T:/escape", literal: true));
            await Assert.That(exception.Error.Id).IsEqualTo("PathOutsideDriveRoot");
            await Assert.That(Assert.Throws<ProviderException>(() => providers.ResolvePaths("T:/esc*")).Error.Id)
                .IsEqualTo("PathOutsideDriveRoot");
            await Assert.That(Assert.Throws<ProviderException>(() => providers.GetChildren("T:/", recurse: true)).Error.Id)
                .IsEqualTo("PathOutsideDriveRoot");
        }
        finally
        {
            Directory.Delete(System.IO.Path.Combine(fixture.Path, "escape"));
            Directory.Delete(outside, recursive: true);
        }
    }

    [Test]
    public async Task PreviouslyResolvedPathsAreCheckedAgainBeforeReading()
    {
        using var fixture = new TemporaryProviderRoot();
        using var outside = new TemporaryProviderRoot();
        var link = Path.Combine(fixture.Path, "changed");
        Directory.CreateDirectory(link);
        File.WriteAllText(Path.Combine(link, "value.txt"), "inside");
        File.WriteAllText(Path.Combine(outside.Path, "value.txt"), "outside");
        var path = fixture.CreateSession().Providers.ResolvePath("T:/changed/value.txt", literal: true);
        File.Delete(Path.Combine(link, "value.txt"));
        Directory.Delete(link);
        CreateDirectoryLink(link, outside.Path);
        try
        {
            var content = (IContentProvider)path.Provider;
            var exception = Assert.Throws<ProviderException>(() => _ = content.ReadContent(path).ToArray());
            await Assert.That(exception.Error.Id).IsEqualTo("PathOutsideDriveRoot");
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Test]
    public async Task FileContentPropertiesUnicodeAndOrderedFailuresWork()
    {
        using var fixture = new TemporaryProviderRoot();
        var session = fixture.CreateSession();
        var path = "T:/日本語.txt";
        session.Providers.WriteContent(path, ["α", "β"]);

        await Assert.That(session.Providers.ReadContent(path).Cast<string>()).IsEquivalentTo(["α", "β"]);
        await Assert.That(session.Providers.GetProperties(path)["Length"]).IsNotNull();
        var results = session.Providers.GetItems([path, "T:/missing", path]);
        await Assert.That(results.Select(result => result.Succeeded)).IsEquivalentTo([true, false, true]);
        await Assert.That(results[0].Sequence).IsLessThan(results[1].Sequence);
        await Assert.That(results[1].Sequence).IsLessThan(results[2].Sequence);
        await Assert.That(results[1].Error!.Id).IsEqualTo("PathNotFound");
    }

    [Test]
    public async Task EnvironmentAndVariableProvidersReflectLiveState()
    {
        var session = new EvaluationSession();
        var environmentName = "PWR_PROVIDER_" + Guid.NewGuid().ToString("N");
        try
        {
            session.Providers.WriteContent($"Env:{environmentName}", ["live"]);
            session.SetVariableValue("answer", 42L);

            await Assert.That(Environment.GetEnvironmentVariable(environmentName)).IsEqualTo("live");
            await Assert.That(session.Providers.ReadContent("Variable:answer").Single()).IsEqualTo(42L);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, null);
        }
    }

    [Test]
    public async Task DriveRemovalRejectsCurrentDriveAndCancellationStopsEnumeration()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.SetLocation("T:/", literal: true);

        var exception = Assert.Throws<ProviderException>(() => providers.RemoveDrive("T"));
        await Assert.That(exception.Error.Id).IsEqualTo("DriveInUse");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => providers.GetChildren("T:/", cancellationToken: cancellation.Token));
    }

    [Test]
    public async Task NonFilesystemLocationsRetainProviderSyntax()
    {
        var session = new EvaluationSession();
        var location = session.Providers.SetLocation("Env:", literal: true);

        await Assert.That(location.DisplayPath).IsEqualTo("Env:");
        await Assert.That(session.Providers.GetNativeWorkingDirectory()).IsEqualTo(Environment.CurrentDirectory);
        await Assert.That(session.Providers.ResolvePath("Variable::LASTEXITCODE").Provider.Name)
            .IsEqualTo("Variable");
    }

    [Test]
    public async Task NativeLocationSurvivesSwitchingToAnotherProvider()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.SetLocation("T:/");
        providers.SetLocation("Env:");
        await Assert.That(providers.GetNativeWorkingDirectory()).IsEqualTo(fixture.Path);
        await Assert.That(Environment.CurrentDirectory).IsNotEqualTo(fixture.Path);
    }

    [Test]
    public async Task HiddenChildrenRequireForceAndContainersPreserveExistingContents()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.CreateContainer("T:/nested");
        providers.WriteContent("T:/nested/content.txt", ["retained"]);
        providers.CreateContainer("T:/nested", force: true);
        await Assert.That(providers.ReadContent("T:/nested/content.txt").Single()).IsEqualTo("retained");
        var hiddenName = OperatingSystem.IsWindows() ? "hidden.txt" : ".hidden.txt";
        var hidden = Path.Combine(fixture.Path, hiddenName);
        File.WriteAllText(hidden, "hidden");
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden);
        await Assert.That(providers.GetChildren("T:/").Select(item => item.Name).Contains(hiddenName)).IsFalse();
        await Assert.That(providers.GetChildren("T:/", force: true).Select(item => item.Name).Contains(hiddenName)).IsTrue();
        await Assert.That(providers.GetItems(["T:/absent*.txt"]).Count).IsEqualTo(0);
    }

    [Test]
    public async Task WildcardsExpandDirectorySegmentsAndPreserveLiteralEscapes()
    {
        using var fixture = new TemporaryProviderRoot();
        Directory.CreateDirectory(Path.Combine(fixture.Path, "branch1"));
        Directory.CreateDirectory(Path.Combine(fixture.Path, "branch2"));
        File.WriteAllText(Path.Combine(fixture.Path, "branch1", "a.txt"), "first");
        File.WriteAllText(Path.Combine(fixture.Path, "branch2", "b.txt"), "second");
        File.WriteAllText(Path.Combine(fixture.Path, "literal[1].txt"), "brackets");
        File.WriteAllText(Path.Combine(fixture.Path, "literal`[1].txt"), "backtick");
        var providers = fixture.CreateSession().Providers;

        await Assert.That(providers.ResolvePaths("T:/branch[1-2]/[ab].txt").Count).IsEqualTo(2);
        await Assert.That(providers.ResolvePaths("T:/branch[1-2]/[`a`b].txt").Count).IsEqualTo(2);
        await Assert.That(providers.ReadContent("T:/literal`[1`].txt").Single()).IsEqualTo("brackets");
        await Assert.That(providers.ReadContent("T:/literal`[1].txt", literal: true).Single()).IsEqualTo("backtick");
        await Assert.That(providers.ResolvePaths("T:/branch*/missing*.txt").Count).IsEqualTo(0);
        await Assert.That(Assert.Throws<ProviderException>(() => providers.ResolvePaths("T:/missing")).Error.Id)
            .IsEqualTo("PathNotFound");
    }

    [Test]
    public async Task CancelledWritesDoNotTruncateFilesOrChangeSessionState()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.WriteContent("T:/retained.txt", ["original"]);
        providers.WriteContent("Variable:retained", [42L]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => providers.WriteContent("T:/retained.txt", ["changed"],
            cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => providers.ClearContent("T:/retained.txt", cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => providers.WriteContent("Variable:retained", [0L],
            cancellationToken: cancellation.Token));
        await Assert.That(providers.ReadContent("T:/retained.txt").Single()).IsEqualTo("original");
        await Assert.That(providers.ReadContent("Variable:retained").Single()).IsEqualTo(42L);
    }

    [Test]
    public async Task StreamingContentReleasesFileOnEarlyStopAndMapsDeferredErrors()
    {
        using var fixture = new TemporaryProviderRoot();
        var providers = fixture.CreateSession().Providers;
        providers.WriteContent("T:/stream.txt", ["one", "two", "three"]);
        await Assert.That(providers.EnumerateContent("T:/stream.txt").Take(1).Single()).IsEqualTo("one");
        using (File.Open(Path.Combine(fixture.Path, "stream.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        var deferred = providers.EnumerateContent("T:/stream.txt");
        File.Delete(Path.Combine(fixture.Path, "stream.txt"));
        await Assert.That(Assert.Throws<ProviderException>(() => _ = deferred.ToArray()).Error.Id).IsEqualTo("PathNotFound");
    }

    [Test]
    public async Task NullVariablesCanBeRemovedAndDuplicateCreationRequiresForce()
    {
        var providers = new EvaluationSession().Providers;
        providers.CreateItem("Variable:nullable", null);
        await Assert.That(Assert.Throws<ProviderException>(() => providers.CreateItem("Variable:nullable", 1L)).Error.Id)
            .IsEqualTo("ItemAlreadyExists");
        providers.RemoveItem("Variable:nullable");
        await Assert.That(providers.GetItems(["Variable:nullable"])[0].Succeeded).IsFalse();
    }

    [Test]
    public async Task RegistryKeysAndPropertiesRoundTripUnderAnIsolatedUserRoot()
    {
        var providers = new EvaluationSession().Providers;
        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(Assert.Throws<ProviderException>(() => providers.ResolvePath("Registry::x")).Error.Id)
                .IsEqualTo("RegistryProviderUnsupportedPlatform");
            return;
        }
        var root = "HKCU:/Software/Pwr.Tests/" + Guid.NewGuid().ToString("N");
        try
        {
            providers.CreateItem(root);
            providers.CreateProperty(root, "answer", 42);
            providers.CreateProperty(root, "ValueCount", "user value");
            await Assert.That(providers.GetProperties(root)["answer"]).IsEqualTo(42);
            var qualified = "Registry::HKEY_CURRENT_USER/" + root["HKCU:/".Length..];
            await Assert.That(providers.GetProperties(qualified)["answer"]).IsEqualTo(42);
            await Assert.That(providers.GetProperties(root)["ValueCount"]).IsEqualTo("user value");
            providers.SetProperty(root, "answer", 43);
            await Assert.That(providers.GetProperties(root)["answer"]).IsEqualTo(43);
            providers.CreateItem(root + "/child");
            await Assert.That(providers.ResolvePaths(root + "/ch*").Count).IsEqualTo(1);
            await Assert.That(Assert.Throws<ProviderException>(() => providers.RemoveItem(root)).Error.Id)
                .IsEqualTo("RegistryKeyHasChildren");
            providers.RemoveProperty(root, "answer");
            await Assert.That(providers.GetProperties(root).ContainsKey("answer")).IsFalse();
        }
        finally
        {
            providers.RemoveItem(root, recurse: true);
        }
    }

    [Test]
    public async Task CertificateProviderReturnsDetachedPublicMetadata()
    {
        var providers = new EvaluationSession().Providers;
        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(Assert.Throws<ProviderException>(() => providers.ResolvePath("Certificate::x")).Error.Id)
                .IsEqualTo("CertificateProviderUnsupportedPlatform");
            return;
        }
        await Assert.That(providers.GetChildren("Cert:/").Select(item => item.Name))
            .IsEquivalentTo(["CurrentUser", "LocalMachine"]);
        var certificates = providers.EnumerateChildren("Cert:/LocalMachine/Root").Take(1).ToArray();
        // An empty trust store is valid. Returned certificates must never own native handles.
        foreach (var certificate in certificates)
            await Assert.That(certificate.Value).IsTypeOf<ProviderCertificateInfo>();
    }

    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        // Junctions exercise the reparse-point boundary without requiring symlink privileges.
        var start = new System.Diagnostics.ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                     "$ErrorActionPreference='Stop';New-Item -ItemType Junction -Path $env:PWR_TEST_LINK -Target $env:PWR_TEST_TARGET | Out-Null" })
            start.ArgumentList.Add(argument);
        start.Environment["PWR_TEST_LINK"] = link;
        start.Environment["PWR_TEST_TARGET"] = target;
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("Creating the test junction timed out.");
        }
        Task.WhenAll(output, errors).GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidOperationException(errors.Result);
    }

    private sealed class TemporaryProviderRoot : IDisposable
    {
        public TemporaryProviderRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pwr-provider-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public EvaluationSession CreateSession()
        {
            var session = new EvaluationSession();
            session.Providers.NewDrive("T", "FileSystem", Path, "Test root", Path);
            return session;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
