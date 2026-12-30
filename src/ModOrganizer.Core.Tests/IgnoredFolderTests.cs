using FluentAssertions;
using ModOrganizer.Core.Queries;
using ModOrganizer.Core.Scanning;

namespace ModOrganizer.Core.Tests;

/// <summary>
/// Folders a library skips. The matching is on whole path segments, which is the part
/// worth pinning down: a name-only match would silence every "11 Posen" in the tree, and a
/// plain prefix match would also swallow "11 Posen Extra".
/// </summary>
public sealed class IgnoredFolderTests
{
    private const string Root = @"E:\FFXIV\Mods";

    private static HashSet<string> Set(params string[] entries) =>
        new(entries, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void IgnoresTheNamedFolder()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\11 Posen", Set("11 Posen"))
            .Should().BeTrue();
    }

    [Fact]
    public void IgnoresEverythingBelowIt()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\11 Posen\Solo\NSFW", Set("11 Posen"))
            .Should().BeTrue();
    }

    [Fact]
    public void LeavesSiblingsAlone()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\05 Kleidung", Set("11 Posen"))
            .Should().BeFalse();
    }

    [Fact]
    public void DoesNotMatchOnAPrefix()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\11 Posen Extra\Pack", Set("11 Posen"))
            .Should().BeFalse();
    }

    [Fact]
    public void MatchesTheWholePathNotJustTheName()
    {
        // A modder's own "Posen" folder deep in the tree must survive.
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\05 Kleidung\Modder\Posen", Set("11 Posen"))
            .Should().BeFalse();
    }

    [Fact]
    public void IgnoresANestedEntry()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\99 Archiv\Dubletten", Set("99 Archiv/Dubletten"))
            .Should().BeTrue();
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\11 POSEN", Set("11 posen"))
            .Should().BeTrue();
    }

    [Fact]
    public void AnEmptyListIgnoresNothing()
    {
        ModScanner.IsIgnored(Root, @"E:\FFXIV\Mods\11 Posen", Set())
            .Should().BeFalse();
    }

    [Fact]
    public void NormalizeTurnsAnAbsolutePathIntoARelativeOne()
    {
        RootService.NormalizeIgnore(@"E:\FFXIV\Mods\11 Posen", Root)
            .Should().Be("11 Posen");
    }

    [Fact]
    public void NormalizeUnifiesSeparators()
    {
        RootService.NormalizeIgnore(@"\99 Archiv\Dubletten\")
            .Should().Be("99 Archiv/Dubletten");
    }

    [Fact]
    public void NormalizeLeavesAPlainNameAlone()
    {
        RootService.NormalizeIgnore("11 Posen").Should().Be("11 Posen");
    }
}
