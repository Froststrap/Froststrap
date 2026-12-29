// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Integrations;
using Froststrap.Models;

namespace Froststrap.Tests;

[Collection("AppSettings")]
public sealed class NewsServiceTests : IDisposable
{
    private static readonly Uri Docs = new("https://docs.example");

    public NewsServiceTests() => App.Settings.Prop.UseLocalDocs = false;

    public void Dispose() => App.Settings.Prop.UseLocalDocs = false;

    [Fact]
    public void Prepare_ResolvesSiteRelativeUrls_AndKeepsAbsoluteOnes()
    {
        NewsEntry entry = new()
        {
            Id = "a",
            Title = "A",
            Image = "/blog/a.png",
            Buttons = [new() { Link = "/blog/a" }, new() { Link = "https://other.example/x" }]
        };

        var result = NewsService.Prepare([entry], Docs).Should().ContainSingle().Subject;

        result.Image.Should().Be("https://docs.example/blog/a.png");
        result.Buttons.Select(b => b.Link).Should().Equal("https://docs.example/blog/a", "https://other.example/x");
    }

    [Fact]
    public void Prepare_DropsExpired_AndPutsPinnedFirst()
    {
        var result = NewsService.Prepare(
        [
            new() { Id = "expired", Title = "x", Timestamp = 3, Expires = 1 },
            new() { Id = "new", Title = "x", Timestamp = 2 },
            new() { Id = "pinned", Title = "x", Timestamp = 1, Pinned = true }
        ], Docs);

        result.Select(e => e.Id).Should().Equal("pinned", "new");
    }

    [Theory]
    [InlineData("https://example.com/post", true)]
    [InlineData("http://example.com/post", false)]
    [InlineData("http://localhost:5173/blog/welcome", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("", false)]
    public void IsAllowedLink_OnLiveSite_RequiresHttps(string link, bool allowed) =>
        NewsService.IsAllowedLink(link).Should().Be(allowed);

#if DEBUG
    [Theory]
    [InlineData("http://localhost:5173/blog/welcome", true)]
    [InlineData("http://example.com/post", false)]
    public void IsAllowedLink_OnLocalSite_AlsoAllowsThatSite(string link, bool allowed)
    {
        App.Settings.Prop.UseLocalDocs = true;

        NewsService.IsAllowedLink(link).Should().Be(allowed);
    }
#endif
}
