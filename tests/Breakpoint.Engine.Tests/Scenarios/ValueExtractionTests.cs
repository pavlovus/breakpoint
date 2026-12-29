using System.Text.Json;
using Breakpoint.Engine.Scenarios;

namespace Breakpoint.Engine.Tests.Scenarios;

public sealed class ValueExtractionTests
{
    private const string Answer = """
        {"token":"t\"1","data":{"items":[{"id":7},{"id":42.50}],"ok":true,"none":null,"access-token":"d"},"matrix":[[1,2],[3,4]],"empty":""}
        """;

    [Theory]
    [InlineData("token", "t\"1")]
    [InlineData("$.token", "t\"1")]
    [InlineData("data.items[1].id", "42.50")] // a number exactly as it was sent
    [InlineData("data.ok", "true")]
    [InlineData("data.access-token", "d")]
    [InlineData("matrix[1][0]", "3")]
    [InlineData("empty", "")]
    [InlineData("data.none", null)]
    [InlineData("data.items", null)]
    [InlineData("data.items[2].id", null)]
    [InlineData("data.items.id", null)]
    [InlineData("token[0]", null)]
    [InlineData("missing.deeper", null)]
    public void A_path_reads_strings_numbers_and_booleans(string path, string? expected)
    {
        using var json = JsonDocument.Parse(Answer);
        Assert.True(JsonValuePath.TryParse(path, out var parsed));

        Assert.Equal(expected is not null, parsed.TryRead(json.RootElement, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("[0].id")]
    [InlineData("$[0].id")]
    public void A_path_can_start_at_an_array(string path)
    {
        using var json = JsonDocument.Parse("""[{"id":"a"}]""");
        Assert.True(JsonValuePath.TryParse(path, out var parsed));
        Assert.True(parsed.TryRead(json.RootElement, out var value));
        Assert.Equal("a", value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("$.")]
    [InlineData("a.")]
    [InlineData(".a")]
    [InlineData("a..b")]
    [InlineData("a[")]
    [InlineData("a[]")]
    [InlineData("a[-1]")]
    [InlineData("a[*]")]
    [InlineData("a[0]b")]
    [InlineData("a]")]
    [InlineData("a[99999999999]")]
    public void Malformed_paths_are_refused(string? path) => Assert.False(JsonValuePath.TryParse(path, out _));

    [Theory]
    [InlineData("Bearer {{token}}", "Bearer <token>")]
    [InlineData("{{a}}{{ b }}", "<a><b>")]
    [InlineData("""{"x":{"y":{{id}}}}""", """{"x":{"y":<id>}}""")] // braces of the JSON itself
    [InlineData("{{not a name}} {{1}} {{}} {a}", "{{not a name}} {{1}} {{}} {a}")]
    [InlineData("", "")]
    public void Placeholders_are_replaced_and_everything_else_stays(string text, string expected) =>
        Assert.Equal(expected, ValueTemplate.Parse(text).Render(name => $"<{name}>"));

    [Fact]
    public void A_text_without_placeholders_is_constant()
    {
        Assert.Equal("plain", ValueTemplate.Parse("plain").Constant);
        Assert.Null(ValueTemplate.Parse("{{a}}").Constant);
    }
}
