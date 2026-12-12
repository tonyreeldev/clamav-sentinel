using ClamAVSentinel.Core.Exclusions;

namespace ClamAVSentinel.Core.Tests;

public class ExclusionMatcherTests
{
    // Estilo y modo fijados: las pruebas valen igual en Windows y en macOS.
    private static ExclusionMatcher Win(params string[] patterns) =>
        new(patterns, caseSensitive: false, pathStyle: PathStyle.Windows);

    private static ExclusionMatcher Mac(params string[] patterns) =>
        new(patterns, caseSensitive: false, pathStyle: PathStyle.Unix);

    private static ExclusionMatcher Linux(params string[] patterns) =>
        new(patterns, caseSensitive: true, pathStyle: PathStyle.Unix);

    [Theory]
    [InlineData(@"C:\foo", true)]
    [InlineData(@"C:\foo\x.txt", true)]
    [InlineData(@"C:\foo\a\b\c.exe", true)]
    [InlineData(@"C:\foobar", false)]
    [InlineData(@"C:\foobar\x.txt", false)]
    [InlineData(@"C:\fo", false)]
    [InlineData(@"D:\foo\x", false)]
    public void FolderBoundary(string path, bool expected) =>
        Assert.Equal(expected, Win(@"C:\foo").IsExcluded(path));

    [Theory]
    [InlineData(@"c:\FOO\x")]
    [InlineData(@"C:/Foo/x")]
    [InlineData(@"c:\foo")]
    public void WindowsIsCaseInsensitiveAndAcceptsBothSeparators(string path) =>
        Assert.True(Win(@"C:\foo").IsExcluded(path));

    [Theory]
    [InlineData(@"C:\foo\")]
    [InlineData(@"C:\foo\\")]
    [InlineData(@"C:/foo/")]
    public void TrailingSeparatorsInPatternAreIgnored(string pattern)
    {
        var m = Win(pattern);
        Assert.True(m.IsExcluded(@"C:\foo"));
        Assert.True(m.IsExcluded(@"C:\foo\x"));
        Assert.False(m.IsExcluded(@"C:\foobar"));
    }

    [Fact]
    public void TrailingSeparatorsInPathAreIgnored()
    {
        Assert.True(Win(@"C:\foo").IsExcluded(@"C:\foo\"));
        Assert.True(Mac("/Users/x/Foo").IsExcluded("/Users/x/Foo/"));
    }

    [Theory]
    [InlineData(@"C:\Dev\a\b\node_modules\x.js", true)]
    [InlineData(@"C:\Dev\node_modules\y", true)]
    [InlineData(@"C:\Dev\a\node_modules", true)]
    [InlineData(@"C:\Dev\a\node_modules_old\x", false)]
    [InlineData(@"C:\Dev\a\b\x.js", false)]
    [InlineData(@"C:\Other\node_modules\x.js", false)]
    public void DoubleStarMatchesAnyDepth(string path, bool expected) =>
        Assert.Equal(expected, Win(@"C:\Dev\**\node_modules").IsExcluded(path));

    [Theory]
    [InlineData(@"C:\VMs\disk.vhdx", true)]
    [InlineData(@"D:\a\b\c\DISK.VHDX", true)]
    [InlineData(@"C:\VMs\disk.vhdx.bak", false)]
    [InlineData(@"C:\VMs\disk.vhd", false)]
    public void ExtensionPatternMatchesInAnyFolder(string path, bool expected) =>
        Assert.Equal(expected, Win("*.vhdx").IsExcluded(path));

    [Fact]
    public void ExtensionPatternOnUnix()
    {
        Assert.True(Mac("*.vhdx").IsExcluded("/Users/x/VMs/a.vhdx"));
        Assert.False(Linux("*.vhdx").IsExcluded("/home/x/a.VHDX"));
    }

    [Theory]
    [InlineData(@"C:\Users\ana\file1.tmp", true)]
    [InlineData(@"C:\Users\ana\file12.tmp", false)]
    [InlineData(@"C:\Users\ana\sub\file1.tmp", true)]
    [InlineData(@"C:\Users\ana\sub\deep\file1.tmp", false)]
    public void SingleStarAndQuestionMarkStayWithinOneSegment(string path, bool expected) =>
        Assert.Equal(expected, Win(@"C:\Users\*\file?.tmp", @"C:\Users\ana\*\file?.tmp").IsExcluded(path));

    [Fact]
    public void SingleStarDoesNotCrossSeparators() =>
        Assert.False(Win(@"C:\a*\x").IsExcluded(@"C:\ab\c\x"));

    [Fact]
    public void RegexMetacharactersAreLiteral()
    {
        var m = Win(@"C:\proj (1)\[x]+.txt");
        Assert.True(m.IsExcluded(@"C:\proj (1)\[x]+.txt"));
        Assert.False(m.IsExcluded(@"C:\proj 1\x.txt"));
        Assert.False(Win(@"C:\a.b").IsExcluded(@"C:\aXb"));
    }

    [Fact]
    public void MacIsCaseInsensitive()
    {
        var m = Mac("/Users/x/Foo");
        Assert.True(m.IsExcluded("/users/x/foo"));
        Assert.True(m.IsExcluded("/USERS/X/FOO/bar.txt"));
        Assert.False(m.IsExcluded("/Users/x/Foobar"));
    }

    [Fact]
    public void LinuxIsCaseSensitive()
    {
        var m = Linux("/home/x/Foo");
        Assert.True(m.IsExcluded("/home/x/Foo/a"));
        Assert.False(m.IsExcluded("/home/x/foo/a"));
    }

    [Fact]
    public void UnixDoubleStar()
    {
        var m = Mac("/Users/x/**/node_modules");
        Assert.True(m.IsExcluded("/Users/x/node_modules/a.js"));
        Assert.True(m.IsExcluded("/Users/x/p/q/node_modules/a.js"));
        Assert.False(m.IsExcluded("/Users/y/node_modules/a.js"));
    }

    [Fact]
    public void DotSegmentsAreResolved()
    {
        Assert.True(Win(@"C:\foo").IsExcluded(@"C:\bar\..\foo\.\x"));
        Assert.False(Win(@"C:\foo").IsExcluded(@"C:\foo\..\bar"));
        Assert.True(Mac("/a/b/../c").IsExcluded("/a/c/d"));
    }

    [Fact]
    public void AlwaysExcludedPathsAreApplied()
    {
        var m = new ExclusionMatcher([], [@"C:\Users\x\AppData\Local\ClamAVSentinel\quarantine"],
            caseSensitive: false, pathStyle: PathStyle.Windows);
        Assert.True(m.IsExcluded(@"C:\Users\x\AppData\Local\ClamAVSentinel\quarantine\abc.bin"));
        Assert.False(m.IsExcluded(@"C:\Users\x\AppData\Local\ClamAVSentinel\logs\a.log"));
    }

    [Fact]
    public void EmptyAndWhitespacePatternsAreIgnored()
    {
        var m = Win("", "   ", "\t");
        Assert.Equal(0, m.PatternCount);
        Assert.False(m.IsExcluded(@"C:\anything"));

        var m2 = Win("", @"C:\foo", " ");
        Assert.Equal(1, m2.PatternCount);
        Assert.True(m2.IsExcluded(@"C:\foo\a"));
        Assert.False(m2.IsExcluded(@"C:\bar"));
    }

    [Fact]
    public void IsDirectoryExcludedAllowsSkippingSubtrees()
    {
        var m = Win(@"C:\Dev\**\node_modules", @"C:\Windows");
        Assert.True(m.IsDirectoryExcluded(@"C:\Windows"));
        Assert.True(m.IsDirectoryExcluded(@"C:\Dev\a\node_modules"));
        // Una carpeta intermedia no se salta: dentro puede haber archivos no excluidos.
        Assert.False(m.IsDirectoryExcluded(@"C:\Dev\a"));
        Assert.False(m.IsDirectoryExcluded(@"C:\Dev"));
    }

    [Fact]
    public void UncAndLongPathPrefixes()
    {
        Assert.True(Win(@"\\srv\share\data").IsExcluded(@"\\SRV\share\data\x"));
        Assert.False(Win(@"\\srv\share\data").IsExcluded(@"\\srv\share\database"));
        Assert.True(Win(@"C:\foo").IsExcluded(@"\\?\C:\foo\x"));
    }

    [Fact]
    public void RelativePatternWithSeparatorMatchesAnywhere()
    {
        var m = Win(@"node_modules\.cache");
        Assert.True(m.IsExcluded(@"C:\p\node_modules\.cache\a"));
        Assert.False(m.IsExcluded(@"C:\p\node_modules\a"));
    }

    [Fact]
    public void HostDefaultsMatchOperatingSystem()
    {
        var m = new ExclusionMatcher([@"x"]);
        Assert.Equal(OperatingSystem.IsLinux(), m.CaseSensitive);
        Assert.Equal(OperatingSystem.IsWindows() ? PathStyle.Windows : PathStyle.Unix, m.PathStyle);
    }

    [Theory]
    [InlineData(@"C:\foo", PathStyle.Windows)]
    [InlineData("*.vhdx", PathStyle.Windows)]
    [InlineData(@"C:\Dev\**\node_modules", PathStyle.Windows)]
    [InlineData(@"D:\", PathStyle.Windows)]
    [InlineData("/Users/x/**/build", PathStyle.Unix)]
    [InlineData("/tmp/a:b|c", PathStyle.Unix)]
    public void ValidPatterns(string pattern, PathStyle style)
    {
        Assert.True(ExclusionMatcher.TryValidate(pattern, style, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("", PathStyle.Windows, ExclusionValidationErrors.Empty)]
    [InlineData("   ", PathStyle.Unix, ExclusionValidationErrors.Empty)]
    [InlineData(@"C:\a<b", PathStyle.Windows, ExclusionValidationErrors.InvalidCharacters)]
    [InlineData(@"C:\a|b", PathStyle.Windows, ExclusionValidationErrors.InvalidCharacters)]
    [InlineData(@"C:\a:b", PathStyle.Windows, ExclusionValidationErrors.InvalidCharacters)]
    [InlineData("/a\0b", PathStyle.Unix, ExclusionValidationErrors.InvalidCharacters)]
    [InlineData("*", PathStyle.Windows, ExclusionValidationErrors.MatchesEverything)]
    [InlineData(@"**\*", PathStyle.Windows, ExclusionValidationErrors.MatchesEverything)]
    [InlineData("/**", PathStyle.Unix, ExclusionValidationErrors.MatchesEverything)]
    public void InvalidPatterns(string pattern, PathStyle style, string expectedError)
    {
        Assert.False(ExclusionMatcher.TryValidate(pattern, style, out var error));
        Assert.Equal(expectedError, error);
    }

    [Fact]
    public void HostValidateOverloadWorks()
    {
        Assert.True(ExclusionMatcher.TryValidate("*.iso", out _));
        Assert.False(ExclusionMatcher.TryValidate(" ", out _));
    }

    [Fact]
    public void ManyPatternsStayFast()
    {
        var patterns = Enumerable.Range(0, 200).Select(i => $@"C:\folder{i}\**\cache").Append("*.vhdx").ToArray();
        var m = Win(patterns);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20_000; i++)
            m.IsExcluded($@"C:\Users\ana\Documents\project\src\file{i}.cs");
        sw.Stop();
        // Margen amplio para máquinas lentas de CI; lo importante es que no sea cuadrático por patrón.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), sw.Elapsed.ToString());
    }
}
