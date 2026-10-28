using Subline.Core;
using Xunit;

namespace Subline.Tests;

public sealed class ReleaseVersionTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("V1.2.3", "1.2.3")]
    [InlineData(" 1.2.3 ", "1.2.3")]
    [InlineData("1.2.3-beta.1", "1.2.3")]
    [InlineData("1.2.3+build.7", "1.2.3")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalize_StripsPrefixAndSuffix(string? tag, string expected)
        => Assert.Equal(expected, ReleaseVersion.Normalize(tag));

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("v1.1.0", "1.0.9", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    [InlineData("1.0.0-rc1", "1.0.0", false)]
    [InlineData("2", "1.9.9", true)]
    public void IsNewer_ComparesParsedVersions(string candidate, string current, bool expected)
        => Assert.Equal(expected, ReleaseVersion.IsNewer(candidate, current));

    [Theory]
    [InlineData(null, "1.0.0")]
    [InlineData("", "1.0.0")]
    [InlineData("latest", "1.0.0")]
    [InlineData("1.0.0", "not-a-version")]
    public void IsNewer_ReturnsFalseWhenEitherSideUnparsable(string? candidate, string current)
        => Assert.False(ReleaseVersion.IsNewer(candidate, current));
}
