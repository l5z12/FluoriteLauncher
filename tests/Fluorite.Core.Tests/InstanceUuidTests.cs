using Fluorite.Core.Instances;
using Fluorite.Core.Settings;

namespace Fluorite.Core.Tests;

public sealed class InstanceUuidTests
{
    private static string MakePrism(TempDir tmp)
    {
        var root = Path.Combine(tmp.Path, "prism");
        var inst = Path.Combine(root, "instances", "Pack A");
        Directory.CreateDirectory(Path.Combine(inst, "minecraft"));
        File.WriteAllText(Path.Combine(root, "prismlauncher.cfg"), "[General]\nInstanceDir=instances\n");
        File.WriteAllText(Path.Combine(inst, "instance.cfg"), "[General]\nInstanceType=OneSix\nname=Pack A\n");
        File.WriteAllText(Path.Combine(inst, "mmc-pack.json"), """{"components":[{"uid":"net.minecraft","version":"1.21.4"}],"formatVersion":1}""");
        return root;
    }

    [Fact]
    public async Task CreateAndDuplicate_AssignDistinctUuids_AndResolveByUuidOrId()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var registry = new InstanceRegistry(layout, () => []);
        var ct = TestContext.Current.CancellationToken;

        var original = await layout.CreateAsync(new InstanceManifest
        {
            Name = "Survival",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);
        var copy = await layout.DuplicateAsync(original, "Survival (copy)", ct);

        Assert.NotNull(original.Uuid);
        Assert.NotNull(copy.Uuid);
        Assert.True(Guid.TryParseExact(original.Uuid, "D", out _));
        Assert.True(Guid.TryParseExact(copy.Uuid, "D", out _));
        Assert.Equal(original.Uuid, original.Uuid!.ToLowerInvariant());
        Assert.NotEqual(original.Uuid, copy.Uuid);

        Assert.Equal(original.Id, (await registry.GetAsync(original.Uuid, ct))?.Id);
        Assert.Equal(original.Id, (await registry.GetAsync(original.Uuid.ToUpperInvariant(), ct))?.Id);
        Assert.Equal(original.Id, (await registry.GetAsync(original.Uuid.Replace("-", "", StringComparison.Ordinal), ct))?.Id);
        Assert.Equal(original.Id, (await registry.GetAsync(original.Id, ct))?.Id);
        Assert.Equal(copy.Id, (await registry.GetAsync(copy.Uuid!, ct))?.Id);
    }

    [Fact]
    public async Task FolderRename_StillResolvesByUuid()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var registry = new InstanceRegistry(layout, () => []);
        var ct = TestContext.Current.CancellationToken;

        var created = await layout.CreateAsync(new InstanceManifest
        {
            Name = "Survival",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);
        var uuid = created.Uuid!;

        Directory.Move(created.Directory, Path.Combine(layout.InstancesDir, "Renamed-Folder"));

        var found = await registry.GetAsync(uuid, ct);
        Assert.NotNull(found);
        Assert.Equal("Renamed-Folder", found!.Id);
        Assert.Equal(uuid, found.Uuid);
        Assert.Null(await registry.GetAsync("Survival", ct));
    }

    [Fact]
    public async Task DeleteAndRecreateSameName_OldUuidDoesNotMatchNewInstance()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var registry = new InstanceRegistry(layout, () => []);
        var ct = TestContext.Current.CancellationToken;

        var first = await layout.CreateAsync(new InstanceManifest
        {
            Name = "Survival",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);
        var oldUuid = first.Uuid!;

        Directory.Delete(first.Directory, recursive: true);

        var second = await layout.CreateAsync(new InstanceManifest
        {
            Name = "Survival",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);

        Assert.Equal(first.Id, second.Id);
        Assert.NotEqual(oldUuid, second.Uuid);
        Assert.Null(await registry.GetAsync(oldUuid, ct));
        Assert.Equal(second.Id, (await registry.GetAsync(second.Uuid!, ct))?.Id);
    }

    [Fact]
    public async Task LegacyManifestWithoutUuid_BackfillsOnEnsureUuid_AndIsStableUnderConcurrency()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var registry = new InstanceRegistry(layout, () => []);
        var ct = TestContext.Current.CancellationToken;

        var dir = Path.Combine(layout.InstancesDir, "Legacy");
        Directory.CreateDirectory(Path.Combine(dir, ".minecraft"));
        await File.WriteAllTextAsync(Path.Combine(dir, FluoriteLayout.ManifestFileName),
            """{"formatVersion":1,"name":"Legacy","components":[{"uid":"net.minecraft","version":"1.21.4"}]}""", ct);

        var copies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => registry.GetAsync("Legacy", ct)));
        Assert.All(copies, c => Assert.Null(c!.Uuid));

        var uuids = await Task.WhenAll(copies.Select(c => registry.EnsureUuidAsync(c!, ct)));
        var assigned = uuids[0];
        Assert.True(Guid.TryParseExact(assigned, "D", out _));
        Assert.All(uuids, u => Assert.Equal(assigned, u));

        var reloaded = await registry.GetAsync(assigned, ct);
        Assert.NotNull(reloaded);
        Assert.Equal("Legacy", reloaded!.Id);
        Assert.Equal(assigned, reloaded.Uuid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalInstance_EnsureUuid_PersistsInSidecarWithoutTouchingLauncherFiles(bool writeBack)
    {
        using var tmp = new TempDir();
        var prism = MakePrism(tmp);
        var cfgPath = Path.Combine(prism, "instances", "Pack A", "instance.cfg");
        var cfgBefore = File.ReadAllText(cfgPath);
        var registry = new InstanceRegistry(
            new FluoriteLayout(Path.Combine(tmp.Path, "fluorite")),
            () => [new ExternalRoot { Id = "prism", Path = prism, Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher, AllowWriteBack = writeBack }]);
        var ct = TestContext.Current.CancellationToken;

        var copies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => registry.GetAsync("prism:Pack A", ct)));
        Assert.All(copies, c => Assert.Null(c!.Uuid));

        var uuids = await Task.WhenAll(copies.Select(c => registry.EnsureUuidAsync(c!, ct)));
        var assigned = uuids[0];
        Assert.True(Guid.TryParseExact(assigned, "D", out _));
        Assert.All(uuids, u => Assert.Equal(assigned, u));
        Assert.Equal(cfgBefore, File.ReadAllText(cfgPath)); // Never writes back to Prism just to assign a UUID.

        var byUuid = await registry.GetAsync(assigned, ct);
        Assert.NotNull(byUuid);
        Assert.Equal("prism:Pack A", byUuid!.Id);
        Assert.Equal(assigned, byUuid.Uuid);

        // Saving unrelated changes preserves the sidecar UUID.
        await registry.UpdateAsync(byUuid, m => m.Hidden = true, ct);
        var afterUpdate = await registry.GetAsync(assigned, ct);
        Assert.NotNull(afterUpdate);
        Assert.True(afterUpdate!.Manifest.Hidden);
        Assert.Equal(assigned, afterUpdate.Uuid);
        Assert.Equal("prism:Pack A", (await registry.GetAsync("prism:Pack A", ct))?.Id);
    }

    [Theory]
    [InlineData("550E8400-E29B-41D4-A716-446655440000", "550e8400-e29b-41d4-a716-446655440000")]
    [InlineData("550e8400e29b41d4a716446655440000", "550e8400-e29b-41d4-a716-446655440000")]
    [InlineData("  550e8400-e29b-41d4-a716-446655440000  ", "550e8400-e29b-41d4-a716-446655440000")]
    [InlineData("00000000-0000-0000-0000-000000000000", null)]
    [InlineData("{550e8400-e29b-41d4-a716-446655440000}", null)]
    [InlineData("Survival", null)]
    [InlineData("prism:Pack A", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeUuid_ValidatesAndCanonicalizes(string? input, string? expected) =>
        Assert.Equal(expected, InstanceRegistry.NormalizeUuid(input));

    [Fact]
    public async Task StaleLegacyCopy_SaveAsync_PreservesPersistedUuid()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var prism = MakePrism(tmp);
        var registry = new InstanceRegistry(
            layout,
            () => [new ExternalRoot { Id = "prism", Path = prism, Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher }]);
        var ct = TestContext.Current.CancellationToken;

        // Legacy Fluorite instance without a UUID yet.
        var dir = Path.Combine(layout.InstancesDir, "Legacy");
        Directory.CreateDirectory(Path.Combine(dir, ".minecraft"));
        await File.WriteAllTextAsync(Path.Combine(dir, FluoriteLayout.ManifestFileName),
            """{"formatVersion":1,"name":"Legacy","components":[{"uid":"net.minecraft","version":"1.21.4"}]}""", ct);

        var copy1 = (await registry.GetAsync("Legacy", ct))!;
        var stale = (await registry.GetAsync("Legacy", ct))!;
        Assert.Null(stale.Uuid);

        var assigned = await registry.EnsureUuidAsync(copy1, ct);
        stale.Manifest.Notes = "edited from stale page";
        await registry.SaveAsync(stale, ct);

        Assert.Equal(assigned, stale.Uuid);
        var reloaded = await registry.GetAsync(assigned, ct);
        Assert.NotNull(reloaded);
        Assert.Equal("edited from stale page", reloaded!.Manifest.Notes);

        // External instance: stale copy saved after EnsureUuidAsync also keeps the sidecar UUID.
        var ext1 = (await registry.GetAsync("prism:Pack A", ct))!;
        var extStale = (await registry.GetAsync("prism:Pack A", ct))!;
        var extUuid = await registry.EnsureUuidAsync(ext1, ct);
        extStale.Manifest.Notes = "prism note";
        await registry.SaveAsync(extStale, ct);

        var extReloaded = await registry.GetAsync(extUuid, ct);
        Assert.NotNull(extReloaded);
        Assert.Equal("prism note", extReloaded!.Manifest.Notes);
    }

    [Theory]
    [InlineData("not-a-uuid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task InvalidOrEmptyUuid_RepairedOnEnsureUuid(string badUuid)
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var prism = MakePrism(tmp);
        var registry = new InstanceRegistry(
            layout,
            () => [new ExternalRoot { Id = "prism", Path = prism, Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher }]);
        var ct = TestContext.Current.CancellationToken;

        var dir = Path.Combine(layout.InstancesDir, "Broken");
        Directory.CreateDirectory(Path.Combine(dir, ".minecraft"));
        await File.WriteAllTextAsync(Path.Combine(dir, FluoriteLayout.ManifestFileName),
            $$"""{"formatVersion":1,"uuid":"{{badUuid}}","name":"Broken","components":[{"uid":"net.minecraft","version":"1.21.4"}]}""", ct);

        var broken = (await registry.GetAsync("Broken", ct))!;
        var repaired = await registry.EnsureUuidAsync(broken, ct);
        Assert.NotEqual(badUuid, repaired);
        Assert.True(InstanceRegistry.TryParseUuid(repaired, out _));
        Assert.Equal("Broken", (await registry.GetAsync(repaired, ct))?.Id);

        var ext = (await registry.GetAsync("prism:Pack A", ct))!;
        var sidecar = new InstanceSidecar { Uuid = badUuid };
        await sidecar.SaveAsync(ext.MetadataDirectory, ct);
        ext = (await registry.GetAsync("prism:Pack A", ct))!;
        var repairedExt = await registry.EnsureUuidAsync(ext, ct);
        Assert.NotEqual(badUuid, repairedExt);
        Assert.True(InstanceRegistry.TryParseUuid(repairedExt, out _));
        Assert.Equal("prism:Pack A", (await registry.GetAsync(repairedExt, ct))?.Id);
    }

    [Fact]
    public async Task ExternalInstance_RemovedRootOrDeletedInstance_EnsureUuidThrows()
    {
        using var tmp = new TempDir();
        var prism = MakePrism(tmp);
        var roots = new List<ExternalRoot>
        {
            new() { Id = "prism", Path = prism, Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher },
        };
        var registry = new InstanceRegistry(new FluoriteLayout(Path.Combine(tmp.Path, "fluorite")), () => roots);
        var ct = TestContext.Current.CancellationToken;

        var instance = (await registry.GetAsync("prism:Pack A", ct))!;

        // Deleted in the external launcher: throws DirectoryNotFoundException and does not leave an orphan sidecar.
        Directory.Delete(instance.Directory, recursive: true);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => registry.EnsureUuidAsync(instance, ct));
        Assert.False(File.Exists(Path.Combine(instance.MetadataDirectory, "sidecar.json")));

        // Removed root from settings: throws InvalidOperationException.
        roots.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.EnsureUuidAsync(instance, ct));
    }

    [Fact]
    public async Task GetAsyncByUuid_SkipsDisabledAndMissingExternalRoots()
    {
        using var tmp = new TempDir();
        var prism = MakePrism(tmp);
        var roots = new List<ExternalRoot>
        {
            new() { Id = "missing", Path = Path.Combine(tmp.Path, "does-not-exist"), Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher },
            new() { Id = "prism", Path = prism, Kind = LayoutKind.MultiMC, Launcher = OtherLauncher.PrismLauncher },
        };
        var registry = new InstanceRegistry(new FluoriteLayout(Path.Combine(tmp.Path, "fluorite")), () => roots);
        var ct = TestContext.Current.CancellationToken;

        var instance = (await registry.GetAsync("prism:Pack A", ct))!;
        var uuid = await registry.EnsureUuidAsync(instance, ct);
        Assert.Equal("prism:Pack A", (await registry.GetAsync(uuid, ct))?.Id);

        roots[1].Enabled = false;
        Assert.Null(await registry.GetAsync(uuid, ct));
    }

    [Fact]
    public async Task FolderNamedAsAnotherInstancesUuid_UpdateAsyncTargetsStorageIdNotUuid()
    {
        using var tmp = new TempDir();
        var layout = new FluoriteLayout(Path.Combine(tmp.Path, "fluorite"));
        var registry = new InstanceRegistry(layout, () => []);
        var ct = TestContext.Current.CancellationToken;

        var first = await layout.CreateAsync(new InstanceManifest
        {
            Name = "First",
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);

        // Create a second instance whose folder name literally equals first's UUID.
        var second = await layout.CreateAsync(new InstanceManifest
        {
            Name = first.Uuid!,
            Components = [new ComponentRef { Uid = ComponentUids.Minecraft, Version = "1.21.4" }],
        }, ct);
        Assert.Equal(first.Uuid, second.Id);
        Assert.NotEqual(first.Uuid, second.Uuid);

        await registry.UpdateAsync(second, m => m.Notes = "only-second", ct);

        var reloadedFirst = (await registry.GetAsync(first.Uuid!, ct))!;
        var reloadedSecond = (await registry.GetAsync(second.Uuid!, ct))!;
        Assert.Equal(first.Id, reloadedFirst.Id);
        Assert.Null(reloadedFirst.Manifest.Notes);
        Assert.Equal(second.Id, reloadedSecond.Id);
        Assert.Equal("only-second", reloadedSecond.Manifest.Notes);
    }
}
