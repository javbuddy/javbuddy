using System.Text;
using System.Text.Json;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Javbuddy.Tests.Startup;

public class ApiPatchBodyTests
{
    private static HttpContext Request(string body) =>
        new DefaultHttpContext { Request = { Body = new MemoryStream(Encoding.UTF8.GetBytes(body)) } };

    [Fact]
    public async Task ApplyAsync_PassesTheBody_WithANullFieldToldFromAMissingOne()
    {
        JsonElement read = default;

        await ApiPatchBody.ApplyAsync(Request("""{"title":null}"""), body =>
        {
            read = body;
            return Task.FromResult<IResult>(TypedResults.Ok());
        }, CancellationToken.None);

        Assert.Equal(JsonValueKind.Null, read.GetProperty("title").ValueKind);
        Assert.False(read.TryGetProperty("studio", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    public async Task ApplyAsync_ABodyThatIsntJson_IsA400_AndNothingIsApplied(string body)
    {
        var result = await ApiPatchBody.ApplyAsync(Request(body), _ => throw new InvalidOperationException("applied"), CancellationToken.None);

        var problem = Assert.IsType<ValidationProblem>(result);
        Assert.Equal(["The body must be a JSON object."], problem.ProblemDetails.Errors[""]);
    }
}
